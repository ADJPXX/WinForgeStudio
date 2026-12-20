using System.Text;
using System.Text.RegularExpressions;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

/// <summary>Seleções portáteis do catálogo. Somente o inventário atual pode fornecer um alvo DISM.</summary>
public static class AppExclusions
{
    private const string RelativeRoot = @"Windows\WinForge";
    private const string ScriptName = "FirstSignInApps.ps1";
    public static readonly Edit RunOnce = new(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
        "WinForgeApps", """
        "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "%SystemRoot%\WinForge\FirstSignInApps.ps1"
        """, RegistryType.ExpandString);

    public static IReadOnlyList<PackageDefinition> Options { get; } = Array.AsReadOnly(Catalog.Packages
        .Where(p => p.Kind == "Appx" && !DismCommands.IsEssential(p.Name) &&
            !p.Name.StartsWith("Microsoft.MicrosoftEdge", StringComparison.OrdinalIgnoreCase) &&
            p.Name.Length is >= 3 and <= 50 && p.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
        .ToArray());

    private static readonly Dictionary<string, PackageDefinition> ById = Options.ToDictionary(p => p.Id);
    private static readonly HashSet<string> NamedApps = Catalog.Packages.Where(p => p.Kind == "Appx")
        .Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string Family(string fullName) => fullName[..fullName.IndexOf('_')] + fullName[fullName.LastIndexOf('_')..];

    private static bool AllowedFamily(string family) =>
        family is { Length: <= 64 } &&
        Regex.IsMatch(family, @"\A[A-Za-z0-9][A-Za-z0-9.-]{2,49}_[A-Za-z0-9]{13}\z", RegexOptions.CultureInvariant) &&
        !DismCommands.IsEssential(family) && !NamedApps.Contains(family.Split('_', 2)[0]);

    public static string[] ObservedFamilies(ImageAppInventory inventory) =>
        inventory.Apps.Where(p => p.Kind == "Appx" && !DismCommands.Protected(p)).Select(p => p.Name)
            .Concat(inventory.StagedApps).Where(DismCommands.IsAppxId)
            .Select(Family).Where(AllowedFamily).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static void ValidateFamilies(IReadOnlyList<string>? families)
    {
        if (families == null || families.Count > 2048 || !families.All(AllowedFamily) ||
            families.Distinct(StringComparer.OrdinalIgnoreCase).Count() != families.Count)
            throw new InvalidDataException("Família de aplicativo inválida, duplicada ou protegida.");
    }

    internal static string[] MatchFamilies(IReadOnlyList<string> requested, ImageAppInventory inventory)
    {
        ValidateFamilies(requested);
        var observed = ObservedFamilies(inventory).ToDictionary(f => f, StringComparer.OrdinalIgnoreCase);
        return requested.Select(id => observed.TryGetValue(id, out var family) ? family :
            throw new InvalidDataException($"A edição não confirmou a família {id}. Atualize os apps da ISO.")).ToArray();
    }

    internal static PackageDefinition[] Resolve(List<string>? ids)
    {
        if (ids is null || ids.Count > ById.Count)
            throw new InvalidDataException("Lista de aplicativos do primeiro acesso inválida.");
        HashSet<string> seen = new(StringComparer.Ordinal);
        return ids.Select(id => id != null && ById.TryGetValue(id, out var item) && seen.Add(id)
            ? item : throw new InvalidDataException("Aplicativo de primeiro acesso desconhecido, protegido ou repetido.")).ToArray();
    }

    internal static IReadOnlyList<ComponentChange> Plan(IReadOnlyList<ComponentChange> requested,
        IReadOnlyList<PackageDefinition> exclusions, IReadOnlyList<Component> inventory, string[]? families = null)
    {
        if (exclusions.Count == 0 && families is not { Length: > 0 }) return requested;
        var targets = exclusions.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var specific = (families ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var handled = requested.Where(c => c.Kind == "Appx").Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = requested.ToList();
        foreach (var item in inventory)
        {
            if (item.Kind != "Appx" || !DismCommands.IsAppxId(item.Name) ||
                !(targets.Contains(item.Name.Split('_', 2)[0]) || specific.Contains(Family(item.Name))) ||
                !handled.Add(item.Name)) continue;
            if (DismCommands.Protected(item))
                throw new InvalidDataException($"O pacote {item.Name} está protegido. Confira as escolhas do primeiro acesso.");
            result.Add(new("Appx", item.Name, false));
        }
        return result;
    }

    internal static void VerifyRemoved(IReadOnlyList<ComponentChange> plan, IReadOnlyList<PackageDefinition> exclusions,
        IReadOnlyList<Component> remaining, string[]? families = null)
    {
        var identities = plan.Where(c => c.Kind == "Appx" && !c.Enable).Select(c => c.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = exclusions.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var specific = (families ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var leftovers = remaining.Where(c => c.Kind == "Appx" &&
                (identities.Contains(c.Name) || names.Contains(c.Name.Split('_', 2)[0]) ||
                    DismCommands.IsAppxId(c.Name) && specific.Contains(Family(c.Name))))
            .Select(c => c.Name).ToArray();
        if (leftovers.Length > 0)
            throw new InvalidDataException("O DISM ainda lista aplicativos marcados para remoção. " +
                "A geração foi interrompida antes de salvar a imagem.\n" + string.Join("\n", leftovers));
    }

    // Aceita apenas nomes internos do catálogo e famílias Appx confirmadas na imagem,
    // sem caminhos, curingas, argumentos ou comandos de um perfil.
    internal static string Script(IReadOnlyList<PackageDefinition> apps, string[]? families = null)
    {
        families ??= [];
        ValidateFamilies(families);
        var names = Resolve(apps.Select(p => p.Id).ToList()).Select(p => "'" + p.Name + "'");
        return $$"""
            # WinForge Studio. Executar uma vez no contexto da nova conta.
            $ErrorActionPreference = 'Stop'
            $names = @({{string.Join(", ", names)}})
            $families = @({{string.Join(", ", families.Select(f => "'" + f + "'"))}})
            $log = Join-Path $env:LOCALAPPDATA 'WinForge-Apps.log'
            function Write-AppResult([string]$message) {
                Add-Content -LiteralPath $log -Encoding UTF8 -Value ("{0:s}  {1}" -f (Get-Date), $message) -ErrorAction SilentlyContinue
            }
            try {
                $packages = @(Get-AppxPackage -PackageTypeFilter Main | Where-Object {
                    ($_.Name -in $names -or $_.PackageFamilyName -in $families) -and
                        -not $_.IsFramework -and -not $_.IsResourcePackage -and -not $_.NonRemovable
                })
                Write-AppResult ("Aplicativos removíveis encontrados: " + $packages.Count)
                foreach ($app in $packages) {
                    try {
                        Remove-AppxPackage -Package $app.PackageFullName -ErrorAction Stop
                        Write-AppResult ("Removido: " + $app.PackageFullName)
                    } catch {
                        Write-AppResult ("Falha: " + $app.PackageFullName + " - " + $_.Exception.Message)
                    }
                }
            } catch {
                Write-AppResult ("Falha ao listar aplicativos: " + $_.Exception.Message)
                exit 1
            }
            """;
    }

    internal static async Task WriteAsync(string mount, bool minimalPins, PackageDefinition[] apps, CancellationToken ct,
        string[]? families = null)
    {
        ct.ThrowIfCancellationRequested();
        bool hasApps = apps.Length > 0 || families is { Length: > 0 };
        if (!minimalPins && !hasApps) return;
        var directory = OfflineRegistry.VerifiedPath(mount, RelativeRoot);
        Directory.CreateDirectory(directory);
        if (minimalPins)
            await WriteFileAsync(Path.GetFileName(Catalog.StartLayoutPath), Catalog.StartLayout, new UTF8Encoding(false));
        if (hasApps)
            await WriteFileAsync(ScriptName, Script(apps, families), new UTF8Encoding(true)); // Windows PowerShell 5.1 lê UTF-8 com BOM.

        async Task WriteFileAsync(string name, string content, Encoding encoding)
        {
            ct.ThrowIfCancellationRequested();
            var path = OfflineRegistry.VerifiedPath(mount, Path.Combine(RelativeRoot, name));
            if (Path.Exists(path))
                throw new IOException($"A imagem já contém {RelativeRoot}\\{name}. Use uma imagem de origem sem esta personalização.");
            // A imagem de trabalho inteira será descartada se a criação ou o registro falhar.
            await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true);
            await using var writer = new StreamWriter(stream, encoding);
            await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
        }
    }
}
