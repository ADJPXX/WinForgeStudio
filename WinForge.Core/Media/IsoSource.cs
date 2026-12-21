using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinForge.Core;

internal static class IsoDevice
{
    [StructLayout(LayoutKind.Sequential)]
    private struct StorageType
    {
        public uint DeviceId;
        public Guid Vendor;
    }

    [DllImport("virtdisk.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int OpenVirtualDisk(in StorageType type, string path, uint access, uint flags,
        IntPtr parameters, out SafeFileHandle handle);

    [DllImport("virtdisk.dll", ExactSpelling = true)]
    private static extern int AttachVirtualDisk(SafeFileHandle handle, IntPtr security, uint flags, uint provider,
        IntPtr parameters, IntPtr overlapped);

    [DllImport("virtdisk.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetVirtualDiskPhysicalPath(SafeFileHandle handle, ref uint pathSizeInBytes, StringBuilder path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint QueryDosDevice(string name, StringBuilder buffer, int size);

    private static string? Device(SafeFileHandle handle)
    {
        var name = new StringBuilder(512);
        uint length = (uint)name.Capacity * sizeof(char);
        return GetVirtualDiskPhysicalPath(handle, ref length, name) == 0 ? name.ToString() : null;
    }

    public static SafeFileHandle Open(string iso)
    {
        var type = new StorageType { DeviceId = 1, Vendor = new Guid("EC984AEC-A0F9-47E9-901F-71415A66345B") };
        // VIRTUAL_DISK_ACCESS_READ. A opção DETACH faz parte desta máscara para permitir abrir
        // mídias permanentes preexistentes. Não fazemos nenhuma chamada DetachVirtualDisk.
        const uint accessRead = 0x000D0000;
        int result = OpenVirtualDisk(in type, iso, accessRead, 0, IntPtr.Zero, out var handle);
        if (result != 0)
        {
            handle?.Dispose();
            throw new Win32Exception(result);
        }
        try
        {
            if (Device(handle) is not null) return handle;
            // ATTACH_VIRTUAL_DISK_FLAG_READ_ONLY sem PERMANENT_LIFETIME. O próprio Windows
            // libera o vínculo temporário quando o handle é fechado, inclusive após uma falha.
            result = AttachVirtualDisk(handle, IntPtr.Zero, 1, 0, IntPtr.Zero, IntPtr.Zero);
            if (result != 0) throw new Win32Exception(result);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    public static async Task<string> VolumeAsync(SafeFileHandle disk, CancellationToken ct)
    {
        for (int retry = 0; retry < 60; retry++)
        {
            ct.ThrowIfCancellationRequested();
            if (Device(disk) is { } device)
            {
                // Um nome \\.\CDROMn é raiz de dispositivo para Path.GetFileName no Windows.
                string target = @"\Device\" + device[(device.LastIndexOf('\\') + 1)..];
                foreach (string drive in Directory.GetLogicalDrives())
                {
                    var buffer = new StringBuilder(1024);
                    if (QueryDosDevice(drive[..2], buffer, buffer.Capacity) > 0 &&
                        string.Equals(target, buffer.ToString(), StringComparison.OrdinalIgnoreCase) && Directory.Exists(drive))
                        return drive;
                }
            }
            await Task.Delay(250, ct).ConfigureAwait(false);
        }
        throw new IOException("O Windows não atribuiu uma letra ao volume ISO. Verifique se a montagem automática está disponível.");
    }
}

public sealed partial class MediaEngine
{
    public Task ExtractAsync(string iso, string destination, CancellationToken ct) => Task.Run(async () =>
    {
        RequireAdmin();
        iso = ExistingFile(iso, ".iso");
        destination = Vacant(destination);
        CheckSpace(destination, new FileInfo(iso).Length + GiB);
        Report("Ler ISO", "Abrindo mídia em modo somente leitura.", 0);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var disk = IsoDevice.Open(iso);
        string drive = await IsoDevice.VolumeAsync(disk, ct).ConfigureAwait(false);
        ValidateMedia(drive);
        string root = Path.GetDirectoryName(destination)!;
        string staging = Path.Combine(root, $".extract-{Guid.NewGuid():N}");
        CreateExclusiveDirectory(staging);
        Exception? failure = null;
        try
        {
            await CopyMediaAsync(drive, staging, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            Report("Extração", $"Mídia copiada e liberada para edição em {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:N2} s.", 100);
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            // Não excluir pastas pré-existentes nem percorrer links, inclusive ao cancelar.
            await Failure.CleanupAsync(failure, () => Failure.RetrySharingAsync(() =>
                TemporaryTree.Delete(root, staging))).ConfigureAwait(false);
        }
    }, ct);

    private static void ValidateMedia(string folder)
    {
        var boot = new FileInfo(Path.Combine(folder, "sources", "boot.wim"));
        var wim = new FileInfo(Path.Combine(folder, "sources", "install.wim"));
        var esd = new FileInfo(Path.Combine(folder, "sources", "install.esd"));
        if (!boot.Exists || wim.Exists == esd.Exists)
            throw new InvalidDataException("A mídia precisa de sources\\boot.wim e de um único install.wim ou install.esd. " +
                                           "Imagens divididas em .swm não são aceitas.");
        if (boot.Length == 0 || (wim.Exists ? wim : esd).Length == 0)
            throw new InvalidDataException("O arquivo de inicialização ou de instalação está vazio.");
    }

    internal async Task CopyMediaAsync(string source, string destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (IsInside(source, destination) || IsInside(destination, source))
            throw new IOException("A pasta de extração e a origem não podem conter uma à outra.");
        RejectLink(destination);
        var files = SafeFiles(source, ct).ToArray();
        long total = files.Sum(file => file.Length);
        CheckSpace(destination, total);
        var invalid = Path.GetInvalidFileNameChars();
        void CheckName(string name)
        {
            if (name is "" or "." or ".." || name.EndsWith('.') || name.EndsWith(' ') || name.IndexOfAny(invalid) >= 0)
                throw new InvalidDataException($"Nome de arquivo incompatível com a extração. {name}");
        }
        byte[] buffer = new byte[1024 * 1024];
        long done = 0;
        int last = -1;
        string? previousDirectory = null;
        foreach (FileInfo file in files)
        {
            ct.ThrowIfCancellationRequested();
            CheckName(file.Name);
            string relative = Path.GetRelativePath(source, file.FullName);
            string copy = Path.GetFullPath(Path.Combine(destination, relative));
            if (!IsInside(destination, copy)) throw new InvalidDataException("Caminho fora do diretório de extração.");
            string directory = Path.GetDirectoryName(copy)!;
            if (!Paths.Equals(directory, previousDirectory))
            {
                // Conferir cada nível antes de criar o filho. Validar apenas o
                // último diretório permitiria atravessar uma junção intermediária.
                string current = destination;
                string branch = Path.GetRelativePath(destination, directory);
                if (branch != ".")
                {
                    foreach (string part in branch.Split(Path.DirectorySeparatorChar))
                    {
                        CheckName(part);
                        current = Path.Combine(current, part);
                        Directory.CreateDirectory(current);
                        RejectLink(current);
                    }
                }
                previousDirectory = directory;
            }
            await using (var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read,
                             65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (input.Length != file.Length)
                    throw new InvalidDataException($"O tamanho da origem mudou antes da cópia. {relative}");
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) != 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    done += read;
                    int step = (int)(1000.0 * done / Math.Max(1, total));
                    if (step != last) Report("Extração", relative, step / 10.0);
                    last = step;
                }
                if (output.Position != file.Length)
                    throw new InvalidDataException($"A origem mudou ou a leitura foi interrompida. {relative}");
            }
            ct.ThrowIfCancellationRequested();
            File.SetLastWriteTimeUtc(copy, file.LastWriteTimeUtc);
            var flags = file.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive);
            File.SetAttributes(copy, flags != 0 ? flags : FileAttributes.Normal);
        }
    }
}
