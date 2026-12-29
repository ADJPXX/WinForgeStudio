using System.Text.Json;
using System.Xml;

namespace WinForge.Core;

/// <summary>Evidência de um atalho ou de um item fixado. Não comprova instalação nem autoriza remoção.</summary>
public sealed record StartEntry(string Name, string RelativePath, string? Identity = null);

internal static class StartInventory
{
    private const string Common = @"ProgramData\Microsoft\Windows\Start Menu";
    private const string Profile = @"Users\Default\AppData\Roaming\Microsoft\Windows\Start Menu";
    private const string Shell = @"Users\Default\AppData\Local\Microsoft\Windows\Shell\";
    private const int MaxEntries = 4096, MaxVisits = 16384, MaxLayoutBytes = 1024 * 1024;

    internal static IReadOnlyList<StartEntry> Read(string mount, List<string> warnings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var entries = new Dictionary<string, StartEntry>(StringComparer.OrdinalIgnoreCase);
        int visited = 0, skipped = 0;
        bool limited = false;
        var folders = new Queue<(string Path, int Depth)>();
        folders.Enqueue((Common, 0));
        folders.Enqueue((Profile, 0));
        while (!limited && folders.TryDequeue(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var directory = OfflineRegistry.VerifiedPath(mount, folder.Path);
                foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (++visited > MaxVisits || entries.Count >= MaxEntries)
                    {
                        limited = true;
                        break;
                    }
                    var relative = Path.Combine(folder.Path, item.Name);
                    if (item is DirectoryInfo)
                    {
                        // A pasta é verificada antes da enumeração, inclusive se for uma junção.
                        if (folder.Depth < 32) folders.Enqueue((relative, folder.Depth + 1));
                        else skipped++;
                    }
                    else if (IsShortcut(item.Name))
                    {
                        try
                        {
                            // Nunca abrir o conteúdo do atalho, resolver seu destino ou consultar a rede.
                            OfflineRegistry.VerifiedPath(mount, relative);
                            var name = Path.GetFileNameWithoutExtension(item.Name);
                            if (Valid(name)) entries.TryAdd(relative, new(name, relative));
                            else skipped++;
                        }
                        catch (Exception ex) when (AccessError(ex)) { skipped++; }
                    }
                }
            }
            catch (DirectoryNotFoundException ex) when (folder.Depth == 0)
            {
                System.Diagnostics.Trace.TraceInformation("Diretório opcional do Iniciar ausente. {0}", ex.Message);
            }
            catch (Exception ex) when (AccessError(ex)) { skipped++; }
        }
        if (skipped > 0)
            warnings.Add($"Menu Iniciar parcial. {skipped} entrada(s) inacessíveis, inválidas ou redirecionadas.");

        foreach (var relative in new[] { Shell + "LayoutModification.json", Shell + "LayoutModification.xml",
                     Shell + "DefaultLayouts.xml", @"Windows\WinForge\LayoutModification.json" })
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var file = OfflineRegistry.VerifiedPath(mount, relative);
                using var stream = File.OpenRead(file);
                if (stream.Length > MaxLayoutBytes) throw new InvalidDataException();
                var pins = relative.EndsWith(".xml", StringComparison.Ordinal)
                    ? XmlPins(stream, ct) : JsonPins(stream, ct);
                foreach (var pin in pins)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entries.Count >= MaxEntries)
                    {
                        limited = true;
                        break;
                    }
                    var target = pin.Target;
                    if (!Valid(target)) continue;
                    bool link = IsShortcut(target);
                    string name = Valid(pin.Label) ? pin.Label! : link
                        ? Path.GetFileNameWithoutExtension(target) : PackageName(target);
                    var key = link ? LinkKey(target) : "id:" + target;
                    entries.TryAdd(key, new(Valid(name) ? name : target, relative, target));
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                System.Diagnostics.Trace.TraceInformation("Layout opcional ausente. {0}", ex.Message);
            }
            catch (Exception ex) when (AccessError(ex) || ex is JsonException or XmlException or InvalidOperationException)
            {
                warnings.Add($"Menu Iniciar parcial. Layout inválido, inacessível ou maior que 1 MiB em {relative}.");
            }
        }
        if (limited) warnings.Add("Menu Iniciar parcial. Limite de entradas de inventário atingido.");
        ct.ThrowIfCancellationRequested();
        return entries.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool AccessError(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException;

    private static bool Valid(string? value) =>
        value is { Length: <= 1024 } && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    private static bool IsShortcut(string name) => name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".url", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".appref-ms", StringComparison.OrdinalIgnoreCase);

    private static string PackageName(string identity)
    {
        int publisher = identity.LastIndexOf('_');
        return publisher > 0 && identity.IndexOf('!') > publisher ? identity[..publisher] : identity;
    }

    // Só para comparação textual com os atalhos encontrados na imagem. Nunca expandir variáveis do host.
    private static string LinkKey(string target) => target.Replace('/', '\\')
        .Replace("%ALLUSERSPROFILE%", "ProgramData", StringComparison.OrdinalIgnoreCase)
        .Replace("%PROGRAMDATA%", "ProgramData", StringComparison.OrdinalIgnoreCase)
        .Replace("%APPDATA%", @"Users\Default\AppData\Roaming", StringComparison.OrdinalIgnoreCase);

    private readonly record struct Pin(string Target, string? Label = null);

    private static IEnumerable<Pin> JsonPins(Stream stream, CancellationToken ct)
    {
        static string? Text(JsonElement item, string key) =>
            item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;

        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 16 });
        foreach (var group in doc.RootElement.EnumerateObject())
        {
            ct.ThrowIfCancellationRequested();
            if (group.Name is not ("pinnedList" or "primaryOEMPins" or "secondaryOEMPins" or "firstRunOEMPins"))
                continue;
            foreach (var item in group.Value.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                if (item.ValueKind != JsonValueKind.Object) continue;
                // Links da Web diferentes podem compartilhar o AppUserModelID do navegador.
                var tile = item.TryGetProperty("secondaryTile", out var nested)
                    && nested.ValueKind == JsonValueKind.Object ? nested : item;
                var target = Text(tile, "tileId") ?? Text(tile, "packagedAppId")
                    ?? Text(tile, "desktopAppId") ?? Text(tile, "desktopAppLink");
                if (target != null) yield return new(target, Text(tile, "displayName"));
            }
        }
    }

    private static IEnumerable<Pin> XmlPins(Stream stream, CancellationToken ct)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxLayoutBytes
        });
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.Depth > 48) throw new InvalidDataException();
            if (reader.NodeType != XmlNodeType.Element
                || reader.NamespaceURI != "http://schemas.microsoft.com/Start/2014/StartLayout") continue;
            string? target = reader.LocalName switch
            {
                "Tile" => reader.GetAttribute("AppUserModelID"),
                "DesktopApplicationTile" => reader.GetAttribute("DesktopApplicationID")
                    ?? reader.GetAttribute("DesktopApplicationLinkPath"),
                _ => null
            };
            if (target != null) yield return new(target);
        }
    }
}
