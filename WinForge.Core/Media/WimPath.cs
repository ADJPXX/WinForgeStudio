using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WinForge.Core;

/// <summary>Dentro de uma WIM, o filtro WIMMount também usa pontos de nova análise.
/// Só ele é admitido aqui. A raiz, os diretórios do projeto e entradas externas
/// continuam proibindo qualquer ponto de nova análise.</summary>
internal static class WimPath
{
    private const uint WimTag = 0x80000008;
    private const uint ReadAttributes = 0x80, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const int FileAttributeTagInfo = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag
    {
        internal FileAttributes Attributes;
        internal uint Tag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind,
        out AttributeTag data, uint length);

    internal static bool IsWimTag(uint tag) => tag == WimTag;

    internal static FileAttributes ValidateInstallerHandle(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, out var data, (uint)Marshal.SizeOf<AttributeTag>()))
            throw new IOException("Não foi possível verificar o instalador na imagem.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        if ((data.Attributes & FileAttributes.Directory) != 0 ||
            ((data.Tag != 0 || (data.Attributes & FileAttributes.ReparsePoint) != 0) && !IsWimTag(data.Tag)))
            throw new IOException("A entrada do instalador é um diretório ou redirecionamento. Remoção bloqueada.");
        return data.Attributes;
    }

    internal static void CheckEntry(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) return;
        using var handle = CreateFileW(path, ReadAttributes, FileShare.ReadWrite | FileShare.Delete,
            0, FileMode.Open, BackupSemantics | OpenReparsePoint, 0);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, FileAttributeTagInfo,
                out var data, (uint)Marshal.SizeOf<AttributeTag>()))
            throw new IOException("Não foi possível verificar a entrada da imagem. " + path,
                new Win32Exception(Marshal.GetLastWin32Error()));
        if (IsWimTag(data.Tag)) return;
        // /Optimize pode materializar a entrada entre a consulta inicial e a abertura.
        if (data.Tag == 0 && (data.Attributes & FileAttributes.ReparsePoint) == 0 &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) return;
        throw new IOException($"Redirecionamento não permitido na imagem (0x{data.Tag:X8}). {path}");
    }
}
