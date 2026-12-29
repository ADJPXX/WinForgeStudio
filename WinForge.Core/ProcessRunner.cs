using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinForge.Core;

internal sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>Inicia uma ferramenta conhecida pelo motor. Não usa shell, PATH ou diretório herdado.</summary>
internal static class ProcessRunner
{
    // CreateProcessW exige uma linha mutável. Aspas e barras seguem as regras do CRT do Windows.
    internal static StringBuilder CommandLine(string path, IReadOnlyList<string> args)
    {
        // O limite de CreateProcessW inclui o terminador nulo. Rejeite antes da
        // alocação e antes de enumerar os demais argumentos de uma linha inviável.
        const int limit = 32766;
        static ArgumentException TooLong() => new("A linha de comando excede o limite do Windows.");
        if (path.Length > limit - 2) throw TooLong();
        if (!Path.IsPathFullyQualified(path) || path.Contains('"') || path.Contains('\0'))
            throw new ArgumentException("O executável precisa de um caminho absoluto válido.", nameof(path));
        var command = new StringBuilder().Append('"').Append(path).Append('"');
        foreach (string value in args)
        {
            if (value.Length >= limit - command.Length) throw TooLong();
            if (value.Contains('\0')) throw new ArgumentException("Argumento inválido.", nameof(args));
            command.Append(' ');
            if (value.Length > 0 && value.IndexOfAny([' ', '\t', '"', '\r', '\n']) < 0)
            {
                command.Append(value);
                continue;
            }
            command.Append('"');
            int slashes = 0;
            foreach (char ch in value)
            {
                if (ch == '\\') { slashes++; continue; }
                command.Append('\\', ch == '"' ? 2 * slashes + 1 : slashes);
                command.Append(ch);
                slashes = 0;
            }
            command.Append('\\', 2 * slashes).Append('"');
            if (command.Length > limit) throw TooLong();
        }
        return command;
    }

    // O lado pai usa I/O sobreposto para cancelar a leitura mesmo sem EOF. O lado filho
    // usa o modo síncrono esperado pelos utilitários de console. Cada pipe tem uma única instância.
    private sealed record OutputPipe(NamedPipeServerStream Reader, NamedPipeClientStream Writer) : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

        public static OutputPipe Open()
        {
            string id = $"WinForge-{Guid.NewGuid():N}";
            var reader = new NamedPipeServerStream(id, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance);
            try
            {
                var writer = new NamedPipeClientStream(".", id, PipeDirection.Out, PipeOptions.None,
                    TokenImpersonationLevel.Anonymous, HandleInheritability.Inheritable);
                try
                {
                    writer.Connect(3000);
                    reader.WaitForConnection();
                    // As duas pontas devem ter sido abertas por este processo antes da herança.
                    if (!GetNamedPipeClientProcessId(reader.SafePipeHandle, out int pid) || pid != Environment.ProcessId)
                        throw new IOException("Não foi possível validar o canal de saída da ferramenta.");
                    return new(reader, writer);
                }
                catch { writer.Dispose(); throw; }
            }
            catch { reader.Dispose(); throw; }
        }

        public void Dispose()
        {
            Writer.Dispose();
            Reader.Dispose();
        }
    }

    // StreamReader.ReadLineAsync aloca até encontrar a próxima quebra. Limitar também
    // uma linha individual evita um pico antes de o limite da listagem ser verificado.
    private static async Task ReadLinesAsync(StreamReader reader, Action<string> emit, CancellationToken token)
    {
        const int maxLine = 1024 * 1024;
        var chars = new char[4096];
        var line = new StringBuilder();
        bool afterCR = false;
        int count;
        while ((count = await reader.ReadAsync(chars.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            int start = 0;
            for (int i = 0; i < count; i++)
            {
                char ch = chars[i];
                if (ch is not ('\r' or '\n')) continue;
                bool paired = ch == '\n' && afterCR && start == i;
                if (!paired)
                {
                    AppendSegment(start, i - start);
                    emit(line.ToString());
                    line.Clear();
                }
                afterCR = ch == '\r';
                start = i + 1;
            }
            if (start != count)
            {
                afterCR = false;
                AppendSegment(start, count - start);
            }
        }
        if (line.Length != 0) emit(line.ToString());

        void AppendSegment(int start, int length)
        {
            if (line.Length + length > maxLine)
                throw new InvalidDataException("Uma linha de saída excedeu 1.048.576 caracteres.");
            line.Append(chars, start, length);
        }
    }

    internal static async Task<ProcessResult> RunAsync(string path, IReadOnlyList<string> args, CancellationToken ct,
        TimeSpan timeout, Action<string, bool>? onLine = null, string? workingDirectory = null,
        Encoding? encoding = null, bool captureOutput = true, MountProcessLifetime? mountLifetime = null)
    {
        ct.ThrowIfCancellationRequested();
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        string directory = workingDirectory ?? Environment.SystemDirectory;
        if (!Path.IsPathFullyQualified(directory) || directory.Contains('\0'))
            throw new ArgumentException("O diretório de execução deve ser absoluto.", nameof(workingDirectory));
        var command = CommandLine(path, args);
        // Inclusive CreateProcess e Kill podem demorar. Não os executar no Dispatcher.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        ct.ThrowIfCancellationRequested();
        var job = Win32JobObject.Create();
        try
        {
            var result = await RunInJobAsync(job, path, command, directory, ct, timeout, onLine, encoding,
                captureOutput, mountLifetime != null).ConfigureAwait(false);
            if (mountLifetime != null && result.ExitCode is 0 or 3010)
            {
                ct.ThrowIfCancellationRequested();
                mountLifetime.Retain(job);
                job = null; // Somente o escopo da montagem passa a ser dono do handle.
            }
            return result;
        }
        catch (Exception failure) when (!Failure.HasUnconfirmedProcess(failure) && mountLifetime != null)
        {
            // Inclusive cancelamento ou erro de leitura depois da saída normal da raiz.
            try { if (job != null) await job.FinishAsync().ConfigureAwait(false); }
            catch (Exception release) { throw new AggregateException(failure, release); }
            throw;
        }
        finally { job?.Dispose(); }
    }

    private static async Task<ProcessResult> RunInJobAsync(Win32JobObject job, string path, StringBuilder command,
        string directory, CancellationToken ct, TimeSpan timeout, Action<string, bool>? onLine, Encoding? encoding,
        bool captureOutput, bool allowMountServer)
    {
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        using var childInput = input.ClientSafePipeHandle;
        using var output = OutputPipe.Open();
        using var error = OutputPipe.Open();
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var endReads = new CancellationTokenSource();
        abort.CancelAfter(timeout);
        ct.ThrowIfCancellationRequested();
        using var process = job.Start(path, command, directory, childInput, output.Writer.SafePipeHandle, error.Writer.SafePipeHandle);
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        bool keepServer = false;

        async Task DrainAsync(OutputPipe pipe, StringBuilder text, bool errors)
        {
            try
            {
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
                using var reader = new StreamReader(pipe.Reader, encoding ?? Console.OutputEncoding,
                    detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
                bool complete = captureOutput && !errors;
                await ReadLinesAsync(reader, line =>
                {
                    // A listagem do DISM precisa ser completa. Para o progresso basta guardar o fim do log.
                    if (complete && text.Length + (long)line.Length + Environment.NewLine.Length > 64 * 1024 * 1024)
                        throw new InvalidDataException("A saída da ferramenta é grande demais para uma leitura íntegra.");
                    text.AppendLine(line);
                    if (!complete && text.Length > 16384) text.Remove(0, text.Length - 8192);
                    onLine?.Invoke(line, errors);
                }, endReads.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (endReads.IsCancellationRequested && keepServer)
            {
                Trace.TraceInformation("O auxiliar de montagem manteve um pipe aberto após a saída da ferramenta.");
            }
            catch
            {
                // Se um leitor falhar, não esperar por um filho bloqueado tentando escrever.
                abort.Cancel();
                throw;
            }
        }

        Task readOut = Task.CompletedTask, readErr = Task.CompletedTask;
        try
        {
            childInput.Dispose();
            input.Dispose();
            output.Writer.Dispose();
            error.Writer.Dispose();
            readOut = DrainAsync(output, stdout, false);
            readErr = DrainAsync(error, stderr, true);
            try
            {
                await Win32JobObject.WaitForSignalAsync(process, abort.Token).ConfigureAwait(false);
                if (allowMountServer)
                {
                    await process.WaitForExitAsync(abort.Token).ConfigureAwait(false);
                    keepServer = process.ExitCode is 0 or 3010 && !abort.IsCancellationRequested;
                }
            }
            catch (OperationCanceledException) when (abort.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
                {
                    Trace.TraceWarning("Kill não confirmou a árvore de {0}. O job confirmará a saída. {1}",
                        Path.GetFileName(path), ex.Message);
                }
            }
        }
        finally
        {
            try
            {
                if (!keepServer) await job.FinishAsync(process).ConfigureAwait(false);
            }
            catch (ProcessCleanupException failure)
            {
                endReads.Cancel();
                try { await Task.WhenAll(readOut, readErr).ConfigureAwait(false); }
                catch (Exception readError) { throw new AggregateException(failure, readError); }
                throw;
            }
            endReads.CancelAfter(keepServer ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(15));
            try { await Task.WhenAll(readOut, readErr).ConfigureAwait(false); }
            catch (OperationCanceledException ex) when (endReads.IsCancellationRequested)
            {
                throw new IOException("Os fluxos de saída não fecharam após o término do comando.", ex);
            }
        }
        ct.ThrowIfCancellationRequested();
        if (abort.IsCancellationRequested)
            throw new TimeoutException($"A execução de {Path.GetFileName(path)} excedeu {timeout}.");
        return new(process.ExitCode, stdout.ToString(), stderr.ToString());
    }
}
