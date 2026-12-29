using System.Diagnostics;
using System.Runtime.InteropServices;
using WinForge.Core;

namespace WinForge.Tests;

/// <summary>Dados sintéticos em diretório temporário, inclusive o inventário de montagens.</summary>
public sealed class ResidueSessionTests : IAsyncLifetime
{
    private readonly DirectoryInfo lab = Directory.CreateTempSubdirectory("WinForge-Residuos-");
    private readonly Xunit.Abstractions.ITestOutputHelper log;
    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly string mount = "mount-" + Guid.NewGuid().ToString("N");
    private readonly StudioSession session;
    private readonly string folder;
    private string FilePath => Path.Combine(folder, "pasta", "arquivo.bin");
    private string Marker => ResidueOrigin.Marker(folder);
    private string Workspace => Path.Combine(lab.FullName, id);
    private int checks;
    private Action<int>? before;
    private string inventory = "No mounted images found.";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateHardLinkW(string link, string existing, nint security);

    public ResidueSessionTests(Xunit.Abstractions.ITestOutputHelper log)
    {
        this.log = log;
        folder = lab.CreateSubdirectory("residuos-" + Guid.NewGuid().ToString("N")).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllBytes(FilePath, [1, 2, 3, 4]);
        File.WriteAllBytes(Path.Combine(folder, "outro"), [5]);
        using var entry = new ResidueEntry(folder);
        new ResidueOrigin(Path.GetFileName(folder), id, mount, DateTimeOffset.UtcNow, entry.Identity).Save(folder);
        var service = new OrphanCleanupService(RunAsync, _ => { });
        session = new StudioSession(new Progress<MediaProgress>(), new StudioSession.RecoveryServices(lab.FullName,
            () => { }, _ => throw new InvalidOperationException(), (_, _, _) => throw new InvalidOperationException(),
            service.RequireWorkspaceIdleAsync));
    }

    private Task<string> RunAsync(string stage, CancellationToken ct, params string[] args)
    {
        Assert.Equal("/Get-MountedImageInfo", Assert.Single(args));
        checks++;
        before?.Invoke(checks);
        return Task.FromResult($"Mounted images:\r\n{inventory}\r\nThe operation completed successfully.");
    }

    public Task InitializeAsync() => session.InitializeAsync(default);

    private async Task<IsolatedResidue> ListAsync() => Assert.Single(await session.ListResiduesAsync(default));

    [Fact]
    public void TreeLimitBlocksBeforeOrderingOrModifyingEntries()
    {
        using var tree = new ResidueTree();
        var error = Assert.Throws<IOException>(() => tree.Inspect(folder, null, false, default, maxEntries: 2));
        Assert.Contains("Limite", error.Message);
        Assert.Contains("2", error.Message);
        Assert.True(File.Exists(FilePath));
    }

    [Fact]
    public async Task StreamsWinSxSTreeAndReleasesHandlesBeforeTheSecondQuery()
    {
        // A medição de escala é optativa. O modo de regressão ainda exige vários lotes.
        int files = Environment.GetEnvironmentVariable("WINFORGE_TEST_WINSXS") == "1" ? 250_000 : 1_100;
        string winsxs = Directory.CreateDirectory(Path.Combine(folder, "Windows", "WinSxS")).FullName;
        var timer = Stopwatch.StartNew();
        string path = winsxs;
        for (int i = 0; i < files; i++)
        {
            if (i % 1000 == 0)
                path = Directory.CreateDirectory(Path.Combine(winsxs, $"amd64_componente_{i:D6}")).FullName;
            using var stream = File.Create(Path.Combine(path, $"biblioteca_{i:D6}.dll"));
        }
        using var self = Process.GetCurrentProcess();
        int baseline = self.HandleCount;
        var item = await ListAsync();
        Assert.True(item.CanDelete, item.BlockReason);
        Assert.Equal(files + 6 + (files + 999) / 1000, item.Entries);
        Assert.Equal(5, item.SizeBytes);
        int during = 0;
        before = count =>
        {
            if (count != 3) return;
            self.Refresh();
            during = self.HandleCount;
            // O arquivo continua verificável, sem exigir um handle retido para cada folha.
            using var reopened = File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal(4L, reopened.Length);
        };
        await session.DeleteResidueAsync(item, default);
        Assert.Equal(3, checks);
        Assert.False(Directory.Exists(folder));
        Assert.False(File.Exists(Marker));
        Assert.Empty(Directory.EnumerateFiles(lab.FullName, ".residue-*.tmp"));
        log.WriteLine($"Entradas {item.Entries}, handles antes {baseline}, segunda consulta {during}, tempo {timer.Elapsed}");
        Assert.InRange(during, 1, baseline + 768);
    }

    [Fact]
    public void CancelDuringManifestClosesAllHandlesWithoutDeletingData()
    {
        using var stop = new CancellationTokenSource();
        for (int i = 0; i < 600; i++) File.WriteAllBytes(Path.Combine(folder, $"{i}.tmp"), []);
        var initialFiles = Directory.GetFiles(lab.FullName).Order().ToArray();
        using var marker = new ResidueEntry(Marker);
        var origin = ResidueOrigin.Read(folder, marker);
        using (var tree = new ResidueTree())
            Assert.ThrowsAny<OperationCanceledException>(() => tree.Inspect(folder, origin, true, stop.Token,
                progress: (count, _) => { if (count >= 512) stop.Cancel(); }));
        Assert.Equal(initialFiles, Directory.GetFiles(lab.FullName).Order());
        Assert.Equal(602, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
        using var exclusive = File.Open(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.CanWrite);
    }

    [Fact]
    public async Task SameLengthReplacementDuringLastInventoryBlocksTheWholeDeletion()
    {
        var item = await ListAsync();
        string outside = Path.Combine(lab.FullName, "preservado");
        before = count =>
        {
            if (count != 3) return;
            File.Move(FilePath, outside);
            File.Copy(outside, FilePath);
        };
        await Assert.ThrowsAnyAsync<IOException>(() => session.DeleteResidueAsync(item, default));
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(FilePath));
        Assert.True(File.Exists(Path.Combine(folder, "outro")));
        Assert.True(File.Exists(Marker));
    }

    [Fact]
    public async Task RemovingOneItemCannotClearTheStatusOfAnother()
    {
        var legacy = lab.CreateSubdirectory("residuos-" + Guid.NewGuid().ToString("N"));
        var item = Assert.Single(await session.ListResiduesAsync(default), row => row.CanDelete);
        Assert.Equal(1, checks);
        await session.DeleteResidueAsync(item, default);
        Assert.Equal(3, checks);
        Assert.True(Directory.Exists(legacy.FullName));
        Assert.Equal(MountCheck.Isolated, session.Recovery.LastCheck);
    }

    [Theory]
    [InlineData("volume")]
    [InlineData("high")]
    [InlineData("low")]
    public async Task VolumeAndBothHalvesOfThePhysicalIdentityMustMatch(string field)
    {
        ResidueOrigin origin;
        using (var marker = new ResidueEntry(Marker)) origin = ResidueOrigin.Read(folder, marker);
        var value = origin.Identity;
        var changed = field switch
        {
            "volume" => value with { Volume = value.Volume ^ 1UL },
            "high" => value with { High = value.High ^ 1UL },
            _ => value with { Low = value.Low ^ 1UL }
        };
        File.Delete(Marker);
        (origin with { Identity = changed }).Save(folder);
        var item = await ListAsync();
        Assert.False(item.CanDelete);
        Assert.True(File.Exists(FilePath));
    }

    [Fact]
    public async Task ExplicitDeletionRechecksTwiceAndRemovesOnlyTheConfirmedObject()
    {
        var other = lab.CreateSubdirectory("residuos-sem-identidade");
        var item = await ListAsync();
        Assert.True(item.CanDelete, item.BlockReason);
        Assert.Equal(folder, item.Path);
        Assert.Equal(Path.Combine(Workspace, mount), item.Origin);
        Assert.NotNull(item.IsolatedAtUtc);
        Assert.Equal(5L, item.SizeBytes);
        Assert.Equal(MountCheck.Isolated, session.Recovery.LastCheck);
        Assert.True(File.Exists(FilePath));
        Assert.Equal(1, checks);
        checks = 0;
        await session.DeleteResidueAsync(item, default);
        Assert.Equal(2, checks);
        Assert.False(Directory.Exists(folder));
        Assert.False(File.Exists(Marker));
        Assert.True(Directory.Exists(other.FullName));
        Assert.Equal(MountCheck.Clear, session.Recovery.LastCheck);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteResidueAsync(item, default));
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("corrupt")]
    [InlineData("replaced")]
    [InlineData("hardlink")]
    [InlineData("junction")]
    [InlineData("journal")]
    [InlineData("hive")]
    public async Task UntrustedResiduesRemainListedAndPreserved(string kind)
    {
        string outside = Path.Combine(lab.FullName, "externo");
        switch (kind)
        {
            case "legacy": File.Delete(Marker); break;
            case "corrupt": File.WriteAllText(Marker, "{}"); break;
            case "replaced":
                Directory.Move(folder, outside);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllBytes(FilePath, [1, 2, 3, 4]);
                break;
            case "hardlink":
                Assert.True(CreateHardLinkW(outside, FilePath, 0));
                break;
            case "junction":
                Directory.CreateDirectory(outside);
                using (var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
                    Arguments = @"/d /c mklink /J junction ..\externo"
                })!)
                {
                    Assert.True(process.WaitForExit(10000));
                    Assert.Equal(0, process.ExitCode);
                }
                break;
            case "journal": File.WriteAllText(Path.Combine(folder, WimMountManager.JournalName), "{}"); break;
            case "hive": File.WriteAllText(Path.Combine(folder, ".hive-1.lock"), "SOFTWARE"); break;
        }
        var item = await ListAsync();
        Assert.False(item.CanDelete);
        Assert.NotNull(item.BlockReason);
        if (kind == "legacy") Assert.Equal(5L, item.SizeBytes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteResidueAsync(item, default));
        Assert.True(File.Exists(FilePath));
    }

    [Fact]
    public async Task ForgedStaleOrChangedItemsAreNeverAuthorized()
    {
        var old = await ListAsync();
        var current = await ListAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteResidueAsync(old, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteResidueAsync(
            current with { Path = lab.FullName }, default));
        File.Move(FilePath, Path.Combine(lab.FullName, "original"));
        File.WriteAllBytes(FilePath, [1, 2, 3, 4]);
        await Assert.ThrowsAsync<IOException>(() => session.DeleteResidueAsync(current, default));
        Assert.True(File.Exists(FilePath));
    }

    [Theory]
    [InlineData("mount")]
    [InlineData("image")]
    [InlineData("journal")]
    [InlineData("hive")]
    [InlineData("cancel")]
    [InlineData("incomplete")]
    public async Task SecondInventoryCanStillBlockAllDeletion(string issue)
    {
        var item = await ListAsync();
        using var stop = new CancellationTokenSource();
        checks = 0;
        before = count =>
        {
            if (count != 2) return;
            switch (issue)
            {
                case "mount":
                case "image":
                    string target = issue == "mount" ? folder : @"C:\outro";
                    string image = issue == "image" ? Path.Combine(Workspace, "edit.wim") : @"C:\fora.wim";
                    inventory = $"Mount Dir : {target}\r\nImage File : {image}\r\nImage Index : 1\r\nStatus : Invalid";
                    break;
                case "journal":
                case "hive":
                    Directory.CreateDirectory(Workspace);
                    File.WriteAllText(Path.Combine(Workspace,
                        issue == "journal" ? WimMountManager.JournalName : ".hive-1.lock"), "pendente");
                    break;
                case "cancel": stop.Cancel(); break;
                case "incomplete": inventory = "Mount Dir : " + folder; break;
            }
        };
        var error = await Record.ExceptionAsync(() => session.DeleteResidueAsync(item, stop.Token));
        Assert.True(error is IOException or OperationCanceledException or InvalidDataException, error?.ToString());
        Assert.Equal(2, checks);
        Assert.True(File.Exists(Marker));
        Assert.True(File.Exists(FilePath));
        Assert.True(File.Exists(Path.Combine(folder, "outro")));
    }

    public async Task DisposeAsync()
    {
        await session.DisposeAsync();
        string link = Path.Combine(folder, "junction");
        if (Directory.Exists(link)) Directory.Delete(link, recursive: false);
        lab.Delete(recursive: true);
    }
}
