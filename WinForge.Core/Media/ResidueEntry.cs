using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WinForge.Core;

// FILE_ID_INFO mantém os 128 bits que identificam o objeto no ReFS e também
// funciona no NTFS. O índice legado de 64 bits não identifica um arquivo ReFS.
internal readonly record struct ResidueIdentity(ulong Volume, ulong Low, ulong High);

/// <summary>Abre o próprio objeto sem atravessar o último link. Na exclusão mantém
/// o nome reservado e aplica a disposição ao mesmo handle que foi inspecionado.</summary>
internal sealed class ResidueEntry : IDisposable
{
    private const uint ReadAttributes = 0x80, ReadData = 1, DeleteAccess = 0x10000;
    private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal FileAttributes Attributes;
        internal uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WrittenLow, WrittenHigh;
        internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        internal ulong Volume, Low, High;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string file, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind,
        out FileIdInfo identity, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, in uint flags, uint size);

    private readonly SafeFileHandle handle;
    private readonly FileInformation info;
    internal string Path { get; }
    internal ResidueIdentity Identity { get; }
    internal bool Directory => info.Attributes.HasFlag(FileAttributes.Directory);
    internal long Length => Directory ? 0 : checked((long)(((ulong)info.SizeHigh << 32) | info.SizeLow));
    internal FileAttributes Attributes => info.Attributes;
    internal ulong Created => ((ulong)info.CreatedHigh << 32) | info.CreatedLow;
    internal ulong Written => ((ulong)info.WrittenHigh << 32) | info.WrittenLow;

    internal ResidueEntry(string path, bool delete = false, bool moving = false)
    {
        Path = path;
        uint access = ReadAttributes | (moving ? 0 : ReadData) | (delete ? DeleteAccess : 0);
        handle = CreateFileW(@"\\?\" + path, access, moving ? FileShare.ReadWrite | FileShare.Delete : FileShare.Read,
            0, FileMode.Open, BackupSemantics | OpenReparsePoint, 0);
        try
        {
            info = Inspect(path);
            const int fileIdInfo = 18;
            if (!GetFileInformationByHandleEx(handle, fileIdInfo, out var id, (uint)Marshal.SizeOf<FileIdInfo>()))
                throw new IOException("Não foi possível obter a identidade física. " + path, new Win32Exception(Marshal.GetLastPInvokeError()));
            Identity = new(id.Volume, id.Low, id.High);
            if ((id.High | id.Low) == 0) throw new IOException("Identidade física indisponível. " + path);
        }
        catch { handle.Dispose(); throw; }
    }

    private FileInformation Inspect(string path)
    {
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var current))
            throw new IOException("Não foi possível conferir o resíduo. " + path, new Win32Exception(Marshal.GetLastPInvokeError()));
        MediaPathLease.CheckEntry(path, current.Attributes);
        if (current.Links != 1)
            throw new IOException("Entrada com múltiplos vínculos (hardlink). " + path);
        MediaPathLease.VerifyHandle(handle, path);
        return current;
    }

    internal byte[] ReadMarker() => ReadBounded(4096);

    internal byte[] ReadBounded(int limit)
    {
        if (Directory || Length <= 0 || Length > limit) throw new InvalidDataException("Tamanho inválido do registro.");
        var bytes = new byte[Length];
        int offset = 0;
        while (offset < bytes.Length)
        {
            int read = RandomAccess.Read(handle, bytes.AsSpan(offset), offset);
            if (read == 0) throw new InvalidDataException("Leitura incompleta do registro.");
            offset += read;
        }
        return bytes;
    }

    // A raiz fica aberta durante as consultas ao DISM. Entradas acrescentadas,
    // substituídas ou removidas podem ter alterado os metadados desse handle.
    internal void RequireUnchanged()
    {
        var current = Inspect(Path);
        if (current.Attributes != info.Attributes || current.CreatedHigh != info.CreatedHigh ||
            current.CreatedLow != info.CreatedLow || current.WrittenHigh != info.WrittenHigh ||
            current.WrittenLow != info.WrittenLow || current.SizeHigh != info.SizeHigh ||
            current.SizeLow != info.SizeLow)
            throw new IOException("A entrada mudou após a inspeção. Atualize a lista de resíduos. " + Path);
    }

    internal void Delete()
    {
        const int disposition = 4, dispositionEx = 21;
        const uint mark = 1, ignoreReadOnly = 0x10;
        bool readOnly = Inspect(Path).Attributes.HasFlag(FileAttributes.ReadOnly);
        uint flags = readOnly ? mark | ignoreReadOnly : mark;
        if (!SetFileInformationByHandle(handle, readOnly ? dispositionEx : disposition, in flags, sizeof(uint)))
            throw new IOException("Não foi possível excluir o resíduo. " + Path, new Win32Exception(Marshal.GetLastPInvokeError()));
        Dispose();
    }

    public void Dispose() => handle.Dispose();
}
