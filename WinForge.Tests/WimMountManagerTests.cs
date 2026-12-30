using System.Text.Json;
using WinForge.Core;

namespace WinForge.Tests;

/// <summary>DISM simulado em uma área temporária exclusiva. Nenhuma imagem real é montada.</summary>
public sealed class WimMountManagerTests : IDisposable
{
    private readonly string parent = Directory.CreateTempSubdirectory("WinForgeRecovery-").FullName;
    private readonly List<MountedWim> inventory = [];
    private readonly List<(string[] Args, CancellationToken Token)> calls = [];
    private readonly List<string> messages = [];
    private readonly string workspace;
    private readonly MountRecord record;
    private readonly WimMountManager manager;
    private string Marker => Path.Combine(workspace, ".winforge");
    private string Journal => Path.Combine(workspace, "active_mounts.json");
    private string HiveLock => Path.Combine(workspace, ".hive-48b0450d5dcf4432aca0e383fef10ba1.lock");
    private string[] Changes => calls.Where(c => c.Args[0] != "/Get-MountedImageInfo").Select(c => c.Args[0]).ToArray();
    private Action<string[]>? before;
    private Func<string>? listing;

    public WimMountManagerTests()
    {
        string id = Guid.NewGuid().ToString("N");
        workspace = Directory.CreateDirectory(Path.Combine(parent, id)).FullName;
        File.WriteAllText(Marker, id);
        record = new(Path.Combine(workspace, "edit.wim"), 2, Path.Combine(workspace, "mount-1234abcd"));
        File.WriteAllText(record.Image, "simulação");
        manager = new(RunAsync, messages.Add);
    }

    private MountedWim Entry(string status) => new(record.Mount, record.Image, record.Index, status);
    private static MountedWim Other => new(@"C:\Outro\mount-7890cdef", @"C:\Outro\file.wim", 1, "Invalid");

    private void Save(string status = "OK", string? journal = null)
    {
        Directory.CreateDirectory(record.Mount);
        File.WriteAllText(journal ?? Journal, JsonSerializer.Serialize(record));
        inventory.Add(Entry(status));
    }

    private Task<string> RunAsync(string stage, CancellationToken ct, params string[] args)
    {
        ct.ThrowIfCancellationRequested();
        calls.Add((args, ct));
        before?.Invoke(args);
        ct.ThrowIfCancellationRequested();
        switch (args[0])
        {
            case "/Get-MountedImageInfo":
                if (listing != null) return Task.FromResult(listing());
                string entries = inventory.Count == 0 ? "No mounted images found." :
                    string.Join("\r\n", inventory.Select(m =>
                        $"Mount Dir : {m.Mount}\r\nImage File : {m.Image}\r\nImage Index : {m.Index}\r\nStatus : {m.Status}"));
                return Task.FromResult("Mounted images:\r\n" + entries + "\r\nThe operation completed successfully.");
            case "/Mount-Image":
                inventory.Add(Entry("OK"));
                break;
            case "/Remount-Image":
                inventory[0] = Entry("OK");
                break;
            case "/Unmount-Image":
                inventory.RemoveAll(row => row.Mount == record.Mount);
                break;
            case "/Cleanup-Mountpoints":
            case "/Cleanup-Wim":
                inventory.RemoveAll(row => row.Status == "Invalid");
                break;
            default: throw new InvalidOperationException(stage);
        }
        return Task.FromResult("");
    }

    private Task MountAsync(Func<string, CancellationToken, Task>? work = null, CancellationToken ct = default, bool commit = true) =>
        manager.MountAsync(record, commit, work ?? ((_, _) => Task.CompletedTask), ct);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JournalIsDurableBeforeMountAndRetainedThroughFinalInventory(bool commit)
    {
        before = args =>
        {
            Assert.True(Directory.Exists(record.Mount));
            using var stream = new FileStream(Journal, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal(record, JsonSerializer.Deserialize<MountRecord>(stream));
            Assert.Empty(Directory.GetFiles(workspace, "*.tmp"));
            if (args[0] == "/Mount-Image")
            {
                Assert.Contains("/Optimize", args);
                Assert.Contains("/CheckIntegrity", args);
                Assert.Equal(!commit, args.Contains("/ReadOnly"));
            }
            if (args[0] == "/Unmount-Image")
            {
                Assert.Contains(commit ? "/Commit" : "/Discard", args);
                Assert.Equal(commit, args.Contains("/CheckIntegrity"));
                Assert.Empty(Directory.GetFileSystemEntries(record.Mount));
            }
        };
        await MountAsync(async (path, ct) =>
        {
            string file = Path.Combine(path, "test.txt");
            await File.WriteAllTextAsync(file, "edição", ct);
            File.Delete(file);
        }, commit: commit);
        Assert.Equal(new[] { "/Mount-Image", "/Unmount-Image" }, Changes);
        Assert.Equal("/Get-MountedImageInfo", calls[^1].Args[0]);
        Assert.False(WimMountManager.HasPending(workspace));
        Assert.False(Directory.Exists(record.Mount));
    }

    [Fact]
    public async Task MountInterruptedAfterRegistrationIsDiscardedWithoutTheCancelledToken()
    {
        using var cancel = new CancellationTokenSource();
        before = args =>
        {
            if (args[0] != "/Mount-Image") return;
            inventory.Add(Entry("OK"));
            cancel.Cancel();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MountAsync(ct: cancel.Token));
        var discard = Assert.Single(calls, c => c.Args.Contains("/Discard"));
        Assert.False(discard.Token.CanBeCanceled);
        Assert.Contains("/MountDir:" + record.Mount, discard.Args);
        Assert.Empty(inventory);
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public async Task CancellationBeforeSavingAllowsOnlyTargetedDiscard()
    {
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MountAsync((_, _) =>
        {
            stop.Cancel();
            return Task.CompletedTask;
        }, stop.Token));
        Assert.DoesNotContain(calls, c => c.Args.Contains("/Commit"));
        Assert.False(Assert.Single(calls, c => c.Args.Contains("/Discard")).Token.CanBeCanceled);
        Assert.False(File.Exists(Journal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LateCancellationWaitsForOneProtectedUnmountAndItsActualResult(bool commit)
    {
        using var stop = new CancellationTokenSource();
        before = args => { if (args[0] == "/Unmount-Image") stop.Cancel(); };
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MountAsync(ct: stop.Token, commit: commit));
        Assert.Equal(stop.Token, error.CancellationToken);
        var unmount = Assert.Single(calls, c => c.Args[0] == "/Unmount-Image");
        Assert.Contains(commit ? "/Commit" : "/Discard", unmount.Args);
        Assert.False(unmount.Token.CanBeCanceled);
        Assert.Equal("/Get-MountedImageInfo", calls[^1].Args[0]);
        Assert.False(calls[^1].Token.CanBeCanceled);
        Assert.Contains(messages, m => m.Contains(commit ? "Alterações salvas" : "Descarte da montagem confirmado"));
        Assert.Empty(inventory);
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public async Task ErrorRecoveryNeverEscalatesToGlobalCleanup()
    {
        var failure = new IOException("erro original");
        before = args => { if (args.Contains("/Discard")) throw new IOException("em uso"); };
        var error = await Assert.ThrowsAsync<AggregateException>(() => MountAsync((_, _) =>
        {
            inventory[0] = Entry("Invalid");
            throw failure;
        }));
        Assert.Same(failure, error.InnerExceptions[0]);
        Assert.Equal(new[] { "/Mount-Image", "/Unmount-Image" }, Changes);
        Assert.True(File.Exists(Journal));
    }

    [Fact]
    public async Task FailedCommitAttemptsOnlyDiscardAndPropagatesThePrimaryError()
    {
        var error = new IOException("gravação interrompida");
        before = args => { if (args.Contains("/Commit")) throw error; };
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => MountAsync()));
        Assert.Single(calls, c => c.Args.Contains("/Commit"));
        Assert.Single(calls, c => c.Args.Contains("/Discard"));
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public async Task AdditionalAutomaticPassKeepsInvalidJournalWhenTargetedDiscardFails()
    {
        Save("Invalid");
        before = args =>
        {
            if (args[0] == "/Unmount-Image") throw new IOException("Ocupada.");
        };
        await Assert.ThrowsAsync<AggregateException>(() => manager.RecoverAsync(workspace, default, allowGlobalCleanup: false));
        Assert.Equal(new[] { "/Unmount-Image" }, Changes);
        Assert.True(File.Exists(Journal));
        Assert.True(Directory.Exists(record.Mount));
    }

    [Fact]
    public async Task RetainedWorkerExitsUnderTheWorkspaceLockBeforeJournalRemoval()
    {
        using var probe = new MountProcessTests.Probe();
        await using var lifetime = new MountProcessLifetime();
        async Task<string> RunWithWorker(string stage, CancellationToken ct, params string[] args)
        {
            if (args[0] == "/Mount-Image") await probe.RunAsync(lifetime, "exit 0", ct);
            if (args[0] == "/Unmount-Image") Assert.False(probe.Worker.HasExited);
            return await RunAsync(stage, ct, args);
        }
        async ValueTask ReleaseAsync()
        {
            Assert.Empty(inventory);
            Assert.True(File.Exists(Journal));
            Assert.Throws<IOException>(() => { using var lease = WimMountManager.Acquire(workspace); });
            await lifetime.DisposeAsync();
            Assert.True(probe.Worker.HasExited);
            Assert.True(File.Exists(Journal));
        }
        var supervised = new WimMountManager(RunWithWorker, messages.Add, ReleaseAsync);
        await supervised.MountAsync(record, true, (_, _) => Task.CompletedTask, default);
        Assert.True(probe.Worker.HasExited);
        Assert.False(File.Exists(Journal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnconfirmedRetainedWorkerKeepsTheJournalAndPrimaryCause(bool failedWork)
    {
        var primary = new IOException("falha no trabalho");
        var release = new ProcessCleanupException("encerramento incerto", new TimeoutException());
        var supervised = new WimMountManager(RunAsync, messages.Add, () => ValueTask.FromException(release));
        if (failedWork)
        {
            var error = await Assert.ThrowsAsync<AggregateException>(() =>
                supervised.MountAsync(record, true, (_, _) => throw primary, default));
            Assert.Equal(new Exception[] { primary, release }, error.InnerExceptions);
        }
        else
        {
            Save("Needs Remount");
            Assert.Same(release, await Assert.ThrowsAsync<ProcessCleanupException>(() =>
                supervised.RecoverAsync(workspace, default)));
        }
        Assert.Empty(inventory);
        Assert.True(File.Exists(Journal));
        Assert.True(Directory.Exists(record.Mount));
    }

    [Fact]
    public async Task CrashedChildWithUnknownStateDoesNotTriggerFileOrDismCleanup()
    {
        var exception = new ProcessCleanupException("fim incerto", new TimeoutException());
        await Assert.ThrowsAsync<ProcessCleanupException>(() => MountAsync((_, _) => throw exception));
        Assert.True(File.Exists(Journal));
        Assert.True(Directory.Exists(record.Mount));
        Assert.Equal(new[] { "/Mount-Image" }, Changes);
    }

    [Fact]
    public async Task HiveFailureKeepsBothDiagnosticsAndPreventsCommitUntilRecovery()
    {
        var failure = new InvalidDataException("falha no ajuste");
        var error = await Assert.ThrowsAsync<AggregateException>(() => MountAsync((_, _) =>
        {
            File.WriteAllText(HiveLock, "System");
            throw failure;
        }));
        Assert.Same(failure, error.InnerExceptions[0]);
        Assert.Contains("hive", error.InnerExceptions[1].Message);
        Assert.Contains(messages, m => m.Contains("falha no ajuste"));
        Assert.Contains(messages, m => m.Contains("hive"));
        await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default));
        Assert.Equal(new[] { "/Mount-Image" }, Changes);
        Assert.True(File.Exists(Journal));
        File.Delete(HiveLock);
        await manager.RecoverAsync(workspace, default);
        Assert.Single(calls, c => c.Args.Contains("/Discard"));
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public async Task LiveWorkspaceCannotBeReclaimedByAnotherManager()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = MountAsync((_, _) => { entered.SetResult(); return release.Task; });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var second = new WimMountManager(RunAsync, messages.Add);
            await Assert.ThrowsAsync<IOException>(() => second.RecoverAsync(workspace, default));
            Assert.Equal(new[] { "/Mount-Image" }, Changes);
            Assert.True(File.Exists(Journal));
        }
        finally { release.TrySetResult(); await operation; }
    }

    [Fact]
    public async Task LegacyJournalAndNeedsRemountAreRecoveredExactlyOnce()
    {
        string journal = Path.Combine(workspace, $".wf-{Guid.NewGuid():N}.json");
        Save("Needs Remount", journal);
        Assert.True(WimMountManager.HasPending(workspace));
        await manager.RecoverAsync(workspace, default);
        await manager.RecoverAsync(workspace, default);
        Assert.Equal(new[] { "/Remount-Image", "/Unmount-Image" }, Changes);
        Assert.False(File.Exists(journal));
        Assert.False(Directory.Exists(record.Mount));
    }

    [Fact]
    public async Task InitialPendingStatusRequiresFreshOkBeforeEditing()
    {
        int reads = 0;
        before = args =>
        {
            if (args[0] != "/Get-MountedImageInfo" || inventory.Count == 0) return;
            inventory[0] = Entry(++reads == 1 ? "Needs Remount" : "OK");
        };
        await MountAsync((_, _) =>
        {
            Assert.Equal(2, reads);
            Assert.Equal("OK", Assert.Single(inventory).Status);
            return Task.CompletedTask;
        });
        Assert.Equal(new[] { "/Mount-Image", "/Unmount-Image" }, Changes);
        Assert.Single(calls, c => c.Args.Contains("/Commit"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingStatusNeverAuthorizesEditingOrCommit(bool afterWork)
    {
        bool edited = false;
        before = args =>
        {
            if (args[0] == "/Get-MountedImageInfo" && inventory.Count != 0 &&
                (!afterWork || edited) && !Changes.Contains("/Remount-Image"))
                inventory[0] = Entry("Needs Remount");
        };
        var error = await Assert.ThrowsAsync<PendingRemountException>(() => MountAsync((_, _) =>
        {
            edited = true;
            return Task.CompletedTask;
        }));
        Assert.Contains("Needs Remount", error.Message);
        Assert.Equal(afterWork, edited);
        Assert.DoesNotContain(calls, c => c.Args.Contains("/Commit"));
        Assert.Single(calls, c => c.Args.Contains("/Discard"));
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public async Task RemountCanReachOkOnALaterInventoryRead()
    {
        Save("Needs Remount");
        int after = 0;
        before = args =>
        {
            if (args[0] == "/Get-MountedImageInfo" && inventory.Count != 0 && Changes.Contains("/Remount-Image"))
                inventory[0] = Entry(++after == 1 ? "Needs Remount" : "OK");
        };
        await manager.RecoverAsync(workspace, default);
        Assert.Equal(2, after);
        Assert.Equal(new[] { "/Remount-Image", "/Unmount-Image" }, Changes);
        Assert.False(File.Exists(Journal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PersistentNeedsRemountAllowsOnlyTargetedDiscardEvenWithAnotherMount(bool remountError)
    {
        Save("Needs Remount");
        inventory.Add(Other);
        before = args =>
        {
            if (args[0] == "/Remount-Image" && remountError) throw new IOException("remontagem recusada");
            if (args[0] == "/Get-MountedImageInfo" && inventory[0].Mount == record.Mount)
                inventory[0] = Entry("Needs Remount");
        };
        await manager.RecoverAsync(workspace, default);
        Assert.Equal(new[] { "/Remount-Image", "/Unmount-Image" }, Changes);
        var discard = Assert.Single(calls, c => c.Args.Contains("/Discard"));
        Assert.Equal(new[] { "/Unmount-Image", "/MountDir:" + record.Mount, "/Discard" }, discard.Args);
        Assert.False(discard.Token.CanBeCanceled);
        Assert.Equal(Other, Assert.Single(inventory));
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public async Task PersistentNeedsRemountAfterThreeDiscardsPreservesJournalWithoutGlobalCommands()
    {
        Save("Needs Remount");
        listing = () => $"Mounted images:\r\nMount Dir : {record.Mount}\r\nImage File : {record.Image}\r\n" +
            $"Image Index : {record.Index}\r\nStatus : Needs Remount\r\nThe operation completed successfully.";
        var error = await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default));
        Assert.Contains("Needs Remount", error.Message);
        Assert.Equal(new[] { "/Remount-Image", "/Unmount-Image", "/Unmount-Image", "/Unmount-Image" }, Changes);
        Assert.Equal(3, calls.Count(c => c.Args.Contains("/Discard")));
        Assert.Equal("/Get-MountedImageInfo", calls[^1].Args[0]);
        Assert.True(Directory.Exists(record.Mount));
        Assert.Equal(record, JsonSerializer.Deserialize<MountRecord>(File.ReadAllText(Journal)));
    }

    [Theory]
    [InlineData("index")]
    [InlineData("image")]
    [InlineData("unknown")]
    [InlineData("hive")]
    public async Task StateChangesDuringRemountPollingBlockDiscard(string change)
    {
        Save("Needs Remount");
        int after = 0;
        before = args =>
        {
            if (args[0] != "/Get-MountedImageInfo" || !Changes.Contains("/Remount-Image")) return;
            if (++after == 1)
            {
                inventory[0] = Entry("Needs Remount");
                if (change == "hive") File.WriteAllText(HiveLock, "System");
                return;
            }
            inventory[0] = change switch
            {
                "index" => Entry("OK") with { Index = record.Index + 1 },
                "image" => Entry("OK") with { Image = Other.Image },
                _ => Entry("Estado desconhecido")
            };
        };
        if (change is "index" or "image")
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.RecoverAsync(workspace, default));
        else
            await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default));
        Assert.Equal(new[] { "/Remount-Image" }, Changes);
        Assert.True(File.Exists(Journal));
    }

    [Fact]
    public async Task WrongOwnerOrIndexNeverAuthorizesDiscard()
    {
        Save();
        inventory[0] = Entry("OK") with { Index = record.Index + 1 };
        await Assert.ThrowsAsync<InvalidDataException>(() => manager.RecoverAsync(workspace, default));
        Assert.Empty(Changes);
        Assert.True(File.Exists(Journal));
    }

    [Theory]
    [InlineData("conteudo")]
    [InlineData("identificador")]
    [InlineData("montagem")]
    [InlineData("arquivo")]
    [InlineData("ambigua")]
    [InlineData("indiceDuplicado")]
    [InlineData("nomeDuplicado")]
    public async Task UntrustedJournalDoesNotReachDism(string part)
    {
        Save();
        switch (part)
        {
            case "conteudo": File.WriteAllText(Journal, "{"); break;
            case "indiceDuplicado": File.WriteAllText(Journal, "{\"Index\":7," + JsonSerializer.Serialize(record)[1..]); break;
            case "nomeDuplicado": File.WriteAllText(Journal, "{\"mount\":\"outra\"," + JsonSerializer.Serialize(record)[1..]); break;
            case "identificador": File.WriteAllText(Marker, Guid.NewGuid().ToString("N")); break;
            case "montagem": File.WriteAllText(Journal, JsonSerializer.Serialize(record with { Mount = parent })); break;
            case "arquivo": File.WriteAllText(Journal, JsonSerializer.Serialize(record with { Image = Path.Combine(parent, "outro.wim") })); break;
            case "ambigua": File.WriteAllText(Journal, JsonSerializer.Serialize(record with { Image = Path.Combine(workspace, "job", "..", "outro.wim") })); break;
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => manager.RecoverAsync(workspace, default));
        Assert.Empty(calls);
        Assert.True(File.Exists(Journal));
    }

    [Fact]
    public async Task UnknownListingOrStatusKeepsTheOriginalRecord()
    {
        Save("incompleto");
        listing = () => "Mounted images:\r\nMount Dir : C:\\offline";
        await Assert.ThrowsAsync<InvalidDataException>(() => manager.RecoverAsync(workspace, default));
        listing = null;
        await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default));
        Assert.Empty(Changes);
        Assert.True(File.Exists(Journal));
    }

    [Fact]
    public async Task LostJournalCannotHideAnExternalMountUsingOriginalMedia()
    {
        string original = Directory.CreateDirectory(Path.Combine(workspace, "Original")).FullName;
        try
        {
            inventory.Add(Other with { Image = Path.Combine(original, "sources", "install.wim") });
            await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default));
            Assert.Empty(Changes);
            Assert.True(Directory.Exists(original));
            inventory.Clear();
            await manager.RecoverAsync(workspace, default);
        }
        finally { Directory.Delete(original, false); }
    }

    [Theory]
    [InlineData("nested")]
    [InlineData("parent")]
    [InlineData("image")]
    public async Task OverlappingMountsBlockEvenTargetedDiscard(string relation)
    {
        Save();
        inventory.Add(relation switch
        {
            "nested" => Other with { Mount = Path.Combine(record.Mount, "temporario") },
            "parent" => Other with { Mount = workspace },
            _ => Other with { Image = Path.Combine(record.Mount, "outro.wim") }
        });
        await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default));
        Assert.Empty(Changes);
        Assert.True(File.Exists(Journal));
    }

    [Fact]
    public async Task OrphanWithoutJournalMustBeEmptyAndAbsentFromInventory()
    {
        Directory.CreateDirectory(record.Mount);
        inventory.Add(Entry("OK"));
        await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default));
        inventory.Clear();
        string file = Path.Combine(record.Mount, "protegido");
        File.WriteAllText(file, "preservar");
        await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default));
        Assert.Equal("preservar", File.ReadAllText(file));
        File.Delete(file);
        await manager.RecoverAsync(workspace, default);
        Assert.False(Directory.Exists(record.Mount));
        Assert.Empty(Changes);
    }

    [Fact]
    public async Task CancelBeforeRegistrationIsolatesResidueAndPreservesCancellation()
    {
        using var stop = new CancellationTokenSource();
        before = args =>
        {
            if (args[0] != "/Mount-Image") return;
            Assert.True(File.Exists(Journal));
            File.WriteAllText(Path.Combine(record.Mount, "residuo.txt"), "preservar");
            stop.Cancel();
        };

        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MountAsync(ct: stop.Token, commit: false));
        Assert.Equal(stop.Token, canceled.CancellationToken);
        Assert.Empty(inventory);
        Assert.Equal(new[] { "/Mount-Image" }, Changes);
        var checks = calls.Where(call => call.Args[0] == "/Get-MountedImageInfo").ToArray();
        Assert.Equal(2, checks.Length);
        Assert.All(checks, call => Assert.False(call.Token.CanBeCanceled));
        AssertIsolatedResidue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartupAndAutomaticRecoveryIsolateJournaledResidueOnlyOnce(bool allowGlobalCleanup)
    {
        Save();
        inventory.Clear();
        File.WriteAllText(Path.Combine(record.Mount, "residuo.txt"), "preservar");
        before = args =>
        {
            Assert.Equal("/Get-MountedImageInfo", args[0]);
            // As duas primeiras consultas isolam a pasta. A terceira protege edit.wim.
            Assert.Equal(calls.Count <= 2, File.Exists(Journal));
            Assert.Equal(calls.Count <= 2, Directory.Exists(record.Mount));
        };
        await manager.RecoverAsync(workspace, default, allowGlobalCleanup);
        Assert.Equal(3, calls.Count);
        Assert.Empty(Changes);
        before = null;
        await manager.RecoverAsync(workspace, default, allowGlobalCleanup);
        Assert.Equal(4, calls.Count);
        Assert.Empty(Changes);
        AssertIsolatedResidue();
    }

    private void AssertIsolatedResidue()
    {
        string isolated = Assert.Single(Directory.GetDirectories(parent, "residuos-*"));
        string file = Path.Combine(isolated, "residuo.txt");
        try
        {
            Assert.False(Directory.Exists(record.Mount));
            Assert.False(WimMountManager.HasPending(workspace));
            Assert.Equal("simulação", File.ReadAllText(record.Image));
            Assert.Equal("preservar", File.ReadAllText(file));
            Assert.Contains(messages, message => message.Contains(isolated));
            using var marker = new ResidueEntry(ResidueOrigin.Marker(isolated));
            var origin = ResidueOrigin.Read(isolated, marker);
            Assert.Equal(Path.GetFileName(workspace), origin.Session);
            Assert.Equal(Path.GetFileName(record.Mount), origin.Mount);
            using var destination = new ResidueEntry(isolated);
            Assert.Equal(destination.Identity, origin.Identity);
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(isolated, recursive: false);
            File.Delete(ResidueOrigin.Marker(isolated));
        }
    }

    [Theory]
    [InlineData("mount")]
    [InlineData("hive")]
    [InlineData("journal")]
    public async Task ResidueIsolationRechecksOwnershipAndPreservesBothErrors(string change)
    {
        var primary = new IOException("Falha antes do registro da montagem.");
        string file = Path.Combine(record.Mount, "residuo.txt");
        int checks = 0;
        var changed = record with { Index = record.Index + 1 };
        before = args =>
        {
            if (args[0] == "/Mount-Image")
            {
                File.WriteAllText(file, "preservar");
                throw primary;
            }
            if (args[0] != "/Get-MountedImageInfo" || ++checks != 2) return;
            switch (change)
            {
                case "mount": inventory.Add(Other with { Image = record.Image }); break;
                case "hive": File.WriteAllText(HiveLock, "SYSTEM"); break;
                case "journal": File.WriteAllText(Journal, JsonSerializer.Serialize(changed)); break;
            }
        };

        var failure = await Assert.ThrowsAsync<AggregateException>(() => MountAsync());
        Assert.Collection(failure.InnerExceptions,
            first => Assert.Same(primary, first),
            second =>
            {
                if (change == "journal") Assert.IsType<InvalidDataException>(second);
                else Assert.IsType<IOException>(second);
            });
        Assert.Equal(2, checks);
        Assert.Equal(new[] { "/Mount-Image" }, Changes);
        Assert.Empty(Directory.GetDirectories(parent, "residuos-*"));
        Assert.Equal("preservar", File.ReadAllText(file));
        Assert.Equal("simulação", File.ReadAllText(record.Image));
        Assert.Equal(change == "journal" ? changed : record, JsonSerializer.Deserialize<MountRecord>(File.ReadAllText(Journal)));
        if (change == "hive") Assert.True(File.Exists(HiveLock));
    }

    [Fact]
    public async Task ReplacedJournalCannotAuthorizeDiscardOrRemovalOfAnEmptyDirectory()
    {
        Save();
        var changed = record with { Index = record.Index + 1 };
        before = args =>
        {
            if (args[0] == "/Get-MountedImageInfo") File.WriteAllText(Journal, JsonSerializer.Serialize(changed));
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => manager.RecoverAsync(workspace, default));
        Assert.Empty(Changes);
        Assert.True(Directory.Exists(record.Mount));

        inventory.Clear();
        File.WriteAllText(Journal, JsonSerializer.Serialize(record));
        await Assert.ThrowsAsync<InvalidDataException>(() => manager.RecoverAsync(workspace, default));
        Assert.True(Directory.Exists(record.Mount));
        Assert.Equal(changed, JsonSerializer.Deserialize<MountRecord>(File.ReadAllText(Journal)));
    }

    [Fact]
    public async Task UnregisteredStaleRecordIsRemovedOnlyAfterInventory()
    {
        Save();
        inventory.Clear();
        await manager.RecoverAsync(workspace, default);
        Assert.Empty(Changes);
        Assert.False(File.Exists(Journal));
        Assert.False(Directory.Exists(record.Mount));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GlobalCleanupIsBlockedByOtherMountsEvenIfOneAppearsLate(bool late)
    {
        Save("Invalid");
        if (!late) inventory.Add(Other);
        before = args =>
        {
            if (args[0] == "/Unmount-Image") throw new IOException("inválida");
            if (args[0] != "/Cleanup-Mountpoints") return;
            inventory.Add(Other);
            throw new IOException("ainda inválida");
        };
        await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default, allowGlobalCleanup: true));
        Assert.Contains(Other, inventory);
        Assert.DoesNotContain("/Cleanup-Wim", Changes);
        Assert.Equal(late, Changes.Contains("/Cleanup-Mountpoints"));
        Assert.True(File.Exists(Journal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidOrphanTriesTargetedDiscardThenOnlyNecessaryGlobalCommands(bool legacy)
    {
        Save("Invalid");
        before = args =>
        {
            if (args[0] == "/Unmount-Image" || legacy && args[0] == "/Cleanup-Mountpoints")
                throw new IOException("não liberada");
        };
        await manager.RecoverAsync(workspace, default, allowGlobalCleanup: true);
        Assert.Equal(legacy ? new[] { "/Unmount-Image", "/Cleanup-Mountpoints", "/Cleanup-Wim" }
                            : new[] { "/Unmount-Image", "/Cleanup-Mountpoints" }, Changes);
        Assert.False(File.Exists(Journal));
        Assert.Empty(inventory);
    }

    [Fact]
    public async Task ManualCleanupRechecksInventoryImmediatelyBeforeAnyGlobalAction()
    {
        Save("Invalid");
        int reads = 0;
        before = args =>
        {
            if (args[0] == "/Unmount-Image") throw new IOException("inválida");
            if (args[0] == "/Get-MountedImageInfo" && ++reads == 3) inventory.Add(Other);
        };
        await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default, allowGlobalCleanup: true));
        Assert.Equal(new[] { "/Unmount-Image" }, Changes);
        Assert.Contains(Other, inventory);
        Assert.True(File.Exists(Journal));
    }

    [Fact]
    public async Task CancellationDuringLocalReleasePreventsEvenManualGlobalCleanup()
    {
        Save("Invalid");
        using var stop = new CancellationTokenSource();
        before = args =>
        {
            if (args[0] != "/Unmount-Image") return;
            stop.Cancel();
            throw new IOException("inválida");
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.RecoverAsync(workspace, stop.Token, allowGlobalCleanup: true));
        Assert.Equal(new[] { "/Unmount-Image" }, Changes);
        Assert.True(File.Exists(Journal));
    }

    [Fact]
    public async Task SuccessfulExitWithoutActualReleaseKeepsTheJournalAndDirectory()
    {
        Save();
        listing = () => $"Mounted images:\r\nMount Dir : {record.Mount}\r\nImage File : {record.Image}\r\n" +
            $"Image Index : {record.Index}\r\nStatus : OK\r\nThe operation completed successfully.";
        await Assert.ThrowsAsync<IOException>(() => manager.RecoverAsync(workspace, default));
        Assert.Equal(3, Changes.Length);
        Assert.All(Changes, command => Assert.Equal("/Unmount-Image", command));
        Assert.True(Directory.Exists(record.Mount));
        Assert.Equal(record, JsonSerializer.Deserialize<MountRecord>(File.ReadAllText(Journal)));
    }

    [Fact]
    public async Task RecoveryCanBeCancelledBeforeButNotHalfwayThroughADiscard()
    {
        Save("Needs Remount");
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.RecoverAsync(workspace, new CancellationToken(true)));
        Assert.Empty(calls);
        Assert.True(File.Exists(Journal));
        before = args => { if (args[0] == "/Remount-Image") cancel.Cancel(); };
        // O descarte termina sem interrupção. A consulta separada que autoriza
        // apagar os outros arquivos da sessão deve respeitar o cancelamento.
        var stopped = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.RecoverAsync(workspace, cancel.Token));
        Assert.Equal(cancel.Token, stopped.CancellationToken);
        Assert.True(File.Exists(record.Image));
        Assert.False(Directory.Exists(record.Mount));
        Assert.True(cancel.IsCancellationRequested);
        Assert.Equal(new[] { "/Remount-Image", "/Unmount-Image" }, Changes);
        Assert.All(calls.Skip(1), c => Assert.False(c.Token.CanBeCanceled));
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public async Task SharingViolationRetriesOnlyTargetedDiscard()
    {
        Save();
        int attempts = 0;
        before = args => { if (args[0] == "/Unmount-Image" && ++attempts == 1) throw new IOException("em uso"); };
        await manager.RecoverAsync(workspace, default);
        Assert.Equal(new[] { "/Unmount-Image", "/Unmount-Image" }, Changes);
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public async Task ForeignMountWithUnexpectedNameInsideWorkspacePreventsRecursiveCleanup()
    {
        var folder = Directory.CreateDirectory(Path.Combine(workspace, "outra pasta")).FullName;
        string sentinel = Path.Combine(folder, "intacto");
        File.WriteAllText(sentinel, "conteúdo");
        inventory.Add(Other with { Mount = folder });
        await using var session = Session();
        await Assert.ThrowsAsync<AggregateException>(() => session.RecoverOrphansAsync(default));
        Assert.Equal(MountCheck.Pending, session.Recovery.LastCheck);
        Assert.Equal("conteúdo", File.ReadAllText(sentinel));
        Assert.Empty(Changes);
        Assert.True(File.Exists(Marker));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JournalWithoutValidMarkerCannotBeReportedAsClean(bool directory)
    {
        Save();
        File.Delete(Marker);
        if (directory) Directory.CreateDirectory(Marker);
        await using var session = Session();
        await Assert.ThrowsAsync<AggregateException>(() => session.RecoverOrphansAsync(default));
        Assert.Equal(MountCheck.Pending, session.Recovery.LastCheck);
        Assert.True(File.Exists(Journal));
        Assert.Empty(calls);
    }

    private StudioSession Session() => new(new Progress<MediaProgress>(),
        new StudioSession.RecoveryServices(parent, () => Assert.True(Directory.Exists(parent)),
            _ => Task.CompletedTask, manager.RecoverAsync));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionPassesCancellationToFirstInventoryWithoutStartingRelease(bool manual)
    {
        Save();
        using var stop = new CancellationTokenSource();
        await using var session = Session();
        before = args => { if (args[0] == "/Get-MountedImageInfo") stop.Cancel(); };
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manual ? session.RecoverOrphansAsync(stop.Token) : session.InitializeAsync(stop.Token));
        Assert.Equal(stop.Token, error.CancellationToken);
        Assert.Equal(stop.Token, Assert.Single(calls).Token);
        Assert.Empty(Changes);
        Assert.Equal(MountCheck.Pending, session.Recovery.LastCheck);
        Assert.True(File.Exists(Journal));
    }

    [Fact]
    public async Task OnlyExplicitManualSessionRecoveryCanAuthorizeGlobalCleanup()
    {
        Save("Invalid");
        await using var session = Session();
        session.Recovery.Enabled = true;
        before = args => { if (args[0] == "/Unmount-Image") throw new IOException("inválida"); };
        await Assert.ThrowsAsync<AggregateException>(() => session.InitializeAsync(default));
        Assert.Equal(new[] { "/Unmount-Image", "/Unmount-Image" }, Changes);
        Assert.Equal(MountCheck.Pending, session.Recovery.LastCheck);
        Assert.True(File.Exists(Journal));
        await session.RecoverOrphansAsync(default);
        Assert.Equal("/Cleanup-Mountpoints", Changes[^1]);
        Assert.Equal(MountCheck.Recovered, session.Recovery.LastCheck);
        Assert.False(Directory.Exists(workspace));
    }

    [Fact]
    public async Task NewInterruptedWorkspaceInvalidatesTheEarlierClearCheckEvenWithoutAutomaticRecovery()
    {
        File.Delete(Marker);
        await using var session = Session();
        await session.InitializeAsync(default);
        Assert.Equal(MountCheck.Clear, session.Recovery.LastCheck);
        File.WriteAllText(Marker, Path.GetFileName(workspace));
        Save();
        await Assert.ThrowsAsync<IOException>(() => session.OpenAsync(Path.Combine(parent, "ausente.iso"), default));
        Assert.Equal(MountCheck.Pending, session.Recovery.LastCheck);
        Assert.Empty(calls);
        Assert.True(File.Exists(Journal));
    }

    public void Dispose()
    {
        // Somente as pastas e os arquivos reservados por esta instância.
        if (Directory.Exists(Marker)) Directory.Delete(Marker, false);
        string foreign = Path.Combine(workspace, "outra pasta");
        if (Directory.Exists(foreign))
        {
            File.Delete(Path.Combine(foreign, "intacto"));
            Directory.Delete(foreign, false);
        }
        if (Directory.Exists(record.Mount))
        {
            foreach (string file in Directory.GetFiles(record.Mount)) File.Delete(file);
            Directory.Delete(record.Mount, false);
        }
        if (Directory.Exists(workspace))
        {
            foreach (string file in Directory.GetFiles(workspace)) File.Delete(file);
            Directory.Delete(workspace, false);
        }
        File.Delete(Path.Combine(parent, ".exclusive"));
        Directory.Delete(parent, false);
    }
}
