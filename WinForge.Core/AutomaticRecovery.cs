using System.ComponentModel;

namespace WinForge.Core;

internal enum ImageOperation { Startup, Open, Inspect, Build }
public enum MountCheck { NotRun, Pending, Clear, Recovered, Isolated }

internal sealed class PendingRemountException(string message) : IOException(message);
internal class DismFailure(string message, int exitCode) : InvalidOperationException(message)
{
    internal int ExitCode { get; } = exitCode;
}

/// <summary>Uma política por sessão. Nunca reexecuta a geração ou o commit de uma imagem.</summary>
public sealed class AutomaticRecovery(IProgress<MediaProgress>? progress = null)
{
    public bool Enabled { get; set; }
    public MountCheck LastCheck { get; internal set; }

    private void Log(string message)
    {
        try { progress?.Report(new("Recuperação automática", message)); }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
    }

    private static bool SharingViolation(Exception error) => error switch
    {
        IOException => error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021),
        Win32Exception native => native.NativeErrorCode is 32 or 33,
        _ => false
    };

    internal static bool TransientRead(Exception error) => error switch
    {
        DismFailure dism => dism.ExitCode is 32 or 33 or 170 or unchecked((int)0x80070020) or
            unchecked((int)0x80070021) or unchecked((int)0x800700AA) or unchecked((int)0xC1420117),
        PendingRemountException => true,
        _ => SharingViolation(error)
    };

    private static string Diagnostic(Exception error)
    {
        int code = error switch
        {
            DismFailure dism => dism.ExitCode,
            Win32Exception native => native.NativeErrorCode,
            _ => error.HResult
        };
        return $"{error.GetType().Name} • 0x{code:X8}";
    }

    // A inspeção pode aproveitar os manifestos mesmo quando o DISM não responde.
    // Tentar a consulta antes desse fallback evita remontar uma imagem inteira.
    internal async Task<string> AppxQueryAsync(Func<CancellationToken, Task<string>> query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { return await query(ct).ConfigureAwait(false); }
        catch (AppxQueryException ex) when (Enabled && TransientRead(ex) && !ct.IsCancellationRequested)
        {
            Log($"Consulta Appx temporariamente indisponível • {Diagnostic(ex)}. Repetindo uma vez.");
            await Task.Delay(500, ct).ConfigureAwait(false);
            return await query(ct).ConfigureAwait(false);
        }
    }

    // Não tentar "consertar" caminhos, permissões, comandos ou metadados inválidos.
    private static bool CanRecover(Exception error) => error switch
    {
        AggregateException group => group.InnerExceptions.Count > 0 && group.InnerExceptions.All(CanRecover),
        ProcessCleanupException or OperationCanceledException or InvalidDataException or UnauthorizedAccessException
            or FileNotFoundException or DirectoryNotFoundException or ArgumentException or ObjectDisposedException => false,
        _ => error.InnerException == null || CanRecover(error.InnerException)
    };

    // Só para leitura de perfis e gravações atômicas que ainda não publicaram o destino.
    public async Task<T> FileAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { return await work().ConfigureAwait(false); }
            catch (Exception ex) when (Enabled && attempt < 2 && SharingViolation(ex) && CanRecover(ex) && !ct.IsCancellationRequested)
            {
                int delay = 250 << attempt;
                Log($"Arquivo em uso • {Diagnostic(ex)}. Nova tentativa {attempt + 1}/2 em {delay} ms.");
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    public Task FileAsync(Func<Task> work, CancellationToken ct) =>
        FileAsync(async () => { await work().ConfigureAwait(false); return true; }, ct);

    // Executado dentro do bloqueio exclusivo do projeto. Os finally dos processos, hives e
    // montagens já terminaram quando consultamos os marcadores de uma tentativa malsucedida.
    internal async Task<T> ImageAsync<T>(ImageOperation operation, Func<Task<T>> work,
        Func<bool> pending, Func<CancellationToken, Task> recover, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Enabled) return await work().ConfigureAwait(false);

        if ((operation is ImageOperation.Inspect or ImageOperation.Build) && pending())
        {
            Log("Pendência anterior identificada. Verificando hives, montagens e cópias temporárias antes de continuar.");
            await recover(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Log("Área de trabalho liberada. Iniciando a operação solicitada.");
        }

        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { return await work().ConfigureAwait(false); }
            catch (Exception primary) when (!ct.IsCancellationRequested && CanRecover(primary))
            {
                bool retry = attempt == 0 && (operation is ImageOperation.Inspect or ImageOperation.Startup) &&
                    TransientRead(primary);
                bool restored = false;
                try
                {
                    if (pending())
                    {
                        Log($"Pendência após {Diagnostic(primary)}. Tentando liberar a sessão uma vez.");
                        await Task.Delay(500, ct).ConfigureAwait(false);
                        await recover(ct).ConfigureAwait(false);
                        restored = true;
                        Log("Recuperação concluída. A mídia de origem e as seleções foram preservadas.");
                        // A própria recuperação concluiu a inicialização. O segundo acesso apenas
                        // confirma o estado da sessão. Inspeções só se repetem por causa transitória.
                        if (operation == ImageOperation.Startup && attempt == 0) retry = true;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    Log("Recuperação interrompida. Use Limpar agora para conferir as pendências.");
                    throw;
                }
                catch (Exception cleanup)
                {
                    throw new AggregateException("A operação e a recuperação automática falharam. " +
                        "Confira o log antes de usar Limpar agora.", primary, cleanup);
                }
                if (!retry)
                {
                    if (restored)
                        throw new AggregateException("Os temporários foram liberados, mas a operação original falhou e não foi repetida.", primary);
                    throw;
                }
                if (operation == ImageOperation.Inspect)
                    Log($"Falha temporária na leitura • {Diagnostic(primary)}. Repetindo a inspeção uma única vez.");
                else if (!restored)
                    Log($"Falha temporária na inicialização • {Diagnostic(primary)}. Repetindo uma única vez.");
                if (!restored) await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }
}
