using WinForge.Core;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class ResilienceTests
{
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ConcurrentOperationsAreRejectedAndShutdownDrainsExactlyOnce()
    {
        var gate = new OperationGate();
        var release = Signal();
        var running = gate.RunAsync(() => release.Task, default);
        int entered = 0;
        var competitors = Enumerable.Range(0, 32).Select(_ => Task.Run(async () =>
            await Assert.ThrowsAsync<InvalidOperationException>(() => gate.RunAsync(() =>
            {
                Interlocked.Increment(ref entered);
                return Task.CompletedTask;
            }, default))));
        await Task.WhenAll(competitors).WaitAsync(Limit);
        Assert.Equal(0, entered);
        int closes = 0;
        Task Close() => gate.CloseAsync(safe =>
        {
            Assert.True(safe);
            Assert.True(release.Task.IsCompletedSuccessfully);
            Interlocked.Increment(ref closes);
            return Task.CompletedTask;
        });
        var close = Close();
        Assert.False(close.IsCompleted);
        Assert.Same(close, Close());
        release.SetResult();
        await Task.WhenAll(running, close).WaitAsync(Limit);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => gate.RunAsync(() => Task.CompletedTask, default));
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task CancellationAndOrdinaryFailureReleaseTheSemaphore()
    {
        var gate = new OperationGate();
        using var cancel = new CancellationTokenSource();
        var started = Signal();
        var run = gate.RunAsync(async () =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, cancel.Token);
        }, cancel.Token);
        await started.Task.WaitAsync(Limit);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Limit));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.RunAsync(() => Task.CompletedTask, cancel.Token));
        await Assert.ThrowsAsync<IOException>(() => gate.RunAsync(() => throw new IOException(), default));
        Assert.Equal(123, await gate.RunAsync(() => Task.FromResult(123), default));
        await gate.CloseAsync(_ => Task.CompletedTask);
    }

    [Fact]
    public async Task UncertainProcessExitSuppressesFileRemovalAndQuarantinesTheSession()
    {
        var gate = new OperationGate();
        var error = new AggregateException(new IOException("operação"),
            new IOException("limpeza", new ProcessCleanupException("saída incerta", new TimeoutException())));
        bool removed = false;
        await Assert.ThrowsAsync<AggregateException>(() => gate.RunAsync(() => throw error, default));
        await Failure.CleanupAsync(error, () => { removed = true; return Task.CompletedTask; });
        await Assert.ThrowsAsync<IOException>(() => gate.RunAsync(() => Task.CompletedTask, default));
        await gate.CloseAsync(safe => { Assert.False(safe); return Task.CompletedTask; });
        Assert.False(removed);
    }

    [Fact]
    public async Task CleanupFailureDoesNotReplaceThePrimaryCause()
    {
        var primary = new InvalidDataException("ajuste");
        var secondary = new IOException("arquivo em uso");
        var error = await Assert.ThrowsAsync<AggregateException>(() =>
            Failure.CleanupAsync(primary, () => throw secondary));
        Assert.Equal(new Exception[] { primary, secondary }, error.InnerExceptions);
    }

    [Fact]
    public async Task CommitWaitsForAnUnawaitedReaderToDisposeItsFile()
    {
        var engine = new MediaEngine();
        var directory = Directory.CreateTempSubdirectory("WinForgeReader-");
        string file = Path.Combine(directory.FullName, "test.wim");
        var release = Signal();
        Task? work = null;
        try
        {
            var drain = engine.RunMountedWorkAsync(directory.FullName, (mount, ct) =>
            {
                work = engine.WithMountedImageAsync(mount, async () =>
                {
                    await using var held = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                    await release.Task.WaitAsync(Limit);
                }, ct);
                return Task.CompletedTask;
            }, default);
            Assert.False(drain.IsCompleted);
            Assert.Throws<IOException>(() => { using var _ = File.OpenRead(file); });
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.InventoryAsync(directory.FullName, default));
            release.SetResult();
            await drain.WaitAsync(Limit);
            await work!;
            using var exclusive = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.True(exclusive.CanWrite);
        }
        finally
        {
            release.TrySetResult();
            if (work != null) await work;
            File.Delete(file);
            directory.Delete();
        }
    }

    [Fact]
    public async Task ManualRecoveryOnlyRemovesRecognizedInterruptedCopies()
    {
        var parent = Directory.CreateTempSubdirectory("WinForgeCopies-");
        try
        {
            var id = Guid.NewGuid().ToString("N");
            var job = parent.CreateSubdirectory(id);
            var tag = Path.Combine(job.FullName, ".winforge");
            File.WriteAllText(tag, id);
            var original = job.CreateSubdirectory("Original");
            var keep = job.CreateSubdirectory("build-preservado");
            var attempt = job.CreateSubdirectory("build-bb00ee33");
            string image = Path.Combine(attempt.FullName, "edit.wim");
            string scan = Path.Combine(job.FullName, $"scan-{Guid.NewGuid():N}.wim");
            File.WriteAllText(image, "cópia");
            File.WriteAllText(scan, "inventário");
            var journal = Path.Combine(job.FullName, "active_mounts.json");
            File.WriteAllText(journal, "pendente");
            await Assert.ThrowsAsync<IOException>(() => StudioSession.ReleaseInterruptedCopiesAsync(job.FullName));
            Assert.True(File.Exists(image));
            File.Delete(journal);
            await StudioSession.ReleaseInterruptedCopiesAsync(job.FullName);
            Assert.True(Directory.Exists(original.FullName));
            Assert.True(Directory.Exists(keep.FullName));
            Assert.True(File.Exists(tag));
            Assert.False(Directory.Exists(attempt.FullName));
            Assert.False(File.Exists(scan));
        }
        finally { parent.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(@"C:\WinForge-Test")]
    [InlineData(@"C:\WinForge-Test\mount-1234abcd")]
    [InlineData(@"C:\WinForge-Test\mount-1234abcd\Drivers")]
    public async Task DriverDiscoveryRejectsOverlappingDirectoriesBeforeReadingFiles(string driverFolder)
    {
        var engine = new MediaEngine();
        var ex = await Assert.ThrowsAsync<IOException>(() =>
            engine.RunMountedWorkAsync(@"C:\WinForge-Test\mount-1234abcd",
                (mount, token) => engine.DriversAsync(mount, driverFolder, token), default));
        Assert.Contains("pasta de drivers", ex.Message);
    }

    [Fact]
    public async Task IgnoredServicingFailureStillAbortsCommit()
    {
        var engine = new MediaEngine();
        var simulated = new IOException("edição recusada");
        var failure = await Assert.ThrowsAsync<IOException>(() => engine.RunMountedWorkAsync(@"C:\WinForge-Test",
            async (mount, ct) =>
            {
                var child = engine.WithMountedImageAsync(mount, () => throw simulated, ct);
                await Assert.ThrowsAsync<IOException>(() => child);
            }, default));
        Assert.Same(simulated, failure);
    }

    [Fact]
    public async Task OverlappingWritesToOneMountCannotEnter()
    {
        var engine = new MediaEngine();
        var release = Signal();
        await engine.RunMountedWorkAsync(@"C:\WinForge-Test", async (mount, ct) =>
        {
            var first = engine.WithMountedImageAsync(mount, () => release.Task, ct);
            try
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    engine.WithMountedImageAsync(mount, () => Task.CompletedTask, ct));
            }
            finally { release.TrySetResult(); await first; }
        }, default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("The operation completed successfully.")]
    [InlineData("Mounted images:\nNo mounted images found.")]
    [InlineData("Mounted images:\nUnknown\nThe operation completed successfully.")]
    [InlineData("Mounted images:\nImage File : C:\\tmp.wim\nNo mounted images found.\nThe operation completed successfully.")]
    [InlineData("Mounted images:\nMount Dir : C:\\data\nImage File : C:\\tmp.wim\nImage Index : 1\nStatus : OK\nStatus : Invalid\nThe operation completed successfully.")]
    [InlineData("Mounted images:\nMount Dir : C:\\data\nImage File : C:\\tmp.wim\nImage Index : 1\nStatus : OK\nMount Dir : C:\\other\nThe operation completed successfully.")]
    public void AmbiguousDismInventoryCanNeverAuthorizeCleanup(string text) =>
        Assert.Throws<InvalidDataException>(() => DismFormat.Mounts(text));

    [Fact]
    public void EmptyDismInventoryRequiresAnExplicitCompleteAnswer() =>
        Assert.Empty(DismFormat.Mounts("Version: 10.0.26100.1\r\nMounted images:\r\nNo mounted images found.\r\nThe operation completed successfully.\r\n"));

    [Fact]
    public async Task RealSharingViolationLeavesMarkerAndCanBeRetriedAfterHandleCloses()
    {
        var parent = Directory.CreateTempSubdirectory("WinForgeShare-");
        string id = Guid.NewGuid().ToString("N");
        string job = parent.CreateSubdirectory(id).FullName;
        var marker = Path.Combine(job, ".winforge");
        string name = Path.Combine(job, "edit.wim");
        try
        {
            File.WriteAllText(marker, id);
            var file = File.Open(name, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            int attempts = 0;
            using (file)
            {
                await Failure.RetrySharingAsync(() =>
                {
                    if (++attempts == 2)
                    {
                        Assert.True(File.Exists(marker));
                        file.Dispose();
                    }
                    TemporaryTree.Delete(parent.FullName, job, workspace: true);
                });
            }
            Assert.Equal(2, attempts);
            Assert.False(Directory.Exists(job));
        }
        finally { parent.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("active_mounts.json")]
    [InlineData(".hive-6d552888af9640e7bf627eca64f71b90.lock")]
    [InlineData("mount-12345678")]
    public void PendingRecoveryCannotBeTraversedByRecursiveCleanup(string pending)
    {
        var parent = Directory.CreateTempSubdirectory("WinForgeGuard-");
        try
        {
            string id = Guid.NewGuid().ToString("N");
            string job = parent.CreateSubdirectory(id).FullName;
            File.WriteAllText(Path.Combine(job, ".winforge"), id);
            string path = Path.Combine(job, pending);
            if (pending.StartsWith("mount-")) Directory.CreateDirectory(path);
            else File.WriteAllText(path, "pendente");
            Assert.Throws<IOException>(() => TemporaryTree.Delete(parent.FullName, job, workspace: true));
            Assert.True(Path.Exists(path));
            Assert.True(StudioSession.OwnedWorkspace(job));
            Assert.Throws<IOException>(() => TemporaryTree.Delete(parent.FullName, parent.FullName));
        }
        finally { parent.Delete(recursive: true); }
    }
}

