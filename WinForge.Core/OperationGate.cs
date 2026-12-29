namespace WinForge.Core;

/// <summary>Rejeita operações sobrepostas. O fechamento é único e espera a operação em curso.</summary>
internal sealed class OperationGate
{
    private readonly SemaphoreSlim semaphore = new(1, 1);
    private readonly object sync = new();
    private Task? closing;
    private bool quarantined;

    internal Task RunAsync(Func<Task> work, CancellationToken token) =>
        RunAsync(async () => { await work().ConfigureAwait(false); return true; }, token);

    private void Enter()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closing != null, this);
            if (quarantined)
                throw new IOException("Não foi possível confirmar a saída de um processo. Feche e reabra o WinForge para recuperar a sessão.");
            if (!semaphore.Wait(0))
                throw new InvalidOperationException("Outra operação de imagem está em andamento.");
        }
    }

    internal T Run<T>(Func<T> work)
    {
        Enter();
        try { return work(); }
        finally { lock (sync) semaphore.Release(); }
    }

    internal async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Enter();
        try { return await work().ConfigureAwait(false); }
        catch (Exception error) when (Failure.HasUnconfirmedProcess(error))
        {
            lock (sync) quarantined = true;
            throw;
        }
        finally { lock (sync) semaphore.Release(); }
    }

    internal Task CloseAsync(Func<bool, Task> cleanup)
    {
        lock (sync) return closing ??= Task.Run(async () =>
        {
            await semaphore.WaitAsync().ConfigureAwait(false);
            try { await cleanup(!quarantined).ConfigureAwait(false); }
            finally { lock (sync) semaphore.Dispose(); }
        });
    }
}

