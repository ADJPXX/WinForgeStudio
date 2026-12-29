using WinForge.Core;

namespace WinForge.Tests;

public sealed class MediaStagingTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("WinForgeStaging-");
    public void Dispose() => root.Delete(recursive: true);

    private sealed class Observer(Action? onCopy = null) : IProgress<MediaProgress>
    {
        public void Report(MediaProgress value)
        {
            if (value.Message.StartsWith("Copiando ", StringComparison.Ordinal)) onCopy?.Invoke();
        }
    }

    [Theory]
    [InlineData("install.wim")]
    [InlineData("install.esd")]
    public async Task CopyPreservesEmptyFoldersHiddenFilesAndLargeBlocksAndSkipsOnlyTheSelectedFile(string install)
    {
        var source = root.CreateSubdirectory("Original");
        var sources = source.CreateSubdirectory("sources");
        var nested = source.CreateSubdirectory(new string('a', 96)).CreateSubdirectory(new string('b', 96));
        nested.CreateSubdirectory("vazia");
        var excluded = Path.Combine(sources.FullName, install);
        File.WriteAllText(excluded, "não copiar");
        File.WriteAllText(Path.Combine(nested.FullName, install), "manter");
        File.WriteAllBytes(Path.Combine(nested.FullName, "vazio.bin"), []);
        var hidden = Path.Combine(source.FullName, "oculto.txt");
        File.WriteAllText(hidden, "mídia");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var data = new byte[1024 * 1024 + 37];
        new Random(13).NextBytes(data);
        File.WriteAllBytes(Path.Combine(sources.FullName, "boot.wim"), data);
        string output = Path.Combine(root.FullName, "DVD");
        await using var session = new StudioSession(new Observer());
        await session.CopyMediaAsync(source.FullName, output, excluded.ToUpperInvariant(), default);

        var destination = Path.Combine(output, Path.GetRelativePath(source.FullName, nested.FullName));
        Assert.True(Directory.Exists(Path.Combine(destination, "vazia")));
        Assert.Equal("manter", File.ReadAllText(Path.Combine(destination, install)));
        Assert.Empty(File.ReadAllBytes(Path.Combine(destination, "vazio.bin")));
        string hiddenCopy = Path.Combine(output, "oculto.txt");
        Assert.Equal("mídia", File.ReadAllText(hiddenCopy));
        Assert.True(File.GetAttributes(hiddenCopy).HasFlag(FileAttributes.Hidden));
        Assert.Equal(File.GetLastWriteTimeUtc(hidden), File.GetLastWriteTimeUtc(hiddenCopy));
        Assert.False(File.Exists(Path.Combine(output, "sources", install)));
        Assert.Equal("não copiar", File.ReadAllText(excluded));
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(output, "sources", "boot.wim")));
    }

    [Fact]
    public async Task CopyRejectsOverlappingDirectoriesAndNeverOverwritesExistingFiles()
    {
        var source = root.CreateSubdirectory("Original");
        var output = root.CreateSubdirectory("DVD");
        string exclude = Path.Combine(source.FullName, "install.wim");
        string target = Path.Combine(output.FullName, "boot.wim");
        File.WriteAllText(Path.Combine(source.FullName, "boot.wim"), "novo");
        File.WriteAllText(target, "anterior");
        await using var session = new StudioSession(new Observer());
        await Assert.ThrowsAsync<IOException>(() => session.CopyMediaAsync(source.FullName, root.FullName, exclude, default));
        await Assert.ThrowsAsync<IOException>(() => session.CopyMediaAsync(root.FullName, output.FullName, exclude, default));
        await Assert.ThrowsAsync<IOException>(() => session.CopyMediaAsync(source.FullName, output.FullName, exclude, default));
        Assert.Equal("anterior", File.ReadAllText(target));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CanceledOrChangedSourceStopsBeforeCreatingTheDestinationFile(bool cancel)
    {
        var source = root.CreateSubdirectory("Original");
        var file = Path.Combine(source.FullName, "boot.wim");
        using (var handle = File.Create(file)) handle.SetLength(16_000_001);
        string output = Path.Combine(root.FullName, "DVD");
        using var stop = new CancellationTokenSource();
        await using var session = new StudioSession(new Observer(() =>
        {
            if (cancel) stop.Cancel();
            else File.WriteAllText(file, "origem alterada");
        }));
        Task Copy() => session.CopyMediaAsync(source.FullName, output, Path.Combine(source.FullName, "install.wim"), stop.Token);
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(Copy);
        else await Assert.ThrowsAsync<InvalidDataException>(Copy);
        Assert.False(File.Exists(Path.Combine(output, "boot.wim")));
        using var exclusive = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(exclusive.CanRead);
    }

    [Fact]
    public async Task DetectionAndRecoveryRecognizeExactlyTheSameCopies()
    {
        var job = root.CreateSubdirectory(Guid.NewGuid().ToString("N"));
        File.WriteAllText(Path.Combine(job.FullName, ".winforge"), job.Name);
        var unrelated = job.CreateSubdirectory("build-abcdefgz");
        string unknown = Path.Combine(job.FullName, "scan-01234567.wim");
        File.WriteAllText(unknown, "manter");
        Assert.False(StudioSession.HasInterruptedWork(job.FullName));

        foreach (var name in new[] { "build-ABCDEF12", $"build-{Guid.NewGuid():N}", $"scan-{Guid.NewGuid():N}.wim" })
        {
            var path = Path.Combine(job.FullName, name);
            if (name.StartsWith("build-", StringComparison.Ordinal)) Directory.CreateDirectory(path);
            else File.WriteAllText(path, "inventário");
            Assert.True(StudioSession.HasInterruptedWork(job.FullName));
            await StudioSession.ReleaseInterruptedCopiesAsync(job.FullName);
            Assert.False(Path.Exists(path));
            Assert.False(StudioSession.HasInterruptedWork(job.FullName));
        }
        Assert.Equal("manter", File.ReadAllText(unknown));
        Assert.True(Directory.Exists(unrelated.FullName));
    }

    [Theory]
    [InlineData("mount-desconhecido")]
    [InlineData(".hive-desconhecida.lock")]
    [InlineData("active_mounts.json")]
    public async Task PendingMountOrHiveAlwaysPreventsCleanupEvenAfterPublication(string name)
    {
        var path = Path.Combine(root.FullName, name);
        if (name.StartsWith("mount-", StringComparison.Ordinal)) Directory.CreateDirectory(path);
        else File.WriteAllText(path, "pendente");
        Assert.True(StudioSession.HasInterruptedWork(root.FullName));
        bool deleted = false;
        var result = new Product(Path.Combine(root.FullName, "resultado.wim"), "");
        var ex = await Assert.ThrowsAsync<IOException>(() => StudioSession.FinishAttemptAsync(root.FullName,
            null, () => deleted = true, _ => { }, result));
        Assert.Contains(result.Path, ex.Message);
        Assert.DoesNotContain("SHA-256", ex.Message);
        Assert.False(deleted);
        Assert.True(Path.Exists(path));
    }

    [Fact]
    public async Task CleanupFailureReportsThePublishedIsoWithoutRepeatingTheBuild()
    {
        var result = new Product(Path.Combine(root.FullName, "resultado.iso"), new string('A', 64));
        var policy = new AutomaticRecovery { Enabled = true };
        var locked = new UnauthorizedAccessException("Pasta em uso");
        int builds = 0;
        var ex = await Assert.ThrowsAsync<IOException>(() => policy.ImageAsync(ImageOperation.Build, async () =>
        {
            builds++;
            File.WriteAllText(result.Path, "mídia publicada");
            await StudioSession.FinishAttemptAsync(root.FullName, null, () => throw locked, _ => { }, result);
            return result;
        }, () => false, _ => throw new InvalidOperationException(), default));
        Assert.Equal(1, builds);
        Assert.Same(locked, ex.InnerException);
        Assert.Contains(result.Path, ex.Message);
        Assert.Contains(result.Hash, ex.Message);
        Assert.Equal("mídia publicada", File.ReadAllText(result.Path));
    }

    [Fact]
    public async Task UnconfirmedProcessesStillQuarantineTheSessionAndSuppressUnsafeCleanup()
    {
        var error = new ProcessCleanupException("Encerramento incerto", new IOException());
        var gate = new OperationGate();
        bool deleted = false;
        await StudioSession.FinishAttemptAsync(root.FullName, error, () => deleted = true, _ => { });
        Assert.False(deleted);
        var failure = await Assert.ThrowsAsync<IOException>(() => gate.RunAsync(() =>
            StudioSession.FinishAttemptAsync(root.FullName, null, () => throw error, _ => { }, new("arquivo.iso", "")), default));
        Assert.Same(error, failure.InnerException);
        await Assert.ThrowsAsync<IOException>(() => gate.RunAsync(() => Task.CompletedTask, default));
        await gate.CloseAsync(safe => { Assert.False(safe); return Task.CompletedTask; });
    }
}
