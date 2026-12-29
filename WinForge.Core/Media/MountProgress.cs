using System.Text.RegularExpressions;

namespace WinForge.Core;

/// <summary>Monitora a espera por uma mudança real no percentual de cada comando DISM.</summary>
internal sealed class MountProgress : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    private static readonly Regex ProgressBar = new(
        @"\A(?:\[[= ]*)?[0-9]{1,3}(?:[.,][0-9]+)? *%(?:[= ]*\])?\z", RegexOptions.CultureInvariant);
    private readonly object sync = new();
    private readonly string stage;
    private readonly Action<string, string, double?> report;
    private readonly TimeProvider clock;
    private readonly long started;
    private readonly ITimer timer;
    private readonly CancellationToken token;
    private readonly CancellationTokenRegistration cancellation;
    private readonly bool listing;
    private long lastChange;
    private long lastNotice;
    private double? lastPercent;
    private string? lastLine;
    private bool disposed;

    internal MountProgress(string stage, Action<string, string, double?> report, CancellationToken ct,
        TimeProvider clock, bool listing)
    {
        this.stage = stage;
        this.report = report;
        this.clock = clock;
        this.listing = listing;
        token = ct;
        started = lastNotice = clock.GetTimestamp();
        timer = clock.CreateTimer(Tick, null, Interval, TimeSpan.FromSeconds(1));
        cancellation = ct.Register(Stop);
    }

    internal void Output(string line)
    {
        // Em /Get-* só aceitar uma barra isolada. Um nome de pacote ou caminho também pode conter "94%".
        if (listing && !line.Contains('%')) return;
        line = line.Trim();
        if (line.Length == 0) return;
        bool bar = line.Length <= 256 && line.Contains('%') && ProgressBar.IsMatch(line);
        if (listing && !bar) return;
        double? percent = MediaEngine.ReadPercentage(line);

        // Serializar stdout, stderr e timer. Texto e barras repetidas não reiniciam a espera.
        lock (sync)
        {
            if (disposed || token.IsCancellationRequested) return;
            if (percent.HasValue && percent != lastPercent)
            {
                lastPercent = percent;
                lastChange = lastNotice = clock.GetTimestamp();
            }
            else if (bar || line == lastLine) return;
            if (!bar)
            {
                const int limit = 240;
                lastLine = line.Length <= limit ? line :
                    line[..(char.IsHighSurrogate(line[limit - 1]) ? limit - 1 : limit)] + "…";
            }
            report(stage, line, percent);
        }
    }

    private void Tick(object? state)
    {
        lock (sync)
        {
            if (disposed || token.IsCancellationRequested) return;
            long now = clock.GetTimestamp();
            if (clock.GetElapsedTime(lastNotice, now) < Interval) return;
            lastNotice = now;
            long seconds = (long)clock.GetElapsedTime(started, now).TotalSeconds;
            string status = lastPercent is double percent
                ? $"{percent:0.##}% sem alteração há {(long)clock.GetElapsedTime(lastChange, now).TotalSeconds} s"
                : "sem percentual informado";
            string detail = lastLine == null ? "" : $" • Última linha — {lastLine}";
            report(stage, $"Aguardando o DISM • {seconds} s nesta etapa • {status}{detail}", lastPercent);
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
