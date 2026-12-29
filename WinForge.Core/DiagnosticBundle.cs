using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

/// <summary>Coleta local e voluntária. Nunca serializa um perfil completo ou uma linha livre do Windows.</summary>
public static partial class DiagnosticBundle
{
    internal const string CurrentFormat = "WinForge.Diagnostics/1";
    private const int TailBytes = 512 * 1024;
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };
    private static readonly string[] Topics =
    [
        "Falha", "Error", "Erro", "Exception", "Aviso", "Warning", "Cancelado", "Cancelando", "concluído",
        "Iniciando", "Acesso negado", "access is denied", "arquivo em uso", "pasta não está vazia",
        "Needs Remount", "Remount-Image", "Unmount-Image", "Mount-Image", "Cleanup-Wim", "Cleanup-Mountpoints",
        "Get-MountedImageInfo", "DISM", "Recuperação", "Registro offline", "reg unload", "resíduos", "Projeto",
        "Abrir imagem", "Leitura do perfil", "Inventário", "OneDrive", "Appx", "WinRE", "autounattend",
        "Gerar ISO", "IMAPI2", "AddTree", "CreateResultImage", "Oscdimg", "UdfVerifier", "Stream", "SHA-256"
    ];

    [GeneratedRegex(@"^(?:[0-9]{4}-[0-9]{2}-[0-9]{2} )?[0-9]{2}:[0-9]{2}:[0-9]{2}(?:[.,][0-9]{3})?", RegexOptions.CultureInvariant)]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"\b0[xX][89a-fA-F][a-fA-F0-9]{7}\b|\b(?:100|[0-9]{1,2})%|\b[0-9]{1,6}(?:[.,][0-9]{1,3})? (?:ms|s)\b",
        RegexOptions.CultureInvariant)]
    private static partial Regex Metrics();

    [GeneratedRegex(@"(?:password|passphrase|passwd|senha|secret|segredo|token|authorization|bearer|api[-_]?key|credential|credencial|arguments?|(?:^|\W)(?:key|pwd|pass|sig)\s*[:=]|/p[:=])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveLine();

    // O log pode conter argumentos de terceiros e XML em várias linhas. Só emitir tokens conhecidos,
    // tempos e códigos técnicos, mesmo para mensagens de versões antigas do WinForge.
    private static string Project(string line)
    {
        if (SensitiveLine().IsMatch(line)) return "[linha com dados sensíveis omitida]";
        var time = Timestamp().Match(line).Value;
        var topics = Topics.Where(t => line.Contains(t, StringComparison.OrdinalIgnoreCase));
        var metrics = Metrics().Matches(line).Take(6).Select(m => m.Value);
        return time + "    " + string.Join(" • ", topics.Concat(metrics).DefaultIfEmpty("[texto livre omitido]"));
    }

    private static bool FailureLine(string line) =>
        line.Contains("falha", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("erro", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("exception", StringComparison.OrdinalIgnoreCase);

    private static object Profile(StudioProfile profile)
    {
        var o = profile.Setup;
        return new
        {
            Format = CurrentFormat, profile.Version,
            Editions = profile.Image?.Retained.Length,
            Build = Version.TryParse(profile.Image?.Primary.Version, out var version) ? version.ToString() : null,
            Tweaks = Catalog.Tweaks.Where(t => profile.Tweaks.ContainsKey(t.Id)).ToDictionary(t => t.Id, t => profile.Tweaks[t.Id]),
            StartPins = profile.StartPins == null ? null :
                Catalog.PinOptions.Where(p => profile.StartPins.Contains(p.Id)).Select(p => p.Id),
            FirstSignInApps = AppExclusions.Options.Where(p => profile.FirstSignInApps.Contains(p.Id)).Select(p => p.Id),
            OtherFamilies = profile.FirstSignInFamilies.Count,
            Components = profile.Components.Select(c => new
            {
                Kind = c.Kind is "Appx" or "Package" or "Capability" or "Feature" ? c.Kind : "outro",
                c.Enable
            }),
            Apps = profile.Apps.Select(app => Provision.Catalog.SingleOrDefault(c => c.Source == app.Source)?.Name ?? "local"),
            Drivers = profile.Drivers.Select(d => new { d.Boot, d.Install }),
            Updates = profile.Updates.Count, FeatureSource = profile.FeatureSource != null,
            profile.SplitWim, profile.NoPrompt, profile.Esd, Writer = profile.Iso.Writer.ToString(),
            Setup = new
            {
                o.BypassTPMCheck, o.BypassSecureBootCheck, o.BypassRAMCheck, o.BypassCPUCheck,
                o.BypassNRO, o.HideOnlineAccount, o.HideNetwork, o.HidePrivacy, o.AcceptEula,
                o.AutoLogon, LocalAccount = o.UserName.Length > 0, o.Partition,
                LanguageSelected = o.Language.Length > 0, LayoutSelected = o.Keyboard.Length > 0,
                RegionSelected = o.Locale.Length > 0, TimeZoneSelected = o.TimeZone.Length > 0,
                o.SetupComplete, o.ShowProgress, o.CleanupInstallers
            }
        };
    }

    public static Task ExportAsync(string destination, StudioProfile profile, IReadOnlyList<string> sessionLines,
        string? currentLog, string logsFolder, IDiagnosticSession? session, CancellationToken ct) =>
        ExportCoreAsync(destination, profile, sessionLines, currentLog, logsFolder, session,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Logs\DISM\dism.log"), ct);

    internal static async Task ExportCoreAsync(string destination, StudioProfile profile, IReadOnlyList<string> sessionLines,
        string? currentLog, string logsFolder, IDiagnosticSession? session, string dismLog, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(destination);
        UserFiles.ValidatePath(path);
        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase) || Path.Exists(path))
            throw new IOException("Escolha um novo arquivo .zip. Nenhum diagnóstico existente será substituído.");
        using var parent = MediaPathLease.Parent(path);
        var notes = new List<string>
        {
            $"WinForge • {DateTimeOffset.UtcNow:O} • .NET {Environment.Version} • Windows {Environment.OSVersion.Version}",
            "Sessão em memória e trechos recentes do disco. Texto livre substituído por eventos e códigos técnicos.",
            "WinForge.json é um resumo para diagnóstico. Não serve para importar escolhas.",
            "Diários e resíduos sem caminhos. A coleta não consulta nem repara montagens pelo DISM."
        };
        DiagnosticInventory inventory;
        try
        {
            inventory = session == null ? new([], [], ["Inventário de trabalhos indisponível."]) :
                await session.ReadDiagnosticInventoryAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !Failure.HasUnconfirmedProcess(ex))
        {
            inventory = new([], [], [$"Não foi possível listar as sessões (0x{ex.HResult:X8})."]);
        }
        notes.AddRange(inventory.Warnings);
        await UserFiles.ReplaceAsync(path, async (stream, token) =>
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            void Add(string name, string text)
            {
                token.ThrowIfCancellationRequested();
                using var output = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
                output.Write(text);
            }
            void Lines(string name, IEnumerable<string> lines)
            {
                using var output = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
                foreach (var line in lines)
                {
                    token.ThrowIfCancellationRequested();
                    output.WriteLine(Project(line));
                }
            }
            Add("WinForge.json", JsonSerializer.Serialize(Profile(profile), Format));
            Add("active_mounts.json", JsonSerializer.Serialize(inventory.Mounts, Format));
            Add("residuos.json", JsonSerializer.Serialize(inventory.Residues, Format));
            Lines("sessao.log", sessionLines);
            if (currentLog != null)
                Lines("sessao-disco.log", await Tail(currentLog, "Log persistido", 8 * 1024 * 1024, notes, token).ConfigureAwait(false));
            else notes.Add("Log persistido indisponível. Consulte sessao.log.");
            var errors = new List<string>();
            try
            {
                using var logRoot = MediaPathLease.Folder(logsFolder);
                var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var candidate in Directory.EnumerateFiles(logsFolder, "WinForge-*.log"))
                {
                    token.ThrowIfCancellationRequested();
                    if (string.Equals(candidate, currentLog, StringComparison.OrdinalIgnoreCase)) continue;
                    files.Add(candidate);
                    if (files.Count > 8) files.Remove(files.Min!);
                }
                int number = 0;
                foreach (var file in files.Reverse())
                {
                    var last = await Tail(file, $"Histórico {++number}", TailBytes, notes, token).ConfigureAwait(false);
                    errors.AddRange(last.Where(FailureLine).TakeLast(25).Select(line => $"Sessão anterior {number} • {Project(line)}"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                notes.Add($"Histórico indisponível (0x{ex.HResult:X8}).");
            }
            Add("erros-recentes.log", string.Join(Environment.NewLine, errors));
            var dism = await Tail(dismLog, "Log do DISM", TailBytes, notes, token).ConfigureAwait(false);
            Lines("dism-tail.log", dism.TakeLast(1000));
            notes.Add("DISM limitado às últimas 1.000 linhas. Histórico de até oito sessões anteriores, 25 erros por sessão.");
            Add("resumo.txt", string.Join(Environment.NewLine, notes));
        }, ct, overwrite: false).ConfigureAwait(false);
    }

    private static async Task<string[]> Tail(string file, string name, int limit, List<string> notes, CancellationToken token)
    {
        try
        {
            using var lease = MediaPathLease.Parent(file);
            MediaPathLease.CheckEntry(file, File.GetAttributes(file));
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            MediaPathLease.VerifyHandle(input.SafeFileHandle, file);
            long size = input.Length;
            int length = (int)Math.Min(size, limit);
            var buffer = new byte[length];
            input.Position = size - length;
            await input.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
            bool wide = length >= 4 && (buffer[0] == 255 && buffer[1] == 254 || buffer[1] == 0 && buffer[3] == 0);
            string data = (wide ? Encoding.Unicode : Encoding.UTF8).GetString(buffer);
            if (size > limit)
            {
                notes.Add($"{name} limitado aos últimos {limit:N0} bytes.");
                int offset = data.IndexOf('\n');
                data = offset < 0 ? "" : data[(offset + 1)..];
            }
            return data.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            notes.Add($"{name} indisponível (0x{ex.HResult:X8}).");
            return [];
        }
    }
}
