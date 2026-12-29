using System.Text.Json;

namespace WinForge.KnowledgeBase;

public enum Risk { Safe, Moderate, Advanced }
public enum Hive { Software, System, Default, User }

public record Help(string Title, string Category, string Description, string Benefits,
    string Risks, Risk Risk, string Technical)
{
    public string Id { get; init; } = "";
    public string Subcategory { get; init; } = "";
    public SupportedOS[] SupportedOS { get; init; } = [];
    public string[] SearchKeywords { get; init; } = [];
    public string Reference { get; init; } = "";
    public string Platforms => string.Join("  •  ", SupportedOS.Select(Catalog.DisplayOS)) +
        (Catalog.LastBuildFor(Id) is int max ? $" até a build {max}" : "") +
        (Catalog.RequirementsFor(Id) is { } policy ? "  •  " + policy.Describe() : "");
    public bool HasMetadata => Id.Length != 0;
    public bool HasReference => Reference.Length != 0;
    public string SearchText => string.Join(' ', Title, Category, Subcategory, Description, Benefits, Risks,
        Technical, Id, Platforms, string.Join(' ', SearchKeywords));
}

public record Edit(Hive Hive, string Key, string Name, object Value, RegistryType? ExplicitType = null)
{
    public RegistryType DataType => ExplicitType ?? (Value is int ? RegistryType.DWORD : RegistryType.String);
    public bool ValidData => (DataType, Value) switch
    {
        (RegistryType.DWORD, int) or (RegistryType.QWORD, long) or (RegistryType.Binary, byte[]) => true,
        (RegistryType.String or RegistryType.ExpandString, string s) => !s.Contains('\0'),
        _ => false
    };
    public string Describe()
    {
        var hive = Hive switch
        {
            Hive.User => @"Users\Default\NTUSER.DAT",
            Hive.Default => "DEFAULT",
            Hive.System => "SYSTEM",
            Hive.Software => "SOFTWARE",
            _ => throw new InvalidOperationException("Hive de destino inválida.")
        };
        var value = (DataType, Value) switch
        {
            (RegistryType.DWORD, int n) => n >= 0 ? $"REG_DWORD {n}" : $"REG_DWORD 0x{n:X8}",
            (RegistryType.String, string s) => $"REG_SZ \"{s}\"",
            (RegistryType.ExpandString, string s) => $"REG_EXPAND_SZ \"{s}\"",
            (RegistryType.Binary, byte[] b) => "REG_BINARY " + Convert.ToHexString(b),
            (RegistryType.QWORD, long n) => $"REG_QWORD {n}",
            _ => throw new InvalidOperationException("Tipo de Registro não aceito.")
        };
        return $@"[{hive}\{Key}]" + "\n" + (Name.Length == 0 ? "(Padrão)" : Name) + " ← " + value;
    }
}

public partial record TweakDefinition(string Id, Help Help, Edit[] Edits, string? Service = null, string? Command = null);
public record Preset(string Name, string Summary, string[] Ids);

public static partial class Catalog
{
    public const string StartLayoutPath = @"%SystemRoot%\WinForge\LayoutModification.json";
    public const string StartLayout = """
        {
          "applyOnce": true,
          "pinnedList": [
            { "packagedAppId": "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel" },
            { "desktopAppLink": "%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\\File Explorer.lnk" }
          ]
        }
        """;
    public const string HibernateCommand = "powercfg.exe /hibernate off";
    public const string PerformanceCommand = "powercfg.exe /duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61 83abe1ce-4b2e-4a34-be47-40cc631549fa && powercfg.exe /setactive 83abe1ce-4b2e-4a34-be47-40cc631549fa";
    private const string WinPolicy = @"Policies\Microsoft\Windows\";
    private const string CurrentVersion = @"Software\Microsoft\Windows\CurrentVersion\";
    private const string Explorer = CurrentVersion + @"Explorer\";
    private const string Advanced = Explorer + "Advanced";
    private const string SystemControl = @"CurrentControlSet\Control\";
    private const string OneDriveFiles = @"Excluir da imagem, se existirem
Windows\System32\OneDriveSetup.exe
Windows\SysWOW64\OneDriveSetup.exe";

    public static IReadOnlyList<TweakDefinition> Tweaks { get; } = Array.AsReadOnly(
        Privacy().Concat(Interface()).Concat(Performance()).Concat(Updates()).Concat(Services())
            .Select(DescribeTweak).ToArray());

    public static IReadOnlyList<Preset> Presets { get; } = LoadPresets();

    private static IReadOnlyList<Preset> LoadPresets()
    {
        using var stream = typeof(Catalog).Assembly.GetManifestResourceStream(typeof(Catalog), "Presets.json")
            ?? throw new InvalidDataException("O recurso Presets.json está ausente.");
        var items = JsonSerializer.Deserialize<Preset[]>(stream)
            ?? throw new InvalidDataException("Catálogo de perfis vazio.");
        var known = Tweaks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        if (items.Length != 4 || items.Select(p => p.Name).Distinct().Count() != 4 ||
            items.Any(p => p.Ids.Length == 0 || p.Ids.Distinct().Count() != p.Ids.Length || p.Ids.Any(id => !known.Contains(id))))
            throw new InvalidDataException("Perfil sem opções ou com um ajuste desconhecido.");
        return Array.AsReadOnly(items);
    }

    private static Edit User(string key, string name, object value) => new(Hive.User, key, name, value);
    private static Edit Machine(string key, string name, object value) => new(Hive.Software, key, name, value);
    private static Edit Control(string path, string name, int value) => new(Hive.System, SystemControl + path, name, value);
    private static Edit Policy(string path, string name, int value) => Machine(WinPolicy + path, name, value);
    private static Edit UserPolicy(string path, string name, int value) => User(@"Software\" + WinPolicy + path, name, value);
    private static Edit ExplorerChoice(string name, int value) => User(Advanced, name, value);

    private static TweakDefinition Tweak(string id, string category, string title,
        string what, string why, string caveat, Risk risk, params Edit[] edits)
    {
        var diff = string.Join("\n\n", edits.Select(e => e.Describe()));
        if (id == "onedrive") diff += "\n\n" + OneDriveFiles;
        if (id == "minimal-pins") diff += "\n\n" + StartLayoutPath + "\n" + StartLayout;
        return new(id, new(title, category, what, why, caveat, risk, diff), edits);
    }
}
