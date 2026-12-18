namespace WinForge.Core;

/// <summary>
/// O WimServ pode permanecer no job de quem executou /Mount-Image ou /Remount-Image.
/// O processo raiz termina, mas a montagem ainda depende do servidor. Um escopo por
/// operação mantém o job protegido por KILL_ON_JOB_CLOSE até o fim da recuperação.
/// </summary>
internal sealed class MountProcessLifetime : IAsyncDisposable
{
    private readonly List<Win32JobObject> jobs = [];
    private Task? draining;

    internal int Count { get { lock (jobs) return jobs.Count; } }

    internal void Retain(Win32JobObject job)
    {
        lock (jobs)
        {
            ObjectDisposedException.ThrowIf(draining != null, this);
            jobs.Add(job);
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (jobs)
        {
            if (draining == null)
            {
                var owned = jobs.ToArray();
                jobs.Clear();
                draining = Task.WhenAll(owned.Select(ReleaseAsync));
            }
            return new ValueTask(draining);
        }
    }

    private static async Task ReleaseAsync(Win32JobObject job)
    {
        using (job) await job.FinishAsync().ConfigureAwait(false);
    }
}
