using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

/// <summary>Nunca recebe a raiz de Registro de um perfil. Somente chaves temporárias criadas pelo motor.</summary>
public sealed class OfflineRegistry
{
    private readonly IHiveAccess access;
    private readonly IProgress<MediaProgress> progress;

    public OfflineRegistry(MediaEngine engine, IProgress<MediaProgress> progress)
        : this(new WindowsHiveAccess(engine), progress) { }

    internal OfflineRegistry(IHiveAccess access, IProgress<MediaProgress> progress)
    {
        this.access = access;
        this.progress = progress;
    }

    public static string HiveFile(Hive hive) => hive switch
    {
        Hive.System => @"Windows\System32\config\SYSTEM",
        Hive.Software => @"Windows\System32\config\SOFTWARE",
        Hive.Default => @"Windows\System32\config\DEFAULT",
        Hive.User => @"Users\Default\NTUSER.DAT",
        _ => throw new ArgumentOutOfRangeException(nameof(hive))
    };

    public static string ResolveKey(Edit edit, int controlSet)
    {
        if (string.IsNullOrWhiteSpace(edit.Key) || edit.Key.Contains('/') ||
            edit.Key.Split('\\').Any(p => p is "" or ".." or "." || p.Contains(':') || p.Any(char.IsControl)) ||
            edit.Name.Any(char.IsControl) || !edit.ValidData)
            throw new InvalidDataException("Operação de Registro inválida.");
        const string alias = @"CurrentControlSet\";
        if (edit.Hive != Hive.System || !edit.Key.StartsWith(alias, StringComparison.OrdinalIgnoreCase)) return edit.Key;
        if (controlSet is < 1 or > 999) throw new InvalidDataException("Conjunto de controle ausente ou inválido.");
        return $@"ControlSet{controlSet:000}\{edit.Key[alias.Length..]}";
    }

    public static string[] LoadArgs(string token, string path) =>
        ["load", Root(token), Path.GetFullPath(path)];
    public static string[] UnloadArgs(string token) => ["unload", Root(token)];
    internal static string Root(string token) => Regex.IsMatch(token, @"\A[0-9a-f]{32}\z") ?
        @"HKLM\WinForge_" + token : throw new ArgumentException("Identificador inválido.");

    internal static string VerifiedPath(string mount, string relative)
    {
        var parts = relative.Split('\\');
        if (parts.Any(part => part is "" or ".." or "." || part.EndsWith('.') || part.EndsWith(' ')
            || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("Caminho inválido dentro da imagem.");
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mount));
        RejectLink(current);
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            // A cópia do instalador do OneDrive pode não existir nesta arquitetura.
            try { WimPath.CheckEntry(current); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return current;
    }

    internal static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Link ou ponto de nova análise não permitido. {path}");
    }

    internal async Task RecoverAsync(string workspace)
    {
        workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        using var lease = WimMountManager.Acquire(workspace);
        await OfflineRegistrySession.RecoverAsync(workspace, access, progress).ConfigureAwait(false);
    }

    internal async Task ApplyAsync(string mount, IEnumerable<Edit> edits, bool oneDrive, CancellationToken ct)
    {
        foreach (var group in edits.GroupBy(e => e.Hive))
        {
            var session = await OfflineRegistrySession.OpenAsync(mount, group.Key, access, progress, ct)
                .ConfigureAwait(false);
            Exception? failure = null;
            try
            {
                foreach (var edit in group)
                {
                    ct.ThrowIfCancellationRequested();
                    session.Write(edit);
                }
            }
            catch (Exception error)
            {
                failure = error;
                throw;
            }
            finally
            {
                await session.ClosePreservingAsync(failure).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
        }
        if (!oneDrive) return;
        foreach (var folder in new[] { "System32", "SysWOW64" })
        {
            ct.ThrowIfCancellationRequested();
            var path = VerifiedPath(mount, $@"Windows\{folder}\OneDriveSetup.exe");
            if (File.Exists(path))
            {
                progress.Report(new("OneDrive", $"Removendo {folder}\\OneDriveSetup.exe da imagem."));
                try
                {
                    await Failure.RetrySharingAsync(() =>
                    {
                        ct.ThrowIfCancellationRequested();
                        var attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                        File.Delete(path);
                    }).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException ex)
                {
                    throw new IOException($"O Windows negou a remoção de {folder}\\OneDriveSetup.exe da imagem. " +
                        "A geração foi interrompida para evitar uma remoção incompleta do OneDrive. " + ex.Message, ex);
                }
                progress.Report(new("OneDrive", $"Instalador removido de {folder}."));
            }
        }
    }
}

// Nenhuma RegistryKey atravessa uma espera assíncrona ou o retorno de uma operação.
internal interface IHiveAccess
{
    Task ExecuteAsync(string[] args, CancellationToken ct);
    bool IsLoaded(string token);
    int ReadControlSet(string token);
    void Write(string token, string relative, Edit edit);
    Task DelayAsync(int milliseconds) => Task.Delay(milliseconds);
    Task ReleaseHandlesAsync() => OfflineRegistrySession.ReleaseHandlesAsync();
}

internal sealed class WindowsHiveAccess(MediaEngine engine) : IHiveAccess
{
    public async Task ExecuteAsync(string[] args, CancellationToken ct)
    {
        bool load = args[0] == "load";
        string stage = load ? "Carregando Registro • " + Path.GetFileName(args[2]) : "Liberando Registro";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await engine.RunAsync("reg.exe", args, stage, ct).ConfigureAwait(false);
                return;
            }
            // Após o DISM, a liberação dos arquivos da hive pode levar alguns instantes.
            // Nunca tentar uma segunda carga se o identificador já apareceu no Registro.
            catch (InvalidOperationException ex) when (load && attempt < 3 && !Failure.HasUnconfirmedProcess(ex)
                && !IsLoaded(args[1].Split('_')[1]))
            {
                await Task.Delay(250 << attempt, ct).ConfigureAwait(false);
            }
        }
    }

    public bool IsLoaded(string token)
    {
        // Consulta a raiz, inclusive quando a ACL da hive restringe a leitura de seu conteúdo.
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return machine.GetSubKeyNames().Contains(OfflineRegistry.Root(token)[5..], StringComparer.OrdinalIgnoreCase);
    }

    public int ReadControlSet(string token)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var select = machine.OpenSubKey(OfflineRegistry.Root(token)[5..] + @"\Select");
        return select?.GetValue("Default") as int? ?? select?.GetValue("Current") as int? ?? 0;
    }

    public void Write(string token, string relative, Edit edit)
    {
        var type = edit.DataType switch
        {
            RegistryType.DWORD => RegistryValueKind.DWord,
            RegistryType.QWORD => RegistryValueKind.QWord,
            RegistryType.String => RegistryValueKind.String,
            RegistryType.ExpandString => RegistryValueKind.ExpandString,
            RegistryType.Binary => RegistryValueKind.Binary,
            _ => throw new InvalidDataException("Tipo de valor inválido.")
        };
        bool service = relative.Contains(@"\Services\", StringComparison.OrdinalIgnoreCase)
                       && edit.Hive == Hive.System && edit.Name == "Start";
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        // Só abra uma raiz existente. CreateSubKey em HKLM poderia criar uma chave no host.
        using var hive = machine.OpenSubKey(OfflineRegistry.Root(token)[5..], true)
            ?? throw new IOException("A hive não foi carregada.");
        using var sub = service ? hive.OpenSubKey(relative, true) : hive.CreateSubKey(relative);
        if (sub == null) throw new InvalidDataException($"Serviço ausente nesta edição. Desmarque {relative}.");
        sub.SetValue(edit.Name, edit.Value, type);
    }
}
