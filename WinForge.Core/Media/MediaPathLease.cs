using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace WinForge.Core;

/// <summary>Confere cada nível antes de consultar o filho. Mantém os diretórios
/// abertos sem compartilhar exclusão durante operações que precisam usar nomes.</summary>
internal sealed class MediaPathLease : IDisposable
{
    private readonly List<SafeFileHandle> handles = [];
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();
    private static readonly Regex DeviceName = new(
        @"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]) *(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private const uint ReadAttributes = 0x80, ListDirectory = 1, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnData = (FileAttributes)0x400000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    internal static void CheckEntry(string path, FileAttributes attributes)
    {
        if ((attributes & (FileAttributes.Offline | RecallOnOpen | RecallOnData)) != 0)
            throw new IOException($"O arquivo ou a pasta está sob demanda. Use uma cópia local disponível. {path}");
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"O caminho contém um link, junção ou ponto de nova análise. {path}");
    }

    internal static bool ValidName(string name) => name.Length is > 0 and <= 255 &&
        !name.EndsWith('.') && !name.EndsWith(' ') && name.IndexOfAny(Invalid) < 0 && !DeviceName.IsMatch(name);

    private static string LocalPath(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) full = full[4..];
        if (full.Length < 3 || !char.IsAsciiLetter(full[0]) || full[1] != ':' || full[2] != '\\' ||
            new DriveInfo(full[..3]).DriveType == DriveType.Network)
            throw new IOException("Use um caminho de mídia em uma unidade local, sem redirecionamento.");
        return full;
    }

    internal static MediaPathLease Parent(string file, bool create = false) =>
        Open(Path.GetDirectoryName(LocalPath(file)) ?? throw new ArgumentException("Arquivo de mídia inválido."),
            directory: true, create);

    internal static MediaPathLease Folder(string directory, bool create = false) =>
        Folder(directory, out _, create);

    internal static MediaPathLease Folder(string directory, out string full, bool create = false)
    {
        full = LocalPath(directory);
        return Open(full, directory: true, create);
    }

    internal static MediaPathLease ForFile(string path, out string full)
    {
        full = LocalPath(path);
        return Open(full, directory: false);
    }

    internal static string Validate(string path)
    {
        using var lease = ForFile(path, out string full);
        return full;
    }

    private static MediaPathLease Open(string full, bool directory, bool create = false)
    {
        var lease = new MediaPathLease();
        try
        {
            string current = full[..3];
            var parts = full.Length == 3 ? Array.Empty<string>() : full[3..].Split('\\');
            bool missing = false;
            for (int i = -1; i < parts.Length; i++)
            {
                if (i >= 0)
                {
                    string part = parts[i];
                    if (!ValidName(part))
                        throw new ArgumentException($"Nome inválido ou fluxo de dados alternativo no caminho de mídia. {part}");
                    current = Path.Combine(current, part);
                }
                if (missing) continue;
                FileAttributes attributes;
                try { attributes = File.GetAttributes(current); }
                catch (IOException e) when ((!directory || create) && i >= 0 && e is FileNotFoundException or DirectoryNotFoundException)
                {
                    if (!create) { missing = true; continue; }
                    attributes = Directory.CreateDirectory(current).Attributes;
                }
                CheckEntry(current, attributes);
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    if (!directory && i == parts.Length - 1) break;
                    throw new IOException($"Há um arquivo no lugar de uma pasta de mídia. {current}");
                }
                lease.Hold(current);
            }
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    private void Hold(string directory)
    {
        string expected = @"\\?\" + directory;
        var handle = CreateFileW(expected, ReadAttributes | ListDirectory, FileShare.ReadWrite, 0, FileMode.Open,
            BackupSemantics | OpenReparsePoint, 0);
        handles.Add(handle);
        if (handle.IsInvalid)
            throw new IOException($"Falha ao proteger a pasta de mídia. {directory}", new Win32Exception(Marshal.GetLastPInvokeError()));
        VerifyHandle(handle, directory);
    }

    internal static void VerifyHandle(SafeFileHandle handle, string directory)
    {
        string expected = @"\\?\" + directory;
        CheckEntry(directory, File.GetAttributes(directory));
        var resolved = new StringBuilder(expected.Length + 2);
        uint length = GetFinalPathNameByHandleW(handle, resolved, (uint)resolved.Capacity, 0);
        if (length == 0)
            throw new IOException($"Falha ao confirmar o caminho físico. {directory}", new Win32Exception(Marshal.GetLastPInvokeError()));
        if (length >= resolved.Capacity || !string.Equals(expected, resolved.ToString(), StringComparison.OrdinalIgnoreCase))
            throw new IOException($"A entrada de mídia aponta para outro caminho. Use o nome local completo. {directory}");
    }

    public void Dispose()
    {
        for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
        handles.Clear();
    }
}
