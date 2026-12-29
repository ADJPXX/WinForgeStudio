namespace WinForge.KnowledgeBase;

/// <summary>A revisão mínima vale apenas para a build indicada. Builds posteriores podem reiniciar a numeração.</summary>
public sealed record PolicyVersion(int Build, int Revision = 0, bool ExactBuild = false)
{
    internal bool Matches(int build, int? revision) =>
        (build > Build && !ExactBuild) ||
        (build == Build && (revision is null || Revision == 0 || revision >= Revision));

    internal string Describe() => Build + (Revision == 0 ? "" : $".{Revision}") + (ExactBuild ? "" : "+");
}

public sealed record PolicyRequirements(IReadOnlyList<string> Editions, IReadOnlyList<PolicyVersion> Versions)
{
    internal string Describe() =>
        string.Join(" ou ", Versions.Select(v => v.Describe())) + "  •  " + string.Join(", ", Editions);
}

public static partial class Catalog
{
    private static string SourceId(string id)
    {
        const string prefix = "first-sign-in-";
        return id.StartsWith(prefix, StringComparison.Ordinal) ? id[prefix.Length..] : id;
    }

    public static int? LastBuildFor(string id) => SourceId(id) switch
    {
        "capability-wordpad" or "appx-mixed-reality-portal" => 22631,
        "capability-quick-assist-legacy" => 22571,
        "feature-netfx3" or "capability-netfx3-payload" or "cbs-netfx3-on-demand" => 27999,
        _ => null
    };

    private static IReadOnlyList<string> ManagedEditions => ["Enterprise", "Education", "IoT Enterprise"];
    private static IReadOnlyList<string> ProAndManaged => ["Pro", .. ManagedEditions];

    // Faixas documentadas para as políticas específicas. As fontes estão em Referencias.md.
    internal static PolicyRequirements? RequirementsFor(string id) => SourceId(id) switch
    {
        "ui-minimal-start-pins" => new(ProAndManaged, [new(26100, 4770)]),
        "priv-disable-recall-snapshots" => new(ProAndManaged, [new(26100, 3915)]),
        "priv-hide-start-sites" => new(ProAndManaged, [new(22621, 1928)]),
        "priv-disable-tailored-experiences" => new(ProAndManaged, [new(15063)]),
        "priv-disable-cloud-search" => new(ProAndManaged, [new(16299)]),
        "priv-disable-consumer-experiences" or "priv-disable-windows-spotlight" or
            "priv-hide-windows-tips" => new(ManagedEditions, [new(14393)]),
        "priv-skip-welcome-experience" => new(ManagedEditions, [new(15063)]),
        "priv-hide-settings-suggestions" or "priv-disable-bing-search" => new(ManagedEditions, [new(17134)]),
        "priv-hide-search-highlights" => new(ProAndManaged,
            [new(19042, 1620, true), new(19043, 1620, true), new(19044, 1620, true), new(19045, ExactBuild: true),
             new(22000, 1761, true), new(22621)]),
        "priv-managed-edge-uninstall" => new(["Home", "Pro", "Enterprise", "Education", "Enterprise multi-session"],
            [new(19045, ExactBuild: true), new(22631)]),
        _ => null
    };

    // Preferir o identificador do DISM. Para mídias antigas, aceitar apenas nomes completos conhecidos.
    private static string EditionFamily(string? edition)
    {
        string name = edition?.Trim().ToUpperInvariant() ?? "";
        if (name.StartsWith("WINDOWS 10 ", StringComparison.Ordinal) || name.StartsWith("WINDOWS 11 ", StringComparison.Ordinal))
            name = name["WINDOWS 11 ".Length..];
        return name switch
        {
            "HOME" or "HOME N" or "HOME SINGLE LANGUAGE" or "CORE" or "COREN" or "CORESINGLELANGUAGE" => "Home",
            "PRO" or "PRO N" or "PRO EDUCATION" or "PRO EDUCATION N" or "PRO FOR WORKSTATIONS" or
                "PRO FOR WORKSTATIONS N" or "PROFESSIONAL" or "PROFESSIONALN" or "PROFESSIONALEDUCATION" or
                "PROFESSIONALEDUCATIONN" or "PROFESSIONALWORKSTATION" or "PROFESSIONALWORKSTATIONN" => "Pro",
            "EDUCATION" or "EDUCATION N" or "EDUCATIONN" => "Education",
            "ENTERPRISE" or "ENTERPRISEN" or "ENTERPRISE N" or "ENTERPRISES" or "ENTERPRISESN" or
                "ENTERPRISE LTSC" or "ENTERPRISE LTSC 2024" => "Enterprise",
            "IOTENTERPRISE" or "IOTENTERPRISES" or "IOT ENTERPRISE" or "IOT ENTERPRISE LTSC" or
                "IOT ENTERPRISE LTSC 2024" => "IoT Enterprise",
            "SERVERRDSH" or "ENTERPRISE MULTI-SESSION" => "Enterprise multi-session",
            _ => ""
        };
    }

    /// <summary>Filtra apenas pela build quando não há metadados completos da imagem.</summary>
    public static bool SupportsBuild(Help help, int build) => Matches(help, build, null, null);

    public static bool SupportsBuild(Help help, Version version, string? edition) =>
        version is { Major: 10, Minor: 0 } && SupportsBuild(help, version.Build, version.Revision, edition);

    /// <summary>Revisão -1 indica dado ausente. Sem revisão ou edição exigida, o suporte fica sem confirmação.</summary>
    public static bool SupportsBuild(Help help, int build, int revision, string? edition) =>
        revision >= -1 && Matches(help, build, revision, edition);

    private static bool Matches(Help help, int build, int? revision, string? edition)
    {
        if (!SupportsBuild(help.SupportedOS, build) || build > LastBuildFor(help.Id)) return false;
        var policy = RequirementsFor(help.Id);
        return policy is null || (policy.Versions.Any(v => v.Matches(build, revision)) &&
            (revision is null || policy.Editions.Contains(EditionFamily(edition))));
    }
}
