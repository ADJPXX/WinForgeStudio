namespace WinForge.Core;

/// <summary>Avisa sobre o silêncio do DISM sem acrescentar texto aos fluxos do processo.</summary>
internal sealed class MountProgress : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    private readonly object sync = new();
    private readonly string stage;
    private readonly Action<string, string, double?> report;
    private readonly TimeProvider clock;
    private readonly long started;
    private readonly ITimer timer;
    private readonly CancellationToken token;
    private readonly CancellationTokenRegistration cancellation;
    private long lastMessage;
    private double? lastPercent;
    private bool disposed;

    internal MountProgress(string stage, Action<string, string, double?> report, CancellationToken ct, TimeProvider clock)
    {
        this.stage = stage;
        this.report = report;
        this.clock = clock;
        token = ct;
        started = lastMessage = clock.GetTimestamp();
        timer = clock.CreateTimer(Tick, null, Interval, TimeSpan.FromSeconds(1));
        cancellation = ct.Register(Stop);
    }

    internal void Output(string line, double? percent)
    {
        // stdout, stderr e o aviso podem chegar de threads diferentes. Preserve a ordem
        // para que o aviso nunca substitua uma porcentagem mais recente por uma antiga.
        lock (sync)
        {
            lastMessage = clock.GetTimestamp();
            if (percent.HasValue) lastPercent = percent;
            report(stage, line, percent);
        }
    }

    private void Tick(object? state)
    {
        lock (sync)
        {
            if (disposed || token.IsCancellationRequested) return;
            long now = clock.GetTimestamp();
            if (clock.GetElapsedTime(lastMessage, now) < Interval) return;
            lastMessage = now;
            long seconds = (long)clock.GetElapsedTime(started, now).TotalSeconds;
            report(stage, $"Aguardando o DISM • {seconds} s nesta etapa. O DISM ainda não enviou outra atualização.", lastPercent);
        }
    }

    private void Stop()
    {
        // Um callback já enfileirado pode chegar depois do descarte do timer.
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
        }
        timer.Dispose();
    }

    public void Dispose()
    {
        cancellation.Dispose();
        Stop();
    }
}
