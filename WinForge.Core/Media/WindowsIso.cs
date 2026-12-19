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

    // A imagem e os streams COM permanecem no mesmo worker durante toda a escrita.
    // Nenhuma cópia de install.wim é preparada no diretório temporário do IMAPI.
    internal static string Write(string media, string bios, string efi, string destination,
        Action<int> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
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
            dynamic image = Create("IMAPI2FS.MsftFileSystemImage");
            image.FileSystemsToCreate = 4; // FsiFileSystemUDF
            image.UDFRevision = 0x102;
            image.FreeMediaBlocks = 0;
            image.StageFiles = false;
            image.VolumeName = "WINFORGE";
            image.BootImageOptionsArray = new object[] { Boot(bios, 0), Boot(efi, 0xEF) };
            dynamic root = Track((object)image.Root);
            ct.ThrowIfCancellationRequested();
            root.AddTree(ExtendedPath(media), false);
            ct.ThrowIfCancellationRequested();
            dynamic result = Track((object)image.CreateResultImage());
            var input = (IStream)Track((object)result.ImageStream);
            long bytes = checked((long)result.TotalBlocks * (int)result.BlockSize);
            return Transfer(input, bytes, destination, progress, ct);
        }
        finally
        {
            while (objects.TryPop(out var instance))
                Marshal.ReleaseComObject(instance);
        }
    }

    private static string Transfer(IStream input, long length, string destination, Action<int> progress, CancellationToken ct)
    {
        using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1, FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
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
                int read = Marshal.ReadInt32(count);
                if (read <= 0 || read > request) throw new EndOfStreamException("Fluxo da imagem UDF incompleto.");
                file.Write(buffer, 0, read);
                sha.AppendData(buffer, 0, read);
                int percent = (int)(100L * file.Position / length);
                if (percent != last) progress(last = percent);
            }
            ct.ThrowIfCancellationRequested();
            file.Flush(true);
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        finally { Marshal.FreeHGlobal(count); }
    }
}
