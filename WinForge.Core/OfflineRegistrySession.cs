using System.Text;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

/// <summary>Possui uma única hive temporária. O único arquivo mantido aberto é o marcador
/// exclusivo na pasta do trabalho, fora da montagem. O chamador mantém a reserva do trabalho.</summary>
internal sealed class OfflineRegistrySession : IAsyncDisposable, IDisposable
{
    private const int Attempts = 6;
    private static readonly object finalizerGate = new();
    private static Task finalizers = Task.CompletedTask;
    private readonly object gate = new();
    private readonly IHiveAccess access;
    private readonly IProgress<MediaProgress> progress;
    private readonly string token;
    private readonly Hive kind;
    private readonly FileStream marker;
    private int controlSet;
    private Task? closing;

    private OfflineRegistrySession(IHiveAccess access, IProgress<MediaProgress> progress, string token,
        Hive kind, FileStream marker)
    {
        this.access = access;
        this.progress = progress;
        this.token = token;
        this.kind = kind;
        this.marker = marker;
    }

    internal static async Task<OfflineRegistrySession> OpenAsync(string mount, Hive kind, IHiveAccess access,
        IProgress<MediaProgress> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        mount = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mount));
        var workspace = Path.GetDirectoryName(mount) ?? throw new InvalidDataException("Montagem sem pasta de trabalho.");
        WimMountManager.ValidateMount(workspace, mount);
        await RecoverAsync(workspace, access, progress).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var file = OfflineRegistry.VerifiedPath(mount, OfflineRegistry.HiveFile(kind));
        if (!File.Exists(file)) throw new FileNotFoundException("Hive offline ausente.", file);

        var token = Guid.NewGuid().ToString("N");
        if (access.IsLoaded(token)) throw new IOException("O identificador da hive já está em uso.");
        var path = Path.Combine(workspace, $".hive-{token}.lock");
        // Publicar o marcador inteiro antes de iniciar reg.exe. Uma interrupção durante
        // a escrita só deixa um arquivo temporário que nunca autorizou uma carga.
        var temp = path + ".tmp";
        using (var staging = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                   4096, FileOptions.WriteThrough))
        {
            staging.Write(Encoding.ASCII.GetBytes(kind.ToString()));
            staging.Flush(flushToDisk: true);
        }
        await Failure.RetrySharingAsync(() => File.Move(temp, path, overwrite: false)).ConfigureAwait(false);
        var marker = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var session = new OfflineRegistrySession(access, progress, token, kind, marker);
        try
        {
            ct.ThrowIfCancellationRequested();
            await access.ExecuteAsync(OfflineRegistry.LoadArgs(token, file), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!access.IsLoaded(token)) throw new IOException($"Não foi possível confirmar a carga de {kind}.");
            if (kind == Hive.System) session.controlSet = access.ReadControlSet(token);
            return session;
        }
        catch (Exception error)
        {
            // Uma interrupção de reg load pode ocorrer depois de o kernel efetivar a carga.
            await session.ClosePreservingAsync(error).ConfigureAwait(false);
            throw;
        }
    }

    internal void Write(Edit edit)
    {
        string key = edit.Key;
        try
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(closing != null, this);
                if (kind != edit.Hive) throw new InvalidOperationException("O ajuste pertence a outra hive.");
                key = OfflineRegistry.ResolveKey(edit, controlSet);
                access.Write(token, key, edit);
            }
        }
        catch (Exception ex)
        {
            Report($@"Falha no ajuste {kind}\{key} • {edit.Name}. {ex.Message}");
            throw;
        }
        Report($@"{kind}\{key} • {edit.Name} = {edit.Value}");
    }

    private void Report(string message)
    {
        try { progress.Report(new("Registro offline", message)); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    // Ponte apenas para consumidores IDisposable. CloseOnce cria uma única tarefa no pool,
    // inclusive se DisposeAsync ganhou a corrida. Nenhum trecho da descarga volta ao
    // SynchronizationContext do chamador. No fluxo da aplicação, preferir await DisposeAsync().
    public void Dispose() => CloseOnce().GetAwaiter().GetResult();
    public ValueTask DisposeAsync() => new(CloseOnce());

    internal async Task ClosePreservingAsync(Exception? failure)
    {
        try
        {
            await CloseOnce(failure != null && Failure.HasUnconfirmedProcess(failure)).ConfigureAwait(false);
        }
        catch (Exception cleanup) when (failure != null)
        {
            throw new AggregateException($"Falha ao aplicar e ao liberar {kind}.", failure, cleanup);
        }
    }

    private Task CloseOnce(bool preserve = false)
    {
        lock (gate)
        {
            // A rota síncrona também não depende do Dispatcher do WPF.
            return closing ??= Task.Run(async () =>
            {
                string path = marker.Name;
                try
                {
                    if (preserve)
                    {
                        Report($"Encerramento de reg.exe não confirmado. Marcador preservado em {path}.");
                        return;
                    }
                    if (access.IsLoaded(token)) await UnloadAsync().ConfigureAwait(false);
                }
                finally { marker.Dispose(); }
                await Failure.RetrySharingAsync(() => File.Delete(path)).ConfigureAwait(false);
            });
        }
    }

    internal static Task ReleaseHandlesAsync()
    {
        // WaitAsync limita a espera do chamador, mas não interrompe a thread que
        // aguarda os finalizadores. Reutilize-a enquanto estiver bloqueada.
        lock (finalizerGate)
        {
            if (finalizers.IsCompleted)
            {
                finalizers = Task.Run(static () =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                });
            }
            return finalizers.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private async Task UnloadAsync()
    {
        // Todas as chaves locais já saíram de seus blocos using. Um finalizador alheio
        // pode bloquear indefinidamente, por isso a espera não impede a tentativa de descarga.
        try { await access.ReleaseHandlesAsync().ConfigureAwait(false); }
        catch (TimeoutException) { Report("Tempo esgotado ao aguardar finalizadores. Prosseguindo com reg unload."); }

        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            Exception? error = null;
            try
            {
                await access.ExecuteAsync(OfflineRegistry.UnloadArgs(token), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (!Failure.HasUnconfirmedProcess(ex)) { error = ex; }

            // Verifica inclusive em caso de erro do processo, sem reabrir a hive.
            if (!access.IsLoaded(token)) return;
            string reason = error?.Message ?? "O Windows ainda registra a hive.";
            if (attempt == Attempts)
            {
                string message = $"Não foi possível descarregar {kind} após {attempt} tentativas. {reason} " +
                                 $"Marcador preservado em {marker.Name}.";
                Report(message);
                throw new IOException(message, error);
            }
            int delay = Math.Min(250 << (attempt - 1), 2000);
            Report($"Falha ao liberar {kind} ({attempt}/{Attempts}). {reason} Nova tentativa em {delay} ms.");
            await access.DelayAsync(delay).ConfigureAwait(false);
        }
    }

    internal static async Task RecoverAsync(string workspace, IHiveAccess access, IProgress<MediaProgress> progress)
    {
        workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        if (!Guid.TryParseExact(Path.GetFileName(workspace), "N", out _))
            throw new InvalidDataException("Identificador de trabalho inválido.");
        // A reserva do trabalho é mantida pelo chamador. O arquivo pode estar sob FileShare.None.
        for (DirectoryInfo? folder = new(workspace); folder != null; folder = folder.Parent)
            OfflineRegistry.RejectLink(folder.FullName);
        string job = Path.Combine(workspace, ".winforge");
        OfflineRegistry.RejectLink(job);
        if (!File.Exists(job)) throw new InvalidDataException("O marcador de trabalho está ausente.");

        List<Exception> failures = [];
        foreach (string path in Directory.GetFiles(workspace, ".hive-*.lock"))
        {
            try
            {
                var stale = OpenMarker(path, access, progress);
                await stale.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failures.Add(ex);
                if (Failure.HasUnconfirmedProcess(ex)) break;
            }
        }
        if (failures.Count != 0)
            throw new AggregateException("Há hives pendentes. O trabalho foi preservado para recuperação.", failures);
    }

    private static OfflineRegistrySession OpenMarker(string path, IHiveAccess access, IProgress<MediaProgress> progress)
    {
        OfflineRegistry.RejectLink(path);
        var token = Path.GetFileNameWithoutExtension(path)[6..];
        _ = OfflineRegistry.Root(token);
        var marker = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            if (marker.Length is < 1 or > 16) throw new InvalidDataException($"Marcador de hive inválido. {path}");
            Span<byte> bytes = stackalloc byte[(int)marker.Length];
            marker.ReadExactly(bytes);
            string name = Encoding.ASCII.GetString(bytes);
            if (!Enum.TryParse<Hive>(name, out var kind) || !Enum.IsDefined(kind) || kind.ToString() != name)
                throw new InvalidDataException($"Hive desconhecida no marcador {path}.");
            return new OfflineRegistrySession(access, progress, token, kind, marker);
        }
        catch
        {
            marker.Dispose();
            throw;
        }
    }
}
