using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace WinForge.Core;

/// <summary>Preferências locais indicam onde procurar. Só a raiz reservada pelo
/// administrador, com proprietário, permissões e identidade conferidos, autoriza manutenção.</summary>
internal static class WorkspaceStorage
{
    private const string Prefix = "WinForge-Jobs-";
    private const string Marker = ".winforge-root";
    private const long MinimumSpace = 6L << 30;
    internal static string DefaultRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinForge Studio", "Jobs");

    // SECURITY_ATTRIBUTES é aplicado no CreateDirectoryW. Não há intervalo em que a
    // pasta já exista com as permissões de escrita herdadas do volume escolhido.
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        internal int Length;
        internal nint Descriptor;
        internal int Inherit;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, in SecurityAttributes attributes);

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CfGetSyncRootInfoByPath(string path, int kind, out long id, uint size, out uint length);

    private static bool ReservedName(string name) =>
        name.Length == Prefix.Length + 32 && name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
        Guid.TryParseExact(name.AsSpan(Prefix.Length), "N", out _);

    internal static bool ReservedPath(string path)
    {
        string full = Path.GetFullPath(path);
        return MediaEngine.IsInside(DefaultRoot, full) || full.Replace('/', '\\').Split('\\').Any(ReservedName);
    }

    internal static void CheckSeparation(string jobs, string file)
    {
        string full = Path.GetFullPath(file);
        string? folder = Path.GetDirectoryName(full);
        if (folder == null || ReservedPath(full) || MediaEngine.IsInside(jobs, full) || MediaEngine.IsInside(folder, jobs))
            throw new IOException("A pasta da mídia e a pasta de trabalho não podem conter uma à outra. Escolha pastas separadas.");
    }

    private static string Absolute(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || path.Contains('/') || path.AsSpan(2).Contains(':') ||
            !Path.GetFullPath(path).Equals(path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha uma pasta local com caminho absoluto, sem atalhos, fluxos ou caminhos relativos.");
        return Path.TrimEndingDirectorySeparator(path);
    }

    private static DriveInfo Volume(string path)
    {
        var volume = new DriveInfo(Absolute(path)[..3]);
        if (volume.DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            !volume.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use uma unidade local NTFS disponível para a pasta de trabalho.");
        return volume;
    }

    internal static long FreeBytes(string path) => Volume(path).AvailableFreeSpace;

    private static void CheckVolume(string path, bool requireSpace)
    {
        var volume = Volume(path);
        // Um disco cheio precisa continuar acessível para recuperação.
        if (requireSpace)
            MediaEngine.EnsureSpace(volume.Name, volume.DriveFormat, volume.AvailableFreeSpace, MinimumSpace, 0);
    }

    private static bool CloudSegment(string name)
    {
        foreach (string provider in new[] { "OneDrive", "Dropbox", "Google Drive", "GoogleDrive", "Meu Drive", "My Drive" })
            if (name.Equals(provider, StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(provider + " ", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool Under(string path, string? root) => !string.IsNullOrWhiteSpace(root) &&
        Path.IsPathFullyQualified(root) && MediaEngine.IsInside(root, path);

    internal static void CheckLocation(string folder)
    {
        string path = Absolute(folder);
        string[] parts = path.Split('\\');
        if (ReservedPath(path) || parts.Any(p => p.ToUpperInvariant() is "$RECYCLE.BIN" or
            "SYSTEM VOLUME INFORMATION" or "$WINDOWS.~BT" or "$WINDOWS.~WS") ||
            new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86 }.Any(f => Under(path, Environment.GetFolderPath(f))))
            throw new IOException("Escolha uma pasta fora das áreas reservadas ao Windows e ao WinForge.");
        if (parts.Any(CloudSegment) ||
            Under(path, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolderOption.DoNotVerify)) ||
            new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" }
                .Any(key => Under(path, Environment.GetEnvironmentVariable(key))))
            throw new IOException("Escolha uma pasta local fora da Área de Trabalho e dos serviços de sincronização.");
    }

    private static void CheckSyncRoot(string folder)
    {
        // A consulta retorna sucesso somente sob uma raiz registrada no Cloud Files.
        // Abrange também provedores com nome de pasta personalizado.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) return;
        try
        {
            CheckCloudResult(CfGetSyncRootInfoByPath(folder, 0, out _, sizeof(long), out _));
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new IOException("A API Cloud Files está indisponível. Use a pasta padrão.", error);
        }
    }

    internal static void CheckCloudResult(int result)
    {
        if (result >= 0)
            throw new IOException("A pasta pertence a uma raiz de sincronização do Windows. Escolha outro local.");
        // HRESULT_FROM_WIN32(ERROR_NOT_A_CLOUD_FILE / ERROR_CLOUD_FILE_NOT_UNDER_SYNC_ROOT).
        // Uma falha desconhecida do provedor não confirma que a pasta é local.
        if (unchecked((uint)result) is not (0x80070178 or 0x80070186))
            throw new IOException($"Não foi possível verificar a sincronização desta pasta (0x{result:X8}). Use a pasta padrão ou teste outro volume NTFS.");
    }

    internal static void ValidateParent(string parent)
    {
        parent = Absolute(parent);
        CheckLocation(parent);
        CheckVolume(parent, requireSpace: true);
        using var lease = MediaPathLease.Folder(parent);
        CheckSyncRoot(parent);
    }

    internal static DirectorySecurity RootSecurity()
    {
        var acl = new DirectorySecurity();
        acl.SetSecurityDescriptorSddlForm("O:BAD:P(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)",
            AccessControlSections.Owner | AccessControlSections.Access);
        return acl;
    }

    internal static void RequireRootSecurity(DirectorySecurity security)
    {
        var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        var dacl = descriptor.DiscretionaryAcl;
        if (descriptor.Owner?.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) != true ||
            !security.AreAccessRulesProtected || dacl?.Count != 2 ||
            !(Pair(dacl[0], dacl[1]) || Pair(dacl[1], dacl[0])))
            throw new UnauthorizedAccessException("O proprietário ou as permissões da pasta de trabalho mudaram. Acesso bloqueado.");

        // O Windows pode reordenar ACEs explícitas de permissão pelo SID.
        static bool Pair(GenericAce administrators, GenericAce system) =>
            Allowed(administrators, WellKnownSidType.BuiltinAdministratorsSid) &&
            Allowed(system, WellKnownSidType.LocalSystemSid);

        static bool Allowed(GenericAce ace, WellKnownSidType sid) =>
            ace is CommonAce { AceType: AceType.AccessAllowed, IsCallback: false } rule &&
            rule.AceFlags == (AceFlags.ContainerInherit | AceFlags.ObjectInherit) &&
            rule.AccessMask == (int)FileSystemRights.FullControl && rule.SecurityIdentifier.IsWellKnown(sid);
    }

    internal static byte[] Proof(string path, ResidueIdentity identity)
    {
        // O hash mantém o marcador curto mesmo em caminhos Unicode longos. A autorização
        // vem da verificação da ACL e do proprietário, não do conhecimento do hash.
        string address = Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(path.ToUpperInvariant())));
        return Encoding.ASCII.GetBytes($"WinForge-Jobs/1 {address} {identity.Volume:X16} {identity.High:X16}{identity.Low:X16}");
    }

    private static byte[] ExpectedProof(string root)
    {
        var security = new DirectoryInfo(root).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        RequireRootSecurity(security);
        using var entry = new ResidueEntry(root);
        return Proof(root, entry.Identity);
    }

    internal static string Create(string parent)
    {
        MediaEngine.RequireAdmin();
        parent = Absolute(parent);
        ValidateParent(parent);
        using var lease = MediaPathLease.Folder(parent);
        CheckSyncRoot(parent);
        string path = Path.Combine(parent, Prefix + Guid.NewGuid().ToString("N"));
        var pinned = GCHandle.Alloc(RootSecurity().GetSecurityDescriptorBinaryForm(), GCHandleType.Pinned);
        try
        {
            var security = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(),
                Descriptor = pinned.AddrOfPinnedObject(), Inherit = 0 };
            if (!CreateDirectoryW(@"\\?\" + path, in security))
                throw new IOException($"Não foi possível reservar a pasta de trabalho. {path}",
                    new Win32Exception(Marshal.GetLastPInvokeError()));
        }
        finally { pinned.Free(); }

        // Se a criação foi interrompida, uma pasta sem comprovante não será adotada nem removida.
        using var root = MediaPathLease.Folder(path);
        byte[] proof = ExpectedProof(path);
        using (var marker = new FileStream(Path.Combine(path, Marker), FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 4096, FileOptions.WriteThrough))
        {
            marker.Write(proof);
            marker.Flush(true);
        }
        using var verified = Open(path, requireSpace: true);
        return path;
    }

    internal static MediaPathLease Open(string path, bool requireSpace)
    {
        path = Absolute(path);
        bool standard = MediaEngine.SamePath(path, DefaultRoot);
        if (!standard)
        {
            if (!ReservedName(Path.GetFileName(path)))
                throw new IOException("Pasta de trabalho desconhecida. Selecione uma pasta pelo WinForge.");
            CheckLocation(Path.GetDirectoryName(path)!);
        }
        CheckVolume(path, requireSpace);
        var lease = MediaPathLease.Folder(path);
        try
        {
            if (!standard)
            {
                CheckSyncRoot(path);
                byte[] expected = ExpectedProof(path);
                using var marker = new ResidueEntry(Path.Combine(path, Marker));
                if (!marker.ReadMarker().AsSpan().SequenceEqual(expected))
                    throw new IOException("A pasta de trabalho mudou de endereço ou de identidade física. Acesso bloqueado.");
            }
            return lease;
        }
        catch (Exception error)
        {
            lease.Dispose();
            throw new IOException($"Não foi possível confirmar a origem da pasta de trabalho. {path} • {error.Message}", error);
        }
    }
}
