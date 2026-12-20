using System.ComponentModel;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class AutomaticRecoveryTests
{
    private sealed class ProgressLog(Action? onReport = null) : IProgress<MediaProgress>
    {
        public List<MediaProgress> Entries { get; } = [];
        public void Report(MediaProgress value)
        {
            Entries.Add(value);
            onReport?.Invoke();
        }
    }

    private static IOException Locked() => new("Arquivo em uso", unchecked((int)0x80070020));

    [Fact]
    public async Task DisabledByDefaultPreservesBothOriginalFailuresWithoutProbingForWork()
    {
        var log = new ProgressLog();
        var policy = new AutomaticRecovery(log);
        var error = Locked();
        int attempts = 0;
        Task<int> Fail()
        {
            attempts++;
            throw error;
        }

        Assert.False(policy.Enabled);
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => policy.ImageAsync(ImageOperation.Inspect, Fail,
            () => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), default)));
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => policy.FileAsync(Fail, default)));
        Assert.Equal(2, attempts);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task PendingWorkIsReleasedBeforeBuildingAndTheGateStaysExclusive()
    {
        var policy = new AutomaticRecovery { Enabled = true };
        var gate = new OperationGate();
        var cleaning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int builds = 0;
        var operation = gate.RunAsync(() => policy.ImageAsync(ImageOperation.Build,
            () => Task.FromResult(++builds), () => true, async ct =>
            {
                cleaning.SetResult();
                await released.Task.WaitAsync(ct);
            }, default), default);
        try
        {
            await cleaning.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, builds);
            await Assert.ThrowsAsync<InvalidOperationException>(() => gate.RunAsync(() => Task.CompletedTask, default));
        }
        finally { released.TrySetResult(); }
        Assert.Equal(1, await operation);
        Assert.Equal(1, builds);
        await gate.CloseAsync(_ => Task.CompletedTask);
    }

    [Fact]
    public async Task FailedPreflightPreventsBuildAndDoesNotReenterCleanup()
    {
        var policy = new AutomaticRecovery { Enabled = true };
        var blocked = Locked();
        int cleanups = 0, builds = 0;
        var thrown = await Assert.ThrowsAsync<IOException>(() => policy.ImageAsync(ImageOperation.Build,
            () => Task.FromResult(++builds), () => true, _ =>
            {
                cleanups++;
                throw blocked;
            }, default));
        Assert.Same(blocked, thrown);
        Assert.Equal(1, cleanups);
        Assert.Equal(0, builds);
    }

    [Fact]
    public async Task FailedCommitNeverRunsAgainEvenAfterSuccessfulCleanup()
    {
        var log = new ProgressLog();
        var policy = new AutomaticRecovery(log) { Enabled = true };
        var failure = new DismFailure("Falha no commit", unchecked((int)0xC1420117));
        int builds = 0, cleanups = 0;
        var thrown = await Assert.ThrowsAsync<AggregateException>(() => policy.ImageAsync<int>(ImageOperation.Build,
            () => { builds++; throw failure; }, () => builds > 0, _ =>
            {
                cleanups++;
                return Task.CompletedTask;
            }, default));
        Assert.Same(failure, Assert.Single(thrown.Flatten().InnerExceptions));
        Assert.Equal(1, builds);
        Assert.Equal(1, cleanups);
        Assert.Contains(log.Entries, e => e.Message.Contains("Recuperação concluída"));
    }

    [Fact]
    public async Task CleanupFailureRetainsThePrimaryErrorAndStopsTheInspection()
    {
        var policy = new AutomaticRecovery { Enabled = true };
        var first = new PendingRemountException("Needs Remount");
        var cleanup = new IOException("Hive ainda carregada");
        int scans = 0, cleanups = 0;
        var thrown = await Assert.ThrowsAsync<AggregateException>(() => policy.ImageAsync<int>(ImageOperation.Inspect,
            () => { scans++; throw first; }, () => scans > 0,
            _ => { cleanups++; throw cleanup; }, default));
        Assert.Equal(1, scans);
        Assert.Equal(1, cleanups);
        Assert.Collection(thrown.Flatten().InnerExceptions,
            cause => Assert.Same(first, cause), cause => Assert.Same(cleanup, cause));
    }

    [Fact]
    public async Task StartupVerifiesTheSessionAfterReleasingInterruptedWork()
    {
        var policy = new AutomaticRecovery { Enabled = true };
        bool pending = true;
        int starts = 0, cleanups = 0;
        var result = await policy.ImageAsync(ImageOperation.Startup, () =>
        {
            starts++;
            if (pending) throw new AggregateException("Sessão pendente", new IOException("Montagem em uso"));
            return Task.FromResult("Pronto");
        }, () => pending, _ =>
        {
            cleanups++;
            pending = false;
            return Task.CompletedTask;
        }, default);
        Assert.Equal("Pronto", result);
        Assert.Equal(2, starts);
        Assert.Equal(1, cleanups);
    }

    [Fact]
    public async Task InspectionRetriesExactlyOnceForATransientRead()
    {
        var log = new ProgressLog();
        var policy = new AutomaticRecovery(log) { Enabled = true };
        int reads = 0;
        int result = await policy.ImageAsync(ImageOperation.Inspect,
            () => ++reads == 1 ? throw new DismFailure("Ocupado", 170) : Task.FromResult(42),
            () => false, _ => throw new InvalidOperationException(), default);
        Assert.Equal(42, result);
        Assert.Equal(2, reads);
        Assert.Contains(log.Entries, e => e.Stage == "Recuperação automática" && e.Message.Contains("inspeção"));
    }

    [Fact]
    public async Task PersistentReadLockDoesNotLoopAndNeverReopensTheSource()
    {
        var policy = new AutomaticRecovery { Enabled = true };
        int attempts = 0;
        Task<int> Read()
        {
            attempts++;
            throw Locked();
        }

        await Assert.ThrowsAsync<IOException>(() => policy.ImageAsync(ImageOperation.Inspect, Read,
            () => false, _ => throw new InvalidOperationException(), default));
        Assert.Equal(2, attempts);
        await Assert.ThrowsAsync<IOException>(() => policy.ImageAsync(ImageOperation.Open, Read,
            () => false, _ => throw new InvalidOperationException(), default));
        Assert.Equal(3, attempts);
    }

    [Theory]
    [InlineData(32, true)]
    [InlineData(33, true)]
    [InlineData(170, true)]
    [InlineData(unchecked((int)0x80070020), true)]
    [InlineData(unchecked((int)0x80070021), true)]
    [InlineData(unchecked((int)0x800700AA), true)]
    [InlineData(unchecked((int)0xC1420117), true)]
    [InlineData(5, false)]
    [InlineData(87, false)]
    [InlineData(112, false)]
    public void DismClassifiesByExitCodeNotLocalizedText(int code, bool expected)
    {
        Assert.Equal(expected, AutomaticRecovery.TransientRead(new DismFailure("Mensagem genérica", code)));
    }

    [Fact]
    public async Task ValidationPermissionAndCancellationNeverAuthorizeRecovery()
    {
        var policy = new AutomaticRecovery { Enabled = true };
        Exception[] errors = [
            new InvalidDataException("Diário inválido"), new UnauthorizedAccessException(),
            new FileNotFoundException(), new DirectoryNotFoundException(), new ArgumentException(),
            new OperationCanceledException(), new ObjectDisposedException("session"),
            new AggregateException(Locked(), new IOException("Área inválida", new InvalidDataException()))
        ];
        foreach (Exception error in errors)
        {
            int starts = 0;
            var thrown = await Record.ExceptionAsync(() => policy.ImageAsync<int>(ImageOperation.Open,
                () => { starts++; throw error; }, () => throw new InvalidOperationException(),
                _ => throw new InvalidOperationException(), default));
            Assert.Same(error, thrown);
            Assert.Equal(1, starts);
        }
    }

    [Fact]
    public async Task QuarantineSurvivesNestedUnconfirmedProcessAndPreventsAnyCleanup()
    {
        var policy = new AutomaticRecovery { Enabled = true };
        var gate = new OperationGate();
        var failure = new AggregateException(Locked(), new IOException("Falha ao liberar",
            new ProcessCleanupException("Saída não confirmada", new Win32Exception(32))));
        int probes = 0;
        var thrown = await Assert.ThrowsAsync<AggregateException>(() => gate.RunAsync(() =>
            policy.ImageAsync<int>(ImageOperation.Open, () => throw failure,
                () => ++probes > 0, _ => throw new InvalidOperationException(), default), default));
        Assert.Same(failure, thrown);
        Assert.Equal(0, probes);
        await Assert.ThrowsAsync<IOException>(() => gate.RunAsync(() => Task.CompletedTask, default));
        await gate.CloseAsync(safe => { Assert.False(safe); return Task.CompletedTask; });
    }

    [Fact]
    public async Task UserCancellationDuringPreflightDoesNotStartTheBuild()
    {
        var policy = new AutomaticRecovery { Enabled = true };
        using var stop = new CancellationTokenSource();
        int attempts = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => policy.ImageAsync(ImageOperation.Build,
            () => Task.FromResult(++attempts), () => true, ct =>
            {
                Assert.Equal(stop.Token, ct);
                stop.Cancel();
                return Task.CompletedTask;
            }, stop.Token));
        Assert.Equal(0, attempts);
    }

    [Fact]
    public async Task NativeSharingAndLockViolationsRetryFileWorkAndPreserveItsResult()
    {
        var log = new ProgressLog();
        var policy = new AutomaticRecovery(log) { Enabled = true };
        int attempts = 0;
        int value = await policy.FileAsync(() => (++attempts) switch
        {
            1 => throw new Win32Exception(32),
            2 => throw new Win32Exception(33),
            _ => Task.FromResult(99)
        }, default);
        Assert.Equal(99, value);
        Assert.Equal(3, attempts);
        Assert.Collection(log.Entries,
            first => Assert.Contains("250 ms", first.Message),
            second => Assert.Contains("500 ms", second.Message));
    }

    [Fact]
    public async Task FileWriteStopsAfterTwoRetriesAndDoesNotRetryDiskFull()
    {
        var policy = new AutomaticRecovery { Enabled = true };
        int attempts = 0;
        var blocked = Locked();
        var thrown = await Assert.ThrowsAsync<IOException>(() => policy.FileAsync(() =>
        {
            attempts++;
            return Task.FromException(blocked);
        }, default));
        Assert.Same(blocked, thrown);
        Assert.Equal(3, attempts);
        var full = new IOException("Espaço insuficiente", unchecked((int)0x80070070));
        Assert.Same(full, await Assert.ThrowsAsync<IOException>(() => policy.FileAsync(() =>
        {
            attempts++;
            return Task.FromException(full);
        }, default)));
        Assert.Equal(4, attempts);
    }

    [Fact]
    public async Task CancellationAfterFailureReportsPendingWorkAndStopsBeforeCleanup()
    {
        using var stop = new CancellationTokenSource();
        var log = new ProgressLog(stop.Cancel);
        var policy = new AutomaticRecovery(log) { Enabled = true };
        int attempts = 0, cleanups = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => policy.ImageAsync<int>(ImageOperation.Inspect,
            () => { attempts++; throw Locked(); }, () => attempts > 0, _ =>
            {
                cleanups++;
                return Task.CompletedTask;
            }, stop.Token));
        Assert.Equal(1, attempts);
        Assert.Equal(0, cleanups);
        Assert.Contains("Recuperar montagens", log.Entries.Last().Message);
    }

    [Fact]
    public async Task CancellationDuringBackoffStopsRetrying()
    {
        using var stop = new CancellationTokenSource();
        var policy = new AutomaticRecovery(new ProgressLog(stop.Cancel)) { Enabled = true };
        int attempts = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => policy.FileAsync<int>(() =>
        {
            attempts++;
            throw Locked();
        }, stop.Token));
        Assert.Equal(1, attempts);
    }
}
