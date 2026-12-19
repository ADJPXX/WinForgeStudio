using System.Xml;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

internal sealed class AppxQueryException(string message) : InvalidOperationException(message);

/// <summary>Apps contém apenas as identidades retornadas pelo DISM na edição montada.
/// Arquivos encontrados separadamente não dão autorização para remover um pacote.</summary>
public sealed record ImageAppInventory(IReadOnlyList<Component> Apps,
    IReadOnlyList<string> OneDriveInstallers, string? Warning = null)
{
    public IReadOnlyList<string> StagedApps { get; init; } = [];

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
        return Read(mount, listing, ct);
    }

    internal static ImageAppInventory Read(string mount, string listing, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (apps, warning) = DismFormat.ProvisionedApps(listing);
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

        List<string> staged = [];
        try
        {
            FindManifests(mount, apps, staged, warnings, ct);
        }
        catch (DirectoryNotFoundException) { /* A edição pode não conter WindowsApps. */ }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Não foi possível consultar a pasta WindowsApps da imagem. {ex.Message}");
        }
        ct.ThrowIfCancellationRequested();
        return new(apps, installers, warnings.Count == 0 ? null : string.Join(" ", warnings))
        {
            StagedApps = staged
        };
    }

    private static void FindManifests(string mount, Component[] apps, List<string> staged,
        List<string> warnings, CancellationToken ct)
    {
        const string relative = @"Program Files\WindowsApps";
        var root = OfflineRegistry.VerifiedPath(mount, relative);
        var candidates = Catalog.Packages.Where(p => p.Kind == "Appx").Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps) candidates.Remove(app.Name.Split('_', 2)[0]);
        if (candidates.Count == 0) return;

        // Uma única passagem no primeiro nível. Ignorar pacotes de recursos, pastas fora do
        // catálogo e identidades já provisionadas, sem alterar ACLs ou seguir pontos de junção.
        int skipped = 0;
        foreach (string folder in Directory.EnumerateDirectories(root))
        {
            ct.ThrowIfCancellationRequested();
            string id = Path.GetFileName(folder);
            int separator = id.IndexOf('_');
            if (separator < 1 || !candidates.Contains(id[..separator]) || !DismCommands.IsAppxId(id)) continue;
            string[] parts = id.Split('_');
            if (parts[3].Length != 0) continue;
            try
            {
                var file = OfflineRegistry.VerifiedPath(mount, $@"{relative}\{id}\AppxManifest.xml");
                if (!MatchesManifest(file, parts, ct)) continue;
                staged.Add(id);
                candidates.Remove(parts[0]);
                if (candidates.Count == 0) break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
            {
                skipped++;
            }
        }
        if (skipped != 0) warnings.Add($"Não foi possível verificar {skipped} manifesto(s) em WindowsApps.");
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
        bool identity = false, application = false, inApplications = false;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.Depth == 1 && reader.NodeType is XmlNodeType.Element or XmlNodeType.EndElement)
                inApplications = reader.NodeType == XmlNodeType.Element && reader.NamespaceURI == ns &&
                    reader.LocalName == "Applications" && !reader.IsEmptyElement;
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != ns) continue;
            if (reader.Depth == 1 && reader.LocalName == "Identity")
            {
                if (identity || !parts[0].Equals(reader.GetAttribute("Name"), StringComparison.OrdinalIgnoreCase)
                    || parts[1] != reader.GetAttribute("Version")
                    || !parts[2].Equals(reader.GetAttribute("ProcessorArchitecture") ?? "neutral", StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrEmpty(reader.GetAttribute("ResourceId"))) return false;
                identity = true;
            }
            if (inApplications && reader.Depth == 2 && reader.LocalName == "Application" &&
                !string.IsNullOrWhiteSpace(reader.GetAttribute("Id"))) application = true;
        }
        return identity && application;
    }
}
