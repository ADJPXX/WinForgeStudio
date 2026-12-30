using System.Text.RegularExpressions;
using System.Xml;

namespace WinForge.Core;

internal sealed class AppxQueryException(string message, int exitCode = -1) : DismFailure(message, exitCode);

/// <summary>Apps contém apenas as identidades retornadas pelo DISM na edição montada.
/// Arquivos encontrados separadamente não dão autorização para remover um pacote.</summary>
public sealed record ImageAppInventory(IReadOnlyList<Component> Apps,
    IReadOnlyList<string> OneDriveInstallers, string? Warning = null)
{
    // Um aviso do inventário Win32 ou do Iniciar não invalida a listagem Appx.
    // Sem origem identificada, não inferir ausência a partir de uma leitura parcial.
    public bool AppxIncomplete { get; init; } = Warning != null;
    public bool StagedIncomplete { get; init; } = Warning != null;

    public IReadOnlyList<string> StagedApps { get; init; } = [];
    public IReadOnlyList<string> SystemApps { get; init; } = [];
    public IReadOnlyList<DesktopApp> DesktopApps { get; init; } = [];
    public IReadOnlyList<StartEntry> StartEntries { get; init; } = [];

    // Somente na inspeção descartável. Um código de saída do DISM não impede examinar
    // arquivos. Cancelamentos, falhas de processos e erros de montagem continuam fatais.
    internal static async Task<ImageAppInventory> InspectAsync(string mount,
        Func<CancellationToken, Task<string>> query, CancellationToken ct)
    {
        string listing;
        try { listing = await query(ct).ConfigureAwait(false); }
        catch (AppxQueryException ex)
        {
            var files = Read(mount, "", ct);
            return files with { Warning = ex.Message + " " + files.Warning };
        }
        return Read(mount, listing, ct, requireComplete: true);
    }

    internal static ImageAppInventory Read(string mount, string listing, CancellationToken ct, bool requireComplete = false)
    {
        ct.ThrowIfCancellationRequested();
        // Conservar os itens reconhecidos, mas sinalizar se a consulta real foi truncada.
        var (apps, warning) = DismFormat.ProvisionedApps(listing, requireComplete);
        var warnings = new List<string>();
        if (warning != null) warnings.Add(warning);
        List<string> installers = [];
        foreach (var folder in new[] { "System32", "SysWOW64" })
        {
            ct.ThrowIfCancellationRequested();
            string relative = $@"Windows\{folder}\OneDriveSetup.exe";
            try
            {
                if (File.Exists(OfflineRegistry.VerifiedPath(mount, relative))) installers.Add(relative);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Não foi possível verificar {relative}. {ex.Message}");
            }
        }

        var manifests = ReadManifests(mount, apps, warnings, ct);
        var desktop = DesktopInventory.Read(mount, warnings, ct);
        var start = StartInventory.Read(mount, warnings, ct);
        ct.ThrowIfCancellationRequested();
        return manifests with
        {
            AppxIncomplete = warning != null,
            OneDriveInstallers = installers,
            Warning = warnings.Count == 0 ? null : string.Join(" ", warnings),
            DesktopApps = desktop,
            StartEntries = start
        };
    }

    internal static ImageAppInventory ReadManifests(string mount, IReadOnlyList<Component> apps,
        List<string> warnings, CancellationToken ct)
    {
        // Um bundle neutro pode ter arquivos por arquitetura. Deduplicar por família e publicador.
        var seen = apps.Select(a => Family(a.Name.Split('_'))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var system = FindManifests(mount, true, seen, warnings, ct);
        int before = warnings.Count;
        var staged = FindManifests(mount, false, seen, warnings, ct);
        return new(apps, []) { StagedApps = staged, SystemApps = system, StagedIncomplete = warnings.Count != before };
    }

    private static readonly Regex SystemFolder = new(
        @"\A[A-Za-z0-9][A-Za-z0-9.-]{2,49}(?:_[A-Za-z0-9]{13})?\z", RegexOptions.CultureInvariant);

    private static string Family(string[] parts) =>
        parts.Length == 1 ? parts[0] : $"{parts[0]}_{parts[^1]}";

    private static List<string> FindManifests(string mount, bool system, HashSet<string> seen,
        List<string> warnings, CancellationToken ct)
    {
        string relative = system ? @"Windows\SystemApps" : @"Program Files\WindowsApps";
        List<string> detected = [];
        int skipped = 0;
        try
        {
            ct.ThrowIfCancellationRequested();
            var root = OfflineRegistry.VerifiedPath(mount, relative);
            // Só consultar o primeiro nível. O catálogo enriquece o resultado na UI,
            // mas nunca limita quais identidades uma imagem personalizada pode conter.
            foreach (string folder in Directory.EnumerateDirectories(root))
            {
                ct.ThrowIfCancellationRequested();
                string id = Path.GetFileName(folder);
                if (!(system && SystemFolder.IsMatch(id)) && !DismCommands.IsAppxId(id)) continue;
                string[] parts = id.Split('_');
                if (parts.Length == 5 && parts[3].Length != 0) continue;
                if (system && parts[0].Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase))
                    parts[0] = "Microsoft.Windows.ShellExperienceHost";
                string family = Family(parts);
                if (seen.Contains(family) || seen.Contains(parts[0]) ||
                    (parts.Length == 1 && seen.Any(f => f.StartsWith(family + "_", StringComparison.OrdinalIgnoreCase))))
                    continue;
                try
                {
                    var file = OfflineRegistry.VerifiedPath(mount, $@"{relative}\{id}\AppxManifest.xml");
                    if (!MatchesManifest(file, parts, ct)) continue;
                    detected.Add(id);
                    seen.Add(family);
                }
                catch (FileNotFoundException ex) when (system)
                {
                    System.Diagnostics.Trace.TraceInformation("Pasta de sistema sem manifesto. {0}", ex.Message);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
                {
                    skipped++;
                }
            }
        }
        catch (DirectoryNotFoundException ex)
        {
            System.Diagnostics.Trace.TraceInformation("Pasta de aplicativos ausente na edição. {0}", ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Não foi possível consultar a pasta {relative} da imagem. {ex.Message}");
        }
        if (skipped != 0) warnings.Add($"Não foi possível verificar {skipped} manifesto(s) em {relative}.");
        return detected;
    }

    private static bool MatchesIdentity(XmlReader reader, string[] parts)
    {
        if (!parts[0].Equals(reader.GetAttribute("Name"), StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(reader.GetAttribute("ResourceId"))) return false;
        string? version = reader.GetAttribute("Version");
        string architecture = reader.GetAttribute("ProcessorArchitecture") ?? "neutral";
        if (parts.Length == 5)
            return parts[1] == version && parts[2].Equals(architecture, StringComparison.OrdinalIgnoreCase);

        // SystemApps normalmente usa somente Nome_Publicador, sem versão na pasta.
        return Version.TryParse(version, out var v) && v.Revision >= 0 &&
            v.Major <= ushort.MaxValue && v.Minor <= ushort.MaxValue &&
            v.Build <= ushort.MaxValue && v.Revision <= ushort.MaxValue &&
            architecture.ToLowerInvariant() is "x86" or "x64" or "arm" or "arm64" or "x86a64" or "neutral";
    }

    private static bool MatchesManifest(string file, string[] parts, CancellationToken ct)
    {
        using var input = File.OpenRead(file);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1024 * 1024
        });
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "Package") return false;
        string ns = reader.NamespaceURI;
        if (ns is not ("http://schemas.microsoft.com/appx/manifest/foundation/windows10"
            or "http://schemas.microsoft.com/appx/2010/manifest" or "http://schemas.microsoft.com/appx/2013/manifest"))
            return false;
        bool identity = false, application = false, inApplications = false, inProperties = false;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.Depth == 1 && reader.NodeType is XmlNodeType.Element or XmlNodeType.EndElement)
            {
                bool opening = reader.NodeType == XmlNodeType.Element && reader.NamespaceURI == ns && !reader.IsEmptyElement;
                inApplications = opening && reader.LocalName == "Applications";
                inProperties = opening && reader.LocalName == "Properties";
            }
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != ns) continue;
            if (inProperties && reader.Depth == 2 && reader.LocalName is ("Framework" or "ResourcePackage") &&
                reader.ReadString().Trim().ToLowerInvariant() is ("true" or "1")) return false;
            if (reader.Depth == 1 && reader.LocalName == "Identity")
            {
                if (identity || !MatchesIdentity(reader, parts)) return false;
                identity = true;
            }
            if (inApplications && reader.Depth == 2 && reader.LocalName == "Application" &&
                !string.IsNullOrWhiteSpace(reader.GetAttribute("Id"))) application = true;
        }
        return identity && application;
    }
}
