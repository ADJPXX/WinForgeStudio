using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WinForge.Core;

public sealed partial class MediaEngine
{
    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NewDirectory(string directory, IntPtr securityAttributes);

    internal static void CreateExclusiveDirectory(string path)
    {
        if (!NewDirectory(path, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Não foi possível reservar {path}.");
    }

    internal static void DeleteEmptyDirectory(string directory)
    {
        try
        {
            RejectLink(directory);
            // Uma pasta de montagem jamais pode ser apagada de forma recursiva.
            Directory.Delete(directory, recursive: false);
        }
        catch (DirectoryNotFoundException) { }
        catch (FileNotFoundException) { }
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    internal static MountedWim? FindOwned(IReadOnlyList<MountedWim> all, string mount, string image, int index)
    {
        var match = all.SingleOrDefault(row => SamePath(row.Mount, mount));
        if (match is not null && (!SamePath(match.Image, image) || match.Index != index))
            throw new InvalidDataException($"Uma montagem diferente está usando {mount}. Nenhuma alteração foi feita.");
        return match;
    }

    internal static bool NeedsMountServer(string[] args) =>
        args is ["/Mount-Image" or "/Remount-Image", ..];

    // Não compartilhar um escopo entre imagens ou com o inventário e as demais
    // ferramentas. A recuperação no catch do gerente usa o mesmo escopo da montagem.
    private async Task WithMountProcessesAsync(Func<WimMountManager, Task> operation)
    {
        var lifetime = new MountProcessLifetime();
        Task<string> Run(string stage, CancellationToken token, params string[] args) =>
            NeedsMountServer(args)
                ? ExecuteAsync(Path.Combine(Environment.SystemDirectory, "dism.exe"), ["/English", .. args],
                    stage, token, mountLifetime: lifetime)
                : DismAsync(stage, token, args);

        Exception? primary = null;
        try
        {
            var manager = new WimMountManager(Run, message => Report("Montagens", message));
            await operation(manager).ConfigureAwait(false);
        }
        catch (Exception error) { primary = error; throw; }
        finally
        {
            try { await lifetime.DisposeAsync().ConfigureAwait(false); }
            catch (Exception release) when (primary != null)
            {
                throw new AggregateException("Falha na montagem e no encerramento dos auxiliares do DISM.", primary, release);
            }
        }
    }

    /// <summary>O callback deve aguardar todo o trabalho e fechar seus arquivos antes de retornar.</summary>
    public async Task MountAsync(string image, int index, string mountDir, bool commit,
        Func<string, CancellationToken, Task> work, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RequireAdmin();
        ArgumentNullException.ThrowIfNull(work);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(index);
        image = ExistingFile(image, ".wim");
        mountDir = Normalize(mountDir);
        string root = Path.GetDirectoryName(mountDir) ?? throw new ArgumentException("Pasta de montagem inválida.");
        if (!Paths.Equals(new DriveInfo(Path.GetPathRoot(root)!).DriveFormat, "NTFS"))
            throw new IOException("Use um volume NTFS local para a montagem DISM.");
        CheckSpace(root, Math.Max(4 * GiB, new FileInfo(image).Length + GiB));
        if (commit) CheckSpace(image, GiB);
        await WithMountProcessesAsync(manager => manager.MountAsync(new(image, index, mountDir), commit,
            (path, token) => RunMountedWorkAsync(path, work, token), ct)).ConfigureAwait(false);
    }

    /// <summary>A sessão deve liberar primeiro todas as hives da área de trabalho.</summary>
    public Task RecoverAsync(string workspace, CancellationToken ct) => RecoverAsync(workspace, ct, true);

    internal Task RecoverAsync(string workspace, CancellationToken ct, bool allowGlobalCleanup)
    {
        ct.ThrowIfCancellationRequested();
        RequireAdmin();
        return WithMountProcessesAsync(manager => manager.RecoverAsync(Normalize(workspace), ct, allowGlobalCleanup));
    }
}
