using System.Text.Json;
using System.Text.Json.Serialization;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

public record AppReference(string Source, string Sha256, string Arguments);
public record ComponentChange(string Kind, string Name, bool Enable);
public record DriverFolder(string Path, bool Boot, bool Install);
public sealed partial class StudioProfile
{
    private const int MaxBytes = 4_000_000;
    public int Version { get; init; } = 2;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProfileImage? Image { get; init; }
    public Dictionary<string, int> Tweaks { get; init; } = new();
    public List<ComponentChange> Components { get; init; } = [];
    public SetupOptions Setup { get; init; } = new();
    public List<AppReference> Apps { get; init; } = [];
    public List<DriverFolder> Drivers { get; init; } = [];
    public List<string> Updates { get; init; } = [];
    public bool NoPrompt { get; init; }
    public bool Esd { get; init; }
    public string? FeatureSource { get; init; }
    [JsonIgnore] public bool MigratedDiagnostics { get; private set; }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 12
    };

    public string Save()
    {
        Resolve();
        string json = JsonSerializer.Serialize(this, Json);
        if (json.Length > MaxBytes) throw new InvalidDataException("Perfil muito grande.");
        return json;
    }

    public static StudioProfile Load(string json)
    {
        if (json.Length > MaxBytes) throw new InvalidDataException("Perfil muito grande.");
        var result = JsonSerializer.Deserialize<StudioProfile>(json, Json) ?? throw new InvalidDataException("Perfil vazio.");
        var resolved = result.Resolve();
        result.MigratedDiagnostics = result.Tweaks.ContainsKey("diagnostics");
        // Os perfis da versão 1 podem conter IDs curtos. A UI e a próxima gravação usam somente IDs canônicos.
        if (resolved.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != resolved.Length)
            throw new InvalidDataException("O mesmo ajuste foi informado por dois identificadores.");
        result.Tweaks.Clear();
        foreach (var tweak in resolved)
            result.Tweaks.Add(tweak.Id, tweak.Service == null ? 0 : (int)tweak.Edits.Single().Value);
        return result;
    }

    public TweakDefinition[] Resolve()
    {
        if (Version is not (1 or 2) || Version == 1 && Image != null ||
            Setup is null || Tweaks is null || Components is null || Apps is null ||
            Drivers is null || Updates is null || Apps.Count > 250 || Drivers.Count > 100 ||
            FeatureSource is not null && !LocalPath(FeatureSource) ||
            typeof(SetupOptions).GetProperties().Any(p => p.PropertyType == typeof(string) && p.GetValue(Setup) is null) ||
            Apps.Any(a => a == null || string.IsNullOrEmpty(a.Source) || a.Arguments is null || a.Sha256 is null) ||
            Components.Any(c => c == null || string.IsNullOrWhiteSpace(c.Name) ||
                c.Kind is not ("Feature" or "Capability" or "Appx" or "Package")) ||
            Components.DistinctBy(c => c.Kind + ":" + c.Name, StringComparer.OrdinalIgnoreCase).Count() != Components.Count ||
            Drivers.Any(d => d == null || !LocalPath(d.Path) || !(d.Boot || d.Install)) ||
            Updates.Any(u => !LocalPath(u) || Path.GetExtension(u).ToLowerInvariant() is not (".msu" or ".cab")))
            throw new InvalidDataException("Perfil inválido ou versão desconhecida.");
        Image?.Validate();
        return Tweaks.Select(item =>
        {
            var canonical = Catalog.CanonicalId(item.Key);
            var tweak = Catalog.Tweaks.Single(t => t.Id == canonical);
            if (tweak.Service == null && item.Value == 0) return tweak;
            if (tweak.Service != null && item.Value is 2 or 3 or 4)
                return Catalog.SetServiceMode(tweak, item.Value);
            throw new InvalidDataException("Modo de serviço inválido: " + item.Key);
        }).ToArray();
    }

    private static bool LocalPath(string? path) => !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) && path[1] == ':' && !path[2..].Contains(':') &&
        path.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    private static string ProfilePath(string path)
    {
        string full = Path.GetFullPath(path);
        if (!Path.GetExtension(full).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Escolha um arquivo de perfil com a extensão .json.");
        StudioSession.RequireExternalPath(full);
        return full;
    }

    public async Task SaveAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string full = ProfilePath(path);
        byte[] data = System.Text.Encoding.UTF8.GetBytes(Save());
        if (data.Length > MaxBytes) throw new InvalidDataException("Perfil muito grande.");
        // Mesmo volume. O destino só é substituído depois de fechar o temporário completo.
        string temp = Path.Combine(Path.GetDirectoryName(full)!, $".winforge-{Guid.NewGuid():N}.tmp");
        bool pending = false;
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                pending = true;
                await file.WriteAsync(data, ct).ConfigureAwait(false);
                await file.FlushAsync(ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, full, overwrite: true);
            pending = false;
        }
        finally
        {
            if (pending) File.Delete(temp);
        }
    }

    public static async Task<StudioProfile> LoadAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using var file = new FileStream(ProfilePath(path), FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length > MaxBytes) throw new InvalidDataException("Perfil muito grande.");
        using var reader = new StreamReader(file, new System.Text.UTF8Encoding(true, true));
        return Load(await reader.ReadToEndAsync(ct).ConfigureAwait(false));
    }

    public Task<Software[]> ResolveAppsAsync(CancellationToken ct) => ResolveAppsAsync(ct, null);

    public async Task<(Software[] Apps, string[] Warnings)> MatchAppsAsync(CancellationToken ct)
    {
        var warnings = new List<string>();
        var apps = await ResolveAppsAsync(ct, warnings).ConfigureAwait(false);
        return (apps, warnings.ToArray());
    }

    private async Task<Software[]> ResolveAppsAsync(CancellationToken ct, List<string>? warnings)
    {
        ct.ThrowIfCancellationRequested();
        var queue = new List<Software>();
        foreach (var reference in Apps)
        {
            ct.ThrowIfCancellationRequested();
            var app = Provision.Catalog.SingleOrDefault(a => a.Source == reference.Source);
            if (app == null)
            {
                if (!LocalPath(reference.Source)) throw new InvalidDataException("Somente arquivos locais ou itens do catálogo são aceitos.");
                try
                {
                    if (warnings != null)
                    {
                        StudioSession.RequireExternalPath(reference.Source);
                        if (new FileInfo(reference.Source).Length == 0)
                        {
                            warnings.Add($"Instalador vazio ignorado. Adicione uma cópia válida de {reference.Source}.");
                            continue;
                        }
                    }
                    app = await Provision.LocalAsync(reference.Source, ct).ConfigureAwait(false);
                }
                catch (IOException ex) when (warnings != null &&
                    ex is FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException)
                {
                    warnings.Add($"Instalador ausente ignorado. Localize e adicione novamente {reference.Source}.");
                    continue;
                }
                if (string.IsNullOrEmpty(reference.Sha256) || !app.Sha256.Equals(reference.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    if (warnings == null)
                        throw new InvalidDataException($"O arquivo {app.Name} mudou desde a seleção. Adicione-o novamente.");
                    warnings.Add($"Instalador ignorado por SHA-256 ausente ou diferente. Confira a origem de {reference.Source}.");
                    continue;
                }
            }
            queue.Add(app with { Arguments = reference.Arguments });
        }
        return queue.ToArray();
    }
}
