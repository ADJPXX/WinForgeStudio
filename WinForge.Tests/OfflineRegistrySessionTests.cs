using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.Tests;

public sealed class OfflineRegistrySessionTests
{
    private static readonly Edit Sample = new(Hive.Software, @"Policies\Example", "Enabled", 1);

    [Fact]
    public void NextBootControlSetTakesPrecedenceAndInvalidDataCannotDefaultToOne()
    {
        Assert.Equal(3, WindowsHiveAccess.SelectControlSet(3, 2));
        Assert.Equal(2, WindowsHiveAccess.SelectControlSet(0, 2));
        Assert.Equal(7, WindowsHiveAccess.SelectControlSet(null, 7));
        Assert.Equal(0, WindowsHiveAccess.SelectControlSet("1", 1000));
    }

    [Fact]
    public void AWellFormedHiveTokenCannotAuthorizeAnExternalRegistryFile()
    {
        var engine = new MediaEngine();
        var args = new[] { "load", @"HKLM\WinForge_" + Guid.NewGuid().ToString("N"), @"X:\unowned\SOFTWARE" };
        Assert.Throws<InvalidOperationException>(() => { _ = engine.RunAsync("reg.exe", args, "Teste", default); });
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, nint security);

    [Fact]
    public async Task RegistryEditsRequireTheOwningMountBeforeReadingAnyHive()
    {
        using var lab = new Lab();
        var owner = new MediaEngine();
        var registry = new OfflineRegistry(owner, lab);
        var other = new OfflineRegistry(new MediaEngine(), lab);
        // Nenhum reg.exe é necessário mesmo se a validação regredir.
        File.Delete(Path.Combine(lab.Mount, OfflineRegistry.HiveFile(Sample.Hive)));
        await owner.RunMountedWorkAsync(lab.Mount, async (dir, ct) =>
            await Assert.ThrowsAsync<InvalidOperationException>(() => other.ApplyAsync(dir, [Sample], false, ct)),
            default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => registry.ApplyAsync(lab.Mount, [Sample], false, default));
        Assert.Empty(lab.Markers);
    }

    [Fact]
    public async Task InvalidMountCannotRecoverAnotherSessionsHive()
    {
        using var lab = new Lab();
        lab.LegacyMarker(true);
        string other = Directory.CreateDirectory(Path.Combine(lab.Workspace, "saida")).FullName;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            OfflineRegistrySession.OpenAsync(other, Hive.User, lab, lab, default));
        Assert.Single(lab.Loaded);
        Assert.Single(lab.Markers);
        Assert.Empty(lab.Events);
    }

    [Fact]
    public async Task OneDriveRemovalRequiresAnActiveMountInTheSameEngine()
    {
        using var lab = new Lab();
        string file = Path.Combine(lab.Mount, @"Windows\System32\OneDriveSetup.exe");
        File.WriteAllText(file, "instalador");
        var owner = new MediaEngine();
        var registry = new OfflineRegistry(owner, lab);
        var other = new OfflineRegistry(new MediaEngine(), lab);
        await owner.RunMountedWorkAsync(lab.Mount, async (dir, ct) =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => other.ApplyAsync(dir, [], true, ct));
            Assert.True(File.Exists(file));
        }, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => registry.ApplyAsync(lab.Mount, [], true, default));
        Assert.Equal("instalador", File.ReadAllText(file));
    }

    [Fact]
    public async Task OneDriveRemovalPreservesReadOnlyHardLinkInComponentStore()
    {
        using var lab = new Lab();
        string installer = Path.Combine(lab.Mount, @"Windows\System32\OneDriveSetup.exe");
        string other = Path.Combine(lab.Mount, @"Windows\WinSxS\Sample\OneDriveSetup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllText(other, "componente compartilhado");
        if (!CreateHardLinkW(installer, other, 0))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            File.SetAttributes(other, FileAttributes.ReadOnly);
            using (var target = File.OpenHandle(installer))
                Assert.True(File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly));
            await lab.Registry.ApplyAsync(lab.Mount, [], true, default);
            Assert.False(Path.Exists(installer));
            Assert.Equal("componente compartilhado", File.ReadAllText(other));
            using var remaining = File.OpenHandle(other);
            Assert.True(File.GetAttributes(remaining).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            if (File.Exists(other)) File.SetAttributes(other, FileAttributes.Normal);
            if (File.Exists(installer)) File.SetAttributes(installer, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task OneDriveRemovalOnlyDeletesBothDesignatedInstallersInTheMount()
    {
        using var lab = new Lab();
        string native = Path.Combine(lab.Mount, @"Windows\System32\OneDriveSetup.exe");
        string wow = Path.Combine(lab.Mount, @"Windows\SysWOW64\OneDriveSetup.exe");
        string unrelated = Path.Combine(lab.Mount, @"Windows\Temp\OneDriveSetup.exe");
        string outside = Path.Combine(lab.Workspace, @"Windows\System32\OneDriveSetup.exe");
        foreach (string file in new[] { native, wow, unrelated, outside })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, file);
        }
        await lab.Registry.ApplyAsync(lab.Mount, [], true, default);
        Assert.False(Path.Exists(native));
        Assert.False(Path.Exists(wow));
        Assert.Equal(unrelated, File.ReadAllText(unrelated));
        Assert.Equal(outside, File.ReadAllText(outside));
    }

    [Fact]
    public async Task CancelledOneDriveRemovalPreservesTheInstallerDuringRetry()
    {
        using var lab = new Lab();
        using var cts = new CancellationTokenSource();
        string file = Path.Combine(lab.Mount, @"Windows\System32\OneDriveSetup.exe");
        File.WriteAllText(file, "instalador");
        Task apply;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            apply = lab.Registry.ApplyAsync(lab.Mount, [], true, cts.Token);
            Assert.False(apply.IsCompleted);
            cts.Cancel();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => apply);
        Assert.Equal("instalador", File.ReadAllText(file));
        Assert.DoesNotContain(lab.Messages, m => m.Contains("Instalador removido"));
    }

    [Fact]
    public async Task OneDriveRemovalRejectsDirectoryWithInstallerName()
    {
        using var lab = new Lab();
        string directory = Path.Combine(lab.Mount, @"Windows\System32\OneDriveSetup.exe");
        Directory.CreateDirectory(directory);
        string sentinel = Path.Combine(directory, "preservar.txt");
        File.WriteAllText(sentinel, "preservar");
        await Assert.ThrowsAnyAsync<IOException>(() => lab.Registry.ApplyAsync(lab.Mount, [], true, default));
        Assert.Equal("preservar", File.ReadAllText(sentinel));
        Assert.DoesNotContain(lab.Messages, m => m.Contains("Instalador removido"));
    }

    [Fact]
    public async Task OneDriveRemovalRetriesTemporaryFileLocks()
    {
        using var lab = new Lab();
        string file = Path.Combine(lab.Mount, @"Windows\System32\OneDriveSetup.exe");
        File.WriteAllText(file, "teste");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        using var handle = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var apply = lab.Registry.ApplyAsync(lab.Mount, [], true, default);
        Assert.Contains(lab.Messages, m => m.Contains("Removendo System32"));
        Assert.False(apply.IsCompleted);
        handle.Dispose();
        await apply;
        Assert.False(File.Exists(file));
        Assert.Contains(lab.Messages, m => m.Contains("Instalador removido de System32"));
    }

    [Theory]
    [InlineData(0x80000008u, true)]  // WIMMount
    [InlineData(0xA0000003u, false)] // junction
    [InlineData(0xA000000Cu, false)] // symlink
    [InlineData(0x80000017u, false)] // WOF
    [InlineData(0x80000000u, false)]
    [InlineData(0u, false)]
    public void OnlyWimMountReparseTagsAreAllowedInsideTheImage(uint tag, bool expected) =>
        Assert.Equal(expected, WimPath.IsWimTag(tag));

    // A montagem e os arquivos são temporários. Nenhum comando reg.exe toca o computador de teste.
    private sealed class Lab : IDisposable, IHiveAccess, IProgress<MediaProgress>
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("WinForgeHive-");
        public string Workspace { get; }
        public string Mount { get; }
        public OfflineRegistry Registry => new(this, this);
        public string[] Markers => Directory.GetFiles(Workspace, ".hive-*.lock");
        public HashSet<string> Loaded { get; } = [];
        public List<string> Events { get; } = [];
        public List<string> Messages { get; } = [];
        public List<string> Roots { get; } = [];
        public List<int> Delays { get; } = [];
        public List<CancellationToken> UnloadTokens { get; } = [];
        public int FailedUnloads { get; set; }
        public bool ReturnSuccessWhileLoaded { get; init; }
        public bool TimeoutOnFinalization { get; init; }
        public bool FaultyProgress { get; init; }
        public Action? AfterLoad { get; init; }
        public Action? OnWrite { get; init; }
        public Action? BeforeUnload { get; init; }
        public Func<Task>? DuringRetry { get; init; }

        public Lab()
        {
            string id = Guid.NewGuid().ToString("N");
            Workspace = root.CreateSubdirectory(id).FullName;
            File.WriteAllText(Path.Combine(Workspace, ".winforge"), id);
            Mount = Directory.CreateDirectory(Path.Combine(Workspace, "mount-00000001")).FullName;
            foreach (var kind in Enum.GetValues<Hive>())
            {
                string file = Path.Combine(Mount, OfflineRegistry.HiveFile(kind));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, kind.ToString());
            }
        }

        public void Dispose() => root.Delete(recursive: true);

        public string LegacyMarker(bool loaded)
        {
            string token = Guid.NewGuid().ToString("N");
            File.WriteAllText(Path.Combine(Workspace, $".hive-{token}.lock"), Hive.User.ToString());
            if (loaded) Loaded.Add(OfflineRegistry.Root(token));
            return token;
        }

        public Task<OfflineRegistrySession> OpenAsync() =>
            OfflineRegistrySession.OpenAsync(Mount, Hive.Software, this, this, CancellationToken.None);

        public void Report(MediaProgress value)
        {
            if (FaultyProgress) throw new IOException("Observador indisponível.");
            Messages.Add(value.Message);
        }

        public bool IsLoaded(string token) => Loaded.Contains(OfflineRegistry.Root(token));

        public Task ExecuteAsync(string[] args, CancellationToken ct)
        {
            Assert.Matches(@"^HKLM\\WinForge_[a-f0-9]{32}$", args[1]);
            string token = args[1].Split('_')[1];
            Assert.Contains(Path.Combine(Workspace, $".hive-{token}.lock"), Markers);
            Events.Add(args[0]);
            if (args[0] == "load")
            {
                Assert.True(File.Exists(args[2]));
                Assert.True(Loaded.Add(args[1]));
                Roots.Add(args[1]);
                AfterLoad?.Invoke();
                ct.ThrowIfCancellationRequested();
            }
            else
            {
                Assert.Equal("unload", args[0]);
                UnloadTokens.Add(ct);
                BeforeUnload?.Invoke();
                if (FailedUnloads-- > 0)
                {
                    if (ReturnSuccessWhileLoaded) return Task.CompletedTask;
                    throw new IOException("Arquivo de log ocupado.");
                }
                Assert.True(Loaded.Remove(args[1]));
            }
            return Task.CompletedTask;
        }

        public int ReadControlSet(string token)
        {
            Assert.True(IsLoaded(token));
            Events.Add("select");
            return 7;
        }

        public void Write(string token, string relative, Edit edit)
        {
            Assert.True(IsLoaded(token));
            using var handle = File.Open(Path.Combine(Mount, OfflineRegistry.HiveFile(edit.Hive)),
                FileMode.Open, FileAccess.Read, FileShare.None);
            Events.Add("write " + relative);
            OnWrite?.Invoke();
        }

        public Task ReleaseHandlesAsync()
        {
            // Falha se o acesso anterior ainda possui um handle para o arquivo.
            foreach (var kind in Enum.GetValues<Hive>())
            {
                using var handle = File.Open(Path.Combine(Mount, OfflineRegistry.HiveFile(kind)),
                    FileMode.Open, FileAccess.Read, FileShare.None);
            }
            Events.Add("collect");
            return TimeoutOnFinalization ? Task.FromException(new TimeoutException()) : Task.CompletedTask;
        }

        public Task DelayAsync(int milliseconds)
        {
            Delays.Add(milliseconds);
            return DuringRetry?.Invoke() ?? Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AllFourHivesGetSeparateTokensAndShortLivedHandles()
    {
        using var lab = new Lab();
        using var job = File.Open(Path.Combine(lab.Workspace, ".winforge"), FileMode.Open, FileAccess.Read, FileShare.None);
        Edit[] edits = [Sample, new(Hive.System, @"CurrentControlSet\Services\Spooler", "Start", 3),
            new(Hive.Default, "Keyboard", "Test", 1), new(Hive.User, "Software", "Test", 1)];
        await lab.Registry.ApplyAsync(lab.Mount, edits, false, default);
        Assert.Equal(4, lab.Roots.Distinct().Count());
        Assert.Contains(@"write ControlSet007\Services\Spooler", lab.Events);
        Assert.Equal(4, lab.Events.Count(x => x == "collect"));
        Assert.Empty(lab.Loaded);
        Assert.Empty(lab.Markers);
        foreach (var type in new[] { typeof(OfflineRegistrySession), typeof(OfflineRegistry), typeof(WindowsHiveAccess) })
            Assert.DoesNotContain(type.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance |
                BindingFlags.Static), f => f.FieldType == typeof(RegistryKey));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentDisposalsShareASingleUnload(bool syncFirst)
    {
        using var lab = new Lab();
        var session = await lab.OpenAsync();
        if (syncFirst) session.Dispose();
        await Task.WhenAll(session.DisposeAsync().AsTask(), session.DisposeAsync().AsTask(), Task.Run(session.Dispose));
        Assert.Equal(new[] { "load", "collect", "unload" }, lab.Events);
        Assert.Throws<ObjectDisposedException>(() => session.Write(Sample));
        Assert.Empty(lab.Markers);
    }

    [Fact]
    public async Task SynchronousDisposeRetriesWithoutNeedingTheCallersDispatcher()
    {
        using var lab = new Lab
        {
            FailedUnloads = 1,
            DuringRetry = async () => await Task.Yield(),
            BeforeUnload = () => Assert.Null(SynchronizationContext.Current)
        };
        var session = await lab.OpenAsync();
        await ShutdownTests.WithoutDispatcher(session.Dispose);
        await session.DisposeAsync();
        Assert.Equal(new[] { "load", "collect", "unload", "unload" }, lab.Events);
        Assert.Empty(lab.Loaded);
        Assert.Empty(lab.Markers);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetriesAreCappedAndMustVerifyThatTheHiveActuallyDisappeared(bool falseSuccess)
    {
        using var lab = new Lab { FailedUnloads = 5, ReturnSuccessWhileLoaded = falseSuccess };
        await lab.Registry.ApplyAsync(lab.Mount, [Sample], false, default);
        Assert.Equal(new[] { 250, 500, 1000, 2000, 2000 }, lab.Delays);
        Assert.Equal(6, lab.UnloadTokens.Count);
        Assert.Empty(lab.Markers);
        Assert.Empty(lab.Loaded);
    }

    [Fact]
    public async Task FailedWriteDoesNotSkipReleaseOrTheSpecificLog()
    {
        using var lab = new Lab { OnWrite = () => throw new InvalidDataException("Acesso negado.") };
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            lab.Registry.ApplyAsync(lab.Mount, [Sample, Sample], false, default));
        Assert.Equal(new[] { "load", @"write Policies\Example", "collect", "unload" }, lab.Events);
        Assert.Contains(lab.Messages, x => x.Contains(Sample.Key) && x.Contains(Sample.Name) && x.Contains("Acesso negado"));
        Assert.Empty(lab.Markers);
    }

    [Fact]
    public async Task FailedWriteAndFailedCleanupPreserveBothErrorsAndTheJournalForRecovery()
    {
        using var lab = new Lab { FailedUnloads = 6, OnWrite = () => throw new ArgumentException("Valor inválido.") };
        var failure = await Assert.ThrowsAsync<AggregateException>(() =>
            lab.Registry.ApplyAsync(lab.Mount, [Sample], false, default));
        Assert.IsType<ArgumentException>(failure.InnerExceptions[0]);
        Assert.IsType<IOException>(failure.InnerExceptions[1]);
        Assert.Equal(6, lab.UnloadTokens.Count);
        Assert.Single(lab.Loaded);
        Assert.Single(lab.Markers);
        await lab.Registry.RecoverAsync(lab.Workspace);
        Assert.Empty(lab.Loaded);
        Assert.Empty(lab.Markers);
    }

    [Fact]
    public async Task CancellationAfterTheKernelLoadStillReleasesTheHiveWithAnIndependentToken()
    {
        using var cts = new CancellationTokenSource();
        using var lab = new Lab { AfterLoad = cts.Cancel, FailedUnloads = 1 };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            lab.Registry.ApplyAsync(lab.Mount, [Sample], false, cts.Token));
        Assert.Equal(new[] { "load", "collect", "unload", "unload" }, lab.Events);
        Assert.All(lab.UnloadTokens, ct => Assert.False(ct.CanBeCanceled));
        Assert.Empty(lab.Markers);
        Assert.Empty(lab.Loaded);
    }

    [Fact]
    public async Task PreCancelledSessionLeavesNoMarkerOrCommands()
    {
        using var lab = new Lab();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            lab.Registry.ApplyAsync(lab.Mount, [Sample], false, new CancellationToken(true)));
        Assert.Empty(lab.Markers);
        Assert.Empty(lab.Events);
    }

    [Fact]
    public async Task ForeignWorkspaceCannotAuthorizeRecoveryOfAHive()
    {
        using var lab = new Lab();
        lab.LegacyMarker(true);
        File.WriteAllText(Path.Combine(lab.Workspace, ".winforge"), Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAsync<InvalidDataException>(() => lab.Registry.RecoverAsync(lab.Workspace));
        Assert.Single(lab.Markers);
        Assert.Single(lab.Loaded);
        Assert.Empty(lab.Events);
    }

    [Fact]
    public async Task StaleJournalIsRecoveredBeforeANewLoad()
    {
        using var lab = new Lab();
        string old = lab.LegacyMarker(true);
        lab.LegacyMarker(false);
        await lab.Registry.ApplyAsync(lab.Mount, [Sample], false, default);
        Assert.Equal(new[] { "collect", "unload", "load", @"write Policies\Example", "collect", "unload" }, lab.Events);
        Assert.DoesNotContain(OfflineRegistry.Root(old), lab.Roots);
        Assert.Empty(lab.Markers);
    }

    [Fact]
    public async Task ActiveOrMalformedMarkersNeverAuthorizeUnloading()
    {
        using var lab = new Lab();
        await using (var session = await lab.OpenAsync())
        {
            await Assert.ThrowsAsync<AggregateException>(() => lab.Registry.RecoverAsync(lab.Workspace));
            Assert.Single(lab.Loaded);
        }
        File.WriteAllText(Path.Combine(lab.Workspace, ".hive-WinForge_invalid.lock"), "Software");
        File.WriteAllText(Path.Combine(lab.Workspace, $".hive-{Guid.NewGuid():N}.lock"), "Unexpected");
        var error = await Assert.ThrowsAsync<AggregateException>(() => lab.OpenAsync());
        Assert.Equal(2, error.InnerExceptions.Count);
        Assert.Single(lab.UnloadTokens);
        Assert.Equal(2, lab.Markers.Length);
    }

    [Fact]
    public async Task SlowFinalizersAndBrokenLoggerDoNotSuppressRelease()
    {
        using var lab = new Lab { TimeoutOnFinalization = true, FaultyProgress = true, FailedUnloads = 1 };
        await lab.Registry.ApplyAsync(lab.Mount, [Sample], false, default);
        Assert.Equal(2, lab.UnloadTokens.Count);
        Assert.Empty(lab.Markers);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnknownChildExitPreventsMoreCommandsOrJournalRemoval(bool duringLoad)
    {
        static void Fail() => throw new ProcessCleanupException("Saída sem confirmação.", new IOException());
        using var lab = new Lab { AfterLoad = duringLoad ? Fail : null, BeforeUnload = duringLoad ? null : Fail };
        await Assert.ThrowsAsync<ProcessCleanupException>(() =>
            lab.Registry.ApplyAsync(lab.Mount, [Sample], false, default));
        Assert.Single(lab.Markers);
        Assert.Single(lab.Loaded);
        Assert.Equal(duringLoad ? 0 : 1, lab.UnloadTokens.Count);
        Assert.Empty(lab.Delays);
    }
}
