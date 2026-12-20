using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinForge.KnowledgeBase;

public enum RiskLevel { Seguro, Moderado, AvancadoAgressivo }
public enum SupportedOS { Win10, Win11, Win11_24H2_Plus }
public enum RegistryType { DWORD, QWORD, String, ExpandString, Binary }
public enum OfflineHive { SOFTWARE, SYSTEM, DEFAULT, NTUSER }

/// <summary>Contrato do inspetor e da exportação. A versão da identidade DISM vem do inventário.</summary>
public interface ICatalogEntry
{
    string Id { get; }
    string Title { get; }
    string Category { get; }
    string Subcategory { get; }
    string WhatItDoes { get; }
    string Benefits { get; }
    string RisksAndDependencies { get; }
    RiskLevel RiskLevel { get; }
    SupportedOS[] SupportedOS { get; }
    int? LastBuild { get; }
    TechnicalImplementation TechnicalImplementation { get; }
    string[] SearchKeywords { get; }
}

public record RegistryAction(string Operation, object? Data = null)
{
    internal string Describe() => Operation switch
    {
        "DeleteValue" => "excluir o valor",
        "DeleteOverride" => "remover a substituição local criada para esta classe",
        "RestoreOriginal" => "restaurar o dado original da imagem",
        "SetValue" when Data is string s => $"gravar \"{s}\"",
        "SetValue" => $"gravar {Data}",
        _ => throw new InvalidDataException("Ação de Registro inválida.")
    };
}

public record RegistrySetting(OfflineHive Hive, string Subkey, string ValueName, RegistryType Type,
    RegistryAction WhenEnabled, RegistryAction WhenDisabled);

/// <summary>WhenEnabled aplica a opção conforme seu título. Desmarcar na interface preserva a origem.</summary>
public record TechnicalImplementation(string Kind)
{
    public RegistrySetting[]? Registry { get; init; }
    public string[]? RemoveFiles { get; init; }
    public IReadOnlyDictionary<string, string>? WriteFiles { get; init; }
    public string? ServiceName { get; init; }
    public int? Start { get; init; }
    public IReadOnlyDictionary<string, int>? StartupModes { get; init; }
    public string? Command { get; init; }
    public string? AppxProvisionedPackage { get; init; }
    public string? FeatureName { get; init; }
    public string? CapabilityName { get; init; }
    public string? PackageName { get; init; }
    public string? VersionedPackageName { get; init; }
    public string? DismIdentity => AppxProvisionedPackage ?? FeatureName ?? CapabilityName ?? PackageName;
}

internal record EntryInfo(string Id, string Subcategory, SupportedOS[] Systems, string Keywords, string? Identity = null)
{
    public string[] Words => Keywords.Split('|', StringSplitOptions.TrimEntries);
}

public partial record TweakDefinition : ICatalogEntry
{
    internal string PreviousId { get; init; } = Id;
    public string Title => Help.Title;
    public string Category => Help.Category;
    public string Subcategory => Help.Subcategory;
    public string WhatItDoes => Help.Description;
    public string Benefits => Help.Benefits;
    public string RisksAndDependencies => Help.Risks;
    public RiskLevel RiskLevel => Catalog.Classify(Help.Risk);
    public SupportedOS[] SupportedOS => Help.SupportedOS;
    public int? LastBuild => Catalog.LastBuildFor(Id);
    public TechnicalImplementation TechnicalImplementation => Catalog.Implementation(this);
    public string[] SearchKeywords => Help.SearchKeywords;
}

public partial record PackageDefinition : ICatalogEntry
{
    private readonly EntryInfo info = Catalog.PackageInfo(Kind, Name);
    public string Id => info.Id;
    public string Category => Kind switch
    {
        "Appx" => "Aplicativos provisionados",
        "Feature" => "Recursos opcionais",
        "Capability" => "Recursos sob demanda",
        "Package" => "Pacotes do sistema",
        _ => throw new InvalidDataException(Kind)
    };
    public string Subcategory => info.Subcategory;
    public string WhatItDoes => Description;
    public string RisksAndDependencies => Risks;
    public RiskLevel RiskLevel => Catalog.Classify(Risk);
    public SupportedOS[] SupportedOS => info.Systems;
    public int? LastBuild => Catalog.LastBuildFor(Id);
    public string[] SearchKeywords => info.Words;
    public TechnicalImplementation TechnicalImplementation => Kind switch
    {
        "Appx" => new(Kind) { AppxProvisionedPackage = Name + "_*" },
        "Feature" => new(Kind) { FeatureName = Name },
        "Capability" => new(Kind) { CapabilityName = info.Identity ?? throw new InvalidDataException(Name) },
        "Package" => new(Kind)
        {
            PackageName = Name + "~*",
            VersionedPackageName = Name == Catalog.ServicingStack ? Name + "_{revisao}~*" : null
        },
        _ => throw new InvalidDataException(Kind)
    };

    internal Help ToHelp(string effect, string technical) =>
        new(Title, Category, effect.Length == 0 ? Description : Description + "\n\n" + effect, Benefits, Risks, Risk, technical)
        {
            Id = this.Id, Subcategory = this.Subcategory, SearchKeywords = this.SearchKeywords, SupportedOS = this.SupportedOS
        };

    public Help ReferenceHelp => ToHelp("", $"{Kind} • {TechnicalImplementation.DismIdentity}\n" +
        (TechnicalImplementation.VersionedPackageName is string pattern ? $"Com revisão numérica • {pattern}\n" : "") +
        "Referência do catálogo. A presença, a identidade completa e a ação disponível dependem do inventário da edição.");
}

public static partial class Catalog
{
    // Propriedades sem inicializadores estáticos compartilhados entre arquivos parciais.
    private static SupportedOS[] Both => [SupportedOS.Win10, SupportedOS.Win11];
    private static SupportedOS[] Ten => [SupportedOS.Win10];
    private static SupportedOS[] Eleven => [SupportedOS.Win11];
    private static SupportedOS[] Modern => [SupportedOS.Win11_24H2_Plus];

    internal static EntryInfo PackageInfo(string kind, string name) =>
        kind == "Appx" ? AppInfo(name) : ComponentInfo(kind, name);
    public static IEnumerable<ICatalogEntry> Entries => Tweaks.Cast<ICatalogEntry>().Concat(Packages);

    internal static RiskLevel Classify(Risk value) => value switch
    {
        Risk.Safe => RiskLevel.Seguro,
        Risk.Moderate => RiskLevel.Moderado,
        Risk.Advanced => RiskLevel.AvancadoAgressivo,
        _ => throw new ArgumentOutOfRangeException(nameof(value))
    };

    public static string DisplayOS(SupportedOS os) => os switch
    {
        SupportedOS.Win10 => "Windows 10",
        SupportedOS.Win11 => "Windows 11",
        SupportedOS.Win11_24H2_Plus => "Windows 11 24H2 ou posterior",
        _ => throw new ArgumentOutOfRangeException(nameof(os))
    };

    public static bool SupportsBuild(IEnumerable<SupportedOS> systems, int build) =>
        systems.Any(os => os switch
        {
            SupportedOS.Win10 => build is >= 10240 and < 22000,
            SupportedOS.Win11 => build >= 22000,
            SupportedOS.Win11_24H2_Plus => build >= 26100,
            _ => false
        });

    // O limite de versão refina o campo Win11 para componentes descontinuados.
    public static int? LastBuildFor(string id) => id switch
    {
        "capability-wordpad" or "appx-mixed-reality-portal" => 22631,
        "capability-quick-assist-legacy" => 22571,
        _ => null
    };

    public static bool SupportsBuild(Help help, int build) =>
        SupportsBuild(help.SupportedOS, build) && !(build > LastBuildFor(help.Id)) &&
        (help.Id != "priv-managed-edge-uninstall" || build == 19045 || build >= 22631);

    private static readonly Lazy<Dictionary<string, TweakDefinition>> TweakIndex = new(() =>
    {
        var index = new Dictionary<string, TweakDefinition>(StringComparer.Ordinal);
        foreach (var tweak in Tweaks)
        {
            index.Add(tweak.Id, tweak);
            if (tweak.Id != tweak.PreviousId) index.Add(tweak.PreviousId, tweak);
        }
        return index;
    });

    public static TweakDefinition FindTweak(string id) =>
        TweakIndex.Value.TryGetValue(id, out var item) ? item : throw new InvalidDataException("Ajuste desconhecido: " + id);

    public static string CanonicalId(string id) => FindTweak(id).Id;

    public static string ExportJson() => JsonSerializer.Serialize(Entries.ToArray(), new JsonSerializerOptions
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    });

    private static TweakDefinition DescribeTweak(TweakDefinition source)
    {
        var info = source.Service is null ? TweakInfo(source.Id) : ServiceInfo(source.Service);
        var help = source.Help with
        {
            Id = info.Id, Subcategory = info.Subcategory, SearchKeywords = info.Words, SupportedOS = info.Systems
        };
        var result = source with { Id = info.Id, Help = help };
        var settings = result.TechnicalImplementation.Registry;
        if (settings == null || result.Service != null) return result;
        var reference = "Desmarcar mantém a imagem original. Para desfazer em outra imagem já alterada, confira a referência abaixo. " +
            "As preferências anteriores podem ser diferentes.\n\n" +
            string.Join("\n", settings.Select(r => $"{(r.ValueName.Length == 0 ? "(Padrão)" : r.ValueName)} → {r.WhenDisabled.Describe()}"));
        if (source.Id == "onedrive")
            reference += "\n\nA política não repõe o instalador. Use uma cópia da mídia original para restaurar os arquivos ausentes.";
        return result with { Help = help with { Reference = reference } };
    }

    internal static TechnicalImplementation Implementation(TweakDefinition t)
    {
        if (t.Command != null) return new("PowerCfg") { Command = t.Command };
        RegistrySetting ConvertEdit(Edit e)
        {
            var hive = e.Hive switch
            {
                Hive.System => OfflineHive.SYSTEM, Hive.Software => OfflineHive.SOFTWARE,
                Hive.User => OfflineHive.NTUSER, Hive.Default => OfflineHive.DEFAULT,
                _ => throw new ArgumentOutOfRangeException(nameof(e))
            };
            object data = e.Value is int i && i < 0 ? unchecked((uint)i) : e.Value;
            var inverse = t.Service != null ? new RegistryAction("RestoreOriginal") : Reverse(t.PreviousId, e);
            return new(hive, e.Key, e.Name, e.DataType, new RegistryAction("SetValue", data), inverse);
        }
        if (t.Service != null) return new("Service")
        {
            ServiceName = t.Service, Start = (int)t.Edits.Single().Value, Registry = t.Edits.Select(ConvertEdit).ToArray(),
            StartupModes = new Dictionary<string, int> { ["Automatico"] = 2, ["Manual"] = 3, ["Desativado"] = 4 }
        };
        return new("Registry")
        {
            Registry = t.Edits.Select(ConvertEdit).ToArray(),
            WriteFiles = t.PreviousId == "minimal-pins" ? new Dictionary<string, string> { [StartLayoutPath] = StartLayout } : null,
            RemoveFiles = t.PreviousId == "onedrive" ? [@"Windows\System32\OneDriveSetup.exe", @"Windows\SysWOW64\OneDriveSetup.exe"] : null
        };
    }
}
