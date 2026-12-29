using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinForge.Core;

/// <summary>Remove somente os nomes do instalador na imagem, preservando ACL, proprietário
/// e atributos de outras referências ao mesmo arquivo, por exemplo em WinSxS.</summary>
internal static class OneDriveInstaller
{
    private const uint Delete = 0x10000, ReadAttributes = 0x80;
    private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const int FileDispositionInfo = 4, FileDispositionInfoEx = 21;
    private const uint MarkForDeletion = 1, IgnoreReadOnly = 0x10;
    private const int AccessDenied = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { internal uint Low; internal int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { internal uint Count; internal Luid Id; internal uint Attributes; }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle token, TokenAccessLevels access,
        nint attributes, int impersonationLevel, int tokenType, out SafeAccessTokenHandle copy);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out Luid id);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll,
        in TokenPrivileges state, uint size, nint previous, nint required);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string file, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int info, in uint data, uint size);

    private static IOException Error(string operation, int code) =>
        new($"{operation} • Win32 {code} • {new Win32Exception(code).Message}",
            unchecked((int)0x80070000) | (code & 0xffff));

    private static SafeFileHandle Open(string path)
    {
        var handle = CreateFileW(path, Delete | ReadAttributes, FileShare.ReadWrite | FileShare.Delete,
            0, FileMode.Open, BackupSemantics | OpenReparsePoint, 0);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw Error("Abrir o instalador para remoção", error);
    }

    private static SafeFileHandle OpenProtected(string path)
    {
        // O token do processo não é modificado. A permissão de restauração fica habilitada
        // na cópia só durante a abertura síncrona do arquivo já validado.
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        const TokenAccessLevels rights = TokenAccessLevels.Query | TokenAccessLevels.AdjustPrivileges |
            TokenAccessLevels.Duplicate | TokenAccessLevels.Impersonate;
        const int securityImpersonation = 2, tokenImpersonation = 2;
        if (!DuplicateTokenEx(identity.AccessToken, rights, 0, securityImpersonation, tokenImpersonation, out var copy))
            throw Error("Preparar o acesso de restauração", Marshal.GetLastPInvokeError());
        using (copy)
        {
            if (!LookupPrivilegeValueW(null, "SeRestorePrivilege", out var id))
                throw Error("Consultar o privilégio de restauração", Marshal.GetLastPInvokeError());
            var state = new TokenPrivileges { Count = 1, Id = id, Attributes = 2 }; // SE_PRIVILEGE_ENABLED
            bool adjusted = AdjustTokenPrivileges(copy, false, in state, 0, 0, 0);
            int code = Marshal.GetLastPInvokeError(); // ERROR_NOT_ALL_ASSIGNED mesmo com retorno TRUE
            if (!adjusted || code != 0) throw Error("Habilitar a restauração de arquivos da imagem", code);
            return WindowsIdentity.RunImpersonated(copy, () => Open(path));
        }
    }

    private static bool Present(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                throw new IOException("Um diretório ocupa o caminho do instalador.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void DeleteEntry(SafeFileHandle handle, string expected, CancellationToken ct)
    {
        var attributes = WimPath.ValidateInstallerHandle(handle);
        var name = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 0);
        if (length == 0) throw Error("Conferir o caminho do instalador", Marshal.GetLastPInvokeError());
        if (length >= name.Capacity || !string.Equals(name.ToString(), @"\\?\" + expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException("O caminho aberto não corresponde ao instalador da imagem. Remoção bloqueada.");
        ct.ThrowIfCancellationRequested();
        bool readOnly = (attributes & FileAttributes.ReadOnly) != 0;
        uint flags = readOnly ? MarkForDeletion | IgnoreReadOnly : MarkForDeletion;
        if (!SetFileInformationByHandle(handle, readOnly ? FileDispositionInfoEx : FileDispositionInfo, in flags, sizeof(uint)))
            throw Error("Remover o instalador na imagem", Marshal.GetLastPInvokeError());
    }

    internal static async Task RemoveAsync(string mount, MediaEngine? engine, IProgress<MediaProgress> progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        mount = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mount));
        string? workspace = Path.GetDirectoryName(mount);
        if (workspace == null || !Guid.TryParseExact(Path.GetFileName(workspace), "N", out _))
            throw new InvalidDataException("Pasta de trabalho inválida para a remoção do OneDrive.");
        WimMountManager.ValidateMount(workspace, mount);
        engine?.RequireActiveMount(mount);
        void Report(string message)
        {
            try { progress.Report(new("OneDrive", message)); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Progresso do OneDrive indisponível. {0}", error); }
        }
        foreach (var folder in new[] { "System32", "SysWOW64" })
        {
            string relative = $@"Windows\{folder}\OneDriveSetup.exe";
            bool removed = false;
            try
            {
                await Failure.RetrySharingAsync(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    string path = OfflineRegistry.VerifiedPath(mount, relative);
                    if (!Present(path)) return;
                    Report($"Removendo {folder}\\OneDriveSetup.exe da imagem.");
                    SafeFileHandle handle;
                    try { handle = Open(path); }
                    catch (IOException ex) when ((ex.HResult & 0xffff) == AccessDenied && engine != null)
                    {
                        engine.RequireActiveMount(mount);
                        Report("Arquivo protegido. Usando restauração somente na cópia offline.");
                        handle = OpenProtected(OfflineRegistry.VerifiedPath(mount, relative));
                    }
                    using (handle) DeleteEntry(handle, path, ct);
                    removed = true;
                    if (Present(path)) throw Error("O instalador ainda está em uso", 32);
                }).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Não foi possível remover {relative} da imagem. " +
                    "A geração foi interrompida para evitar uma remoção incompleta do OneDrive. " + ex.Message, ex);
            }
            Report(removed ? $"Instalador removido de {folder}." : $"Instalador ausente em {folder}.");
        }
    }
}
