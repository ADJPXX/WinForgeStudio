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
        using var inputPath = MediaPathLease.Parent(iso);
        using var outputPath = MediaPathLease.Parent(destination);
        CheckSpace(destination, checked(new FileInfo(iso).Length + GiB));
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
            Directory.Move(ValidateMediaPath(staging), ValidateDestination(destination));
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

    private static void ValidateMedia(string folder, bool allowSplit = false)
    {
        var boot = new FileInfo(ValidateMediaPath(Path.Combine(folder, "sources", "boot.wim")));
        if (!boot.Exists || boot.Length == 0)
            throw new InvalidDataException(@"A mídia precisa de sources\boot.wim válido.");
        var install = InstallFiles(folder);
        if (!allowSplit && Path.GetExtension(install[0]).Equals(".swm", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A entrada requer install.wim ou install.esd. SWM é um formato de saída.");
    }

    internal static string[] InstallFiles(string mediaDir)
    {
        string dir = ValidateMediaPath(Path.Combine(mediaDir, "sources"));
        var single = new[] { "install.wim", "install.esd" }
            .Select(name => ValidateMediaPath(Path.Combine(dir, name))).Where(File.Exists).ToArray();
        var parts = Directory.GetFiles(dir, "install*.swm").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (single.Length + (parts.Count == 0 ? 0 : 1) != 1)
            throw new InvalidDataException("A mídia deve conter uma única imagem de instalação em WIM, ESD ou SWM.");
        var files = single.Length == 1 ? single :
            Enumerable.Range(1, parts.Count).Select(i => ValidateMediaPath(Path.Combine(dir,
                i == 1 ? "install.swm" : $"install{i}.swm"))).ToArray();
        foreach (string file in files)
            if ((parts.Count != 0 && !parts.Contains(file)) || new FileInfo(file).Length == 0)
                throw new InvalidDataException($"Imagem vazia ou segmento ausente. {file}");
        return files;
    }

    internal async Task CopyMediaAsync(string source, string destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (IsInside(source, destination) || IsInside(destination, source))
            throw new IOException("A pasta de extração e a origem não podem conter uma à outra.");
        source = ValidateMediaPath(source);
        destination = ValidateMediaPath(destination);
        using var sourcePath = MediaPathLease.Folder(source);
        using var targetPath = MediaPathLease.Folder(destination);
        var folders = new List<DirectoryInfo>();
        var files = SafeFiles(source, ct, folders).ToArray();
        long total = files.Sum(file => file.Length);
        CheckOutputSpace(destination, total, files.Length == 0 ? 0 : files.Max(file => file.Length));
        var byFolder = files.ToLookup(file => file.DirectoryName!, StringComparer.Ordinal);
        byte[] buffer = new byte[1024 * 1024];
        long done = 0;
        int last = -1;
        foreach (var folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            string relativeDir = Path.GetRelativePath(source, folder.FullName);
            if (relativeDir != "." && !MediaPathLease.ValidName(folder.Name))
                throw new InvalidDataException($"Nome de pasta incompatível com a extração. {folder.Name}");
            string directory = Path.GetFullPath(Path.Combine(destination, relativeDir));
            if (!IsInside(destination, directory)) throw new InvalidDataException("Pasta fora do diretório de extração.");
            using var inputPath = MediaPathLease.Folder(folder.FullName);
            using var outputPath = MediaPathLease.Folder(directory, create: true);
            foreach (FileInfo file in byFolder[folder.FullName])
            {
                ct.ThrowIfCancellationRequested();
                if (!MediaPathLease.ValidName(file.Name))
                    throw new InvalidDataException($"Nome de arquivo incompatível com a extração. {file.Name}");
                string copy = Path.Combine(directory, file.Name);
                string relative = Path.GetRelativePath(source, file.FullName);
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
}
