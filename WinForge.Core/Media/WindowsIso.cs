using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;

namespace WinForge.Core;

/// <summary>Grava um UDF 1.02 com as duas imagens de boot da mídia, via IMAPI2FS do Windows.</summary>
internal static class WindowsIso
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateStreamOnFileEx(string file, uint mode, uint attributes,
        [MarshalAs(UnmanagedType.Bool)] bool create, IStream? template, out IStream stream);

    // AddTree também precisa do prefixo quando só um descendente ultrapassa MAX_PATH.
    // O nome dentro da ISO permanece relativo à raiz, sem o prefixo do sistema de arquivos.
    private static string ExtendedPath(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    // O construtor COM já abre um arquivo temporário antes de aceitar WorkingDirectory.
    // Serializar somente a inicialização deixa a leitura e a gravação independentes.
    private static readonly object Initialization = new();

    internal static async Task<string> WriteAsync(string media, string bios, string efi, string destination,
        IsoOptions options, Action<int> progress, CancellationToken ct, Action<string>? notify = null,
        IsoTelemetry? telemetry = null)
    {
        ct.ThrowIfCancellationRequested();
        options.Validate();
        string Attempt() => WriteAttempt(media, bios, efi, destination, options, progress, ct, telemetry);
        try
        {
            return Attempt();
        }
        catch (COMException error) when (unchecked((uint)error.HResult) == 0xC0AAB138 &&
            !ct.IsCancellationRequested && !Path.Exists(destination))
        {
            const string message = "O IMAPI2 não abriu seu arquivo de trabalho (0xC0AAB138). Nova tentativa em pasta exclusiva.";
            if (notify != null) notify(message);
            else Trace.TraceWarning(message);
            await Task.Delay(350, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (Path.Exists(destination)) throw;
            telemetry?.RetryStash();
            return Attempt();
        }
    }

    // A imagem e os streams COM são criados e liberados no mesmo worker a cada tentativa.
    private static string WriteAttempt(string media, string bios, string efi, string destination, IsoOptions options,
        Action<int> progress, CancellationToken ct, IsoTelemetry? telemetry)
    {
        ct.ThrowIfCancellationRequested();
        // Mesmo com StageFiles=false o IMAPI2 grava arquivos de trabalho para compor o UDF.
        // Um diretório por tentativa impede que duas imagens compartilhem esses arquivos.
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(media)))
            ?? throw new IOException("A mídia deve estar em uma pasta de trabalho.");
        using var lease = MediaPathLease.Folder(parent);
        string scratch = Path.Combine(parent, "imapi-" + Guid.NewGuid().ToString("N"));
        MediaEngine.CreateExclusiveDirectory(scratch);
        try
        {
            return WriteCore(media, bios, efi, destination, options, scratch, progress, ct, telemetry);
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A limpeza protegida da tentativa de construção recolhe o restante.
                Trace.TraceWarning("Temporário do IMAPI2 preservado em {0}. {1}", scratch, error.Message);
            }
        }
    }

    private static string WriteCore(string media, string bios, string efi, string destination,
        IsoOptions options, string scratch, Action<int> progress, CancellationToken ct, IsoTelemetry? telemetry)
    {
        var objects = new Stack<object>();
        object Track(object instance)
        {
            objects.Push(instance);
            return instance;
        }
        object Create(string progId) =>
            Track(Activator.CreateInstance(Type.GetTypeFromProgID(progId, true)!)!);
        object Boot(string file, int platform)
        {
            dynamic option = Create("IMAPI2FS.BootOptions");
            SHCreateStreamOnFileEx(ExtendedPath(file), 0x20, 0, false, null, out var data);
            Track(data);
            option.PlatformId = platform;
            option.AssignBootImage(data);
            // AssignBootImage identifica 1,44 MiB como disquete. O boot EFI exige no-emulation.
            option.Emulation = 0;
            return option;
        }
        try
        {
            dynamic image;
            lock (Initialization)
            {
                ct.ThrowIfCancellationRequested();
                image = Create("IMAPI2FS.MsftFileSystemImage");
                image.WorkingDirectory = scratch;
            }
            ct.ThrowIfCancellationRequested();
            image.FileSystemsToCreate = 4; // FsiFileSystemUDF
            image.UDFRevision = 0x102;
            image.FreeMediaBlocks = 0;
            image.StageFiles = false;
            image.VolumeName = options.Label;
            image.BootImageOptionsArray = new object[] { Boot(bios, 0), Boot(efi, 0xEF) };
            dynamic root = Track((object)image.Root);
            ct.ThrowIfCancellationRequested();
            telemetry?.StartCom("AddTree");
            ct.ThrowIfCancellationRequested();
            long started = Stopwatch.GetTimestamp();
            try { root.AddTree(ExtendedPath(media), false); }
            finally { telemetry?.Record("AddTree", Stopwatch.GetElapsedTime(started)); }
            ct.ThrowIfCancellationRequested();
            telemetry?.StartCom("CreateResultImage");
            ct.ThrowIfCancellationRequested();
            dynamic result;
            started = Stopwatch.GetTimestamp();
            try { result = Track((object)image.CreateResultImage()); }
            finally { telemetry?.Record("CreateResultImage", Stopwatch.GetElapsedTime(started)); }
            ct.ThrowIfCancellationRequested();
            var input = (IStream)Track((object)result.ImageStream);
            long bytes = checked((long)result.TotalBlocks * (int)result.BlockSize);
            if (bytes <= 0 || bytes % 2048 != 0)
                throw new InvalidDataException("O IMAPI2 retornou um tamanho inválido para a imagem UDF.");
            return Transfer(input, bytes, destination, progress, ct, telemetry);
        }
        finally
        {
            while (objects.TryPop(out var instance))
                Marshal.ReleaseComObject(instance);
        }
    }

    private static string Transfer(IStream input, long length, string destination, Action<int> progress,
        CancellationToken ct, IsoTelemetry? telemetry)
    {
        ct.ThrowIfCancellationRequested();
        var total = Stopwatch.StartNew();
        using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1, FileOptions.SequentialScan);
        var hashing = Stopwatch.StartNew();
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hashing.Stop();
        var buffer = new byte[1024 * 1024];
        var count = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            int last = -1;
            while (file.Position < length)
            {
                ct.ThrowIfCancellationRequested();
                int request = (int)Math.Min(buffer.Length, length - file.Position);
                input.Read(buffer, request, count);
                ct.ThrowIfCancellationRequested();
                int read = Marshal.ReadInt32(count);
                if (read <= 0 || read > request) throw new EndOfStreamException("Fluxo da imagem UDF incompleto.");
                file.Write(buffer, 0, read);
                hashing.Start();
                sha.AppendData(buffer, 0, read);
                hashing.Stop();
                int percent = (int)(100L * file.Position / length);
                if (percent != last)
                {
                    telemetry?.Bytes(file.Position, length);
                    progress(last = percent);
                }
            }
            ct.ThrowIfCancellationRequested();
            file.Flush(true);
            ct.ThrowIfCancellationRequested();
            hashing.Start();
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        finally
        {
            hashing.Stop();
            total.Stop();
            Marshal.FreeHGlobal(count);
            // O hash é incremental. A soma das duas fases representa uma única passagem pelo fluxo.
            telemetry?.Record("Stream", total.Elapsed - hashing.Elapsed);
            telemetry?.Record("SHA-256", hashing.Elapsed);
        }
    }
}
