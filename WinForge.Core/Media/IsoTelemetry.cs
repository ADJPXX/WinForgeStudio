namespace WinForge.Core;

/// <summary>Dados de uma única geração. O relatório só publica campos técnicos, sem texto do COM.</summary>
internal sealed class IsoTelemetry
{
    private readonly Dictionary<string, double> phases = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, double> PhasesMs => phases;
    public IsoWriter? Writer { get; internal set; }
    public bool StashRetry { get; private set; }
    public long WrittenBytes { get; private set; }
    public long ExpectedBytes { get; private set; }
    internal Action<string>? Notify { get; set; }

    internal void Record(string name, TimeSpan elapsed)
    {
        phases[name] = phases.GetValueOrDefault(name) + elapsed.TotalMilliseconds;
        Notify?.Invoke($"{name} • {elapsed.TotalMilliseconds:N2} ms");
    }

    internal void StartCom(string name) =>
        Notify?.Invoke($"IMAPI2 • {name} • O cancelamento aguarda o retorno desta chamada do Windows. Pode levar vários minutos.");

    internal void RetryStash()
    {
        StashRetry = true;
        Notify?.Invoke("IMAPI2 • iniciando a segunda tentativa após 0xC0AAB138.");
    }

    internal void Bytes(long position, long length)
    {
        WrittenBytes = position;
        ExpectedBytes = length;
    }
}
