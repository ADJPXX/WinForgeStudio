namespace WinForge.Core;

internal static class Failure
{
    public static bool HasUnconfirmedProcess(Exception error) => error switch
    {
        ProcessCleanupException => true,
        AggregateException group => group.InnerExceptions.Any(HasUnconfirmedProcess),
        _ => error.InnerException is { } cause && HasUnconfirmedProcess(cause)
    };

    // Não iniciar a exclusão se não foi possível comprovar que os processos saíram.
    // Se a operação E a limpeza falharem, manter os dois diagnósticos no log.
    public static async Task CleanupAsync(Exception? primary, Func<Task> cleanup)
    {
        if (primary != null && HasUnconfirmedProcess(primary)) return;
        try { await cleanup().ConfigureAwait(false); }
        catch (Exception secondary) when (primary != null)
        {
            throw new AggregateException("A operação falhou e a limpeza ficou pendente.", primary, secondary);
        }
    }

    // Um filtro de sistema de arquivos pode continuar segurando o arquivo por alguns instantes.
    public static async Task RetrySharingAsync(Action release)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { release(); return; }
            catch (IOException ex) when (attempt < 4 &&
                ((ex.HResult & 0xFFFF) is 32 or 33 or 145 ||
                 ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 32 or 33 or 145 }))
            {
                await Task.Delay(125 << attempt).ConfigureAwait(false);
            }
        }
    }
}

