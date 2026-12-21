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
    private static readonly char[] InvalidPathChars = [.. Path.GetInvalidPathChars(), '?', '*'];
    public int Version { get; init; } = 2;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProfileImage? Image { get; init; }
    public Dictionary<string, int> Tweaks { get; init; } = new();
    public List<ComponentChange> Components { get; init; } = [];
    // IDs do catálogo, nunca nomes de arquivos, argumentos ou comandos recebidos do perfil.
    public List<string> FirstSignInApps { get; init; } = [];
    public List<string> FirstSignInFamilies { get; init; } = [];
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
        if (json.Length > MaxBytes || System.Text.Encoding.UTF8.GetByteCount(json) > MaxBytes)
            throw new InvalidDataException("Perfil muito grande.");
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = Json.MaxDepth });
        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty("Format", out var format) && format.ValueKind == JsonValueKind.String &&
            format.ValueEquals(InstalledAppReport.CurrentFormat))
            throw new InvalidDataException("Este JSON é um relatório de aplicativos. Use Apps da ISO → Windows instalado → Abrir relatório.");
        RequireUniqueProperties(document.RootElement);
        var result = document.RootElement.Deserialize<StudioProfile>(Json) ?? throw new InvalidDataException("Perfil vazio.");
        var resolved = result.Resolve();
        result.MigratedDiagnostics = result.Tweaks.ContainsKey("diagnostics");
        // Os perfis da versão 1 podem conter IDs curtos. A UI e a próxima gravação usam somente IDs canônicos.
        result.Tweaks.Clear();
        foreach (var tweak in resolved)
            result.Tweaks.Add(tweak.Id, tweak.Service == null ? 0 : (int)tweak.Edits.Single().Value);
        return result;
    }

    // O desserializador do .NET 8 aceita a última ocorrência de uma chave repetida.
    // Não permitir que uma opção posterior substitua silenciosamente a que foi revisada.
    private static void RequireUniqueProperties(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in node.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException("O perfil contém um campo JSON repetido.");
                RequireUniqueProperties(property.Value);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
            foreach (var item in node.EnumerateArray()) RequireUniqueProperties(item);
    }

    public TweakDefinition[] Resolve()
    {
        if (Version is not (1 or 2) || Version == 1 && Image != null ||
            Setup is null || Tweaks is null || Components is null ||
            Drivers is null || Updates is null || Drivers.Count > 100 ||
            Tweaks.Count > Catalog.Tweaks.Count ||
            FeatureSource is not null && !LocalPath(FeatureSource) ||
            typeof(SetupOptions).GetProperties().Any(p => p.PropertyType == typeof(string) && p.GetValue(Setup) is null) ||
            InvalidApps(Apps) ||
            Components.Any(c => c == null || string.IsNullOrWhiteSpace(c.Name) ||
                c.Kind is not ("Feature" or "Capability" or "Appx" or "Package")) ||
            Components.DistinctBy(c => c.Kind + ":" + c.Name, StringComparer.OrdinalIgnoreCase).Count() != Components.Count ||
            Drivers.Any(d => d == null || !LocalPath(d.Path) || !(d.Boot || d.Install)) ||
            Updates.Any(u => !LocalPath(u) || Path.GetExtension(u).ToLowerInvariant() is not (".msu" or ".cab")))
            throw new InvalidDataException("Perfil inválido ou versão desconhecida.");
        Image?.Validate();
        _ = AppExclusions.Resolve(FirstSignInApps);
        AppExclusions.ValidateFamilies(FirstSignInFamilies);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        return Tweaks.Select(item =>
        {
            var tweak = Catalog.FindTweak(item.Key);
            if (!ids.Add(tweak.Id)) throw new InvalidDataException("O mesmo ajuste foi informado por dois identificadores.");
            if (tweak.Service == null && item.Value == 0) return tweak;
            if (tweak.Service != null && item.Value is 2 or 3 or 4)
                return Catalog.SetServiceMode(tweak, item.Value);
            throw new InvalidDataException("Modo de serviço inválido: " + item.Key);
        }).ToArray();
    }

    private static bool InvalidApps(List<AppReference>? apps) => apps is null || apps.Count > 250 ||
        apps.Any(a => a == null || string.IsNullOrWhiteSpace(a.Source) || a.Arguments is null || a.Sha256 is null);

    private static bool LocalPath(string? path) => !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) && path[1] == ':' && !path.AsSpan(2).Contains(':') &&
        path.IndexOfAny(InvalidPathChars) < 0;

    private static string ProfilePath(string path)
    {
        string full = Path.GetFullPath(path);
        if (!Path.GetExtension(full).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Escolha um arquivo de perfil com a extensão .json.");
        UserFiles.ValidatePath(full);
        return full;
    }

    public async Task SaveAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string full = ProfilePath(path);
        byte[] data = System.Text.Encoding.UTF8.GetBytes(Save());
        if (data.Length > MaxBytes) throw new InvalidDataException("Perfil muito grande.");
        await UserFiles.ReplaceAsync(full, (file, token) => file.WriteAsync(data, token).AsTask(), ct).ConfigureAwait(false);
    }

    public static async Task<StudioProfile> LoadAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using var file = new FileStream(ProfilePath(path), FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length > MaxBytes) throw new InvalidDataException("Perfil muito grande.");
        using var reader = new StreamReader(file, new System.Text.UTF8Encoding(true, true));
        var json = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return Load(json);
    }

    public Task<Software[]> ResolveAppsAsync(CancellationToken ct) => ResolveAppsAsync(ct, null);

    public async Task<(Software[] Apps, string[] Warnings)> MatchAppsAsync(CancellationToken ct)
    {
        var warnings = new List<string>();
        var apps = await ResolveAppsAsync(ct, warnings).ConfigureAwait(false);
        return (apps, warnings.ToArray());
    }

    private static async Task<Software?> ReadInstallerAsync(string path, List<string>? warnings, CancellationToken ct)
    {
        if (warnings == null) return await Provision.LocalAsync(path, ct).ConfigureAwait(false);
        try
        {
            var app = await Provision.ReadLocalAsync(path, importing: true, ct).ConfigureAwait(false);
            if (app == null) warnings.Add($"Instalador vazio ignorado. Adicione uma cópia válida de {path}.");
            return app;
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException)
        {
            warnings.Add($"Instalador ausente ignorado. Localize e adicione novamente {path}.");
            return null;
        }
    }

    private async Task<Software[]> ResolveAppsAsync(CancellationToken ct, List<string>? warnings)
    {
        ct.ThrowIfCancellationRequested();
        if (InvalidApps(Apps)) throw new InvalidDataException("Fila de programas inválida.");
        if (Apps.Count == 0) return [];
        var references = Apps.ToArray();
        var queue = new List<Software>(references.Length);
        // Somente nesta leitura. A geração e a cópia para a mídia conferem os arquivos novamente.
        // A comparação exata também preserva pastas NTFS que diferenciam maiúsculas de minúsculas.
        var inspected = new Dictionary<string, Software>(StringComparer.Ordinal);
        foreach (var reference in references)
        {
            ct.ThrowIfCancellationRequested();
            var app = Provision.Catalog.SingleOrDefault(a => a.Source == reference.Source);
            if (app == null)
            {
                if (!LocalPath(reference.Source)) throw new InvalidDataException("Somente arquivos locais ou itens do catálogo são aceitos.");
                if (!inspected.TryGetValue(reference.Source, out app))
                {
                    app = await ReadInstallerAsync(reference.Source, warnings, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (app == null) continue;
                    inspected.Add(reference.Source, app);
                }
                // Entradas do mesmo arquivo podem declarar argumentos ou hashes diferentes.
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
