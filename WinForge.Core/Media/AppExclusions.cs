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

    // Nunca escolher o editor a partir do primeiro pacote que tiver o nome esperado.
    // O ID de editor é parte da identidade persistente da família, inclusive no RunOnce.
    public static string? CatalogFamily(PackageDefinition app)
    {
        string? publisher = app.Name switch
        {
            "5319275A.WhatsAppDesktop" => "cv1g1gvanyjgm",
            "7EE7776C.LinkedInforWindows" => "w1wdnht996qgy",
            "SpotifyAB.SpotifyMusic" => "zpdnekdrzrea0",
            "4DF9E0F8.Netflix" => "mcm4njqhnhss8",
            "BytedancePte.Ltd.TikTok" => "6yccndn6064se",
            "Disney.37853FC22B2CE" => "6rarf9sa4v8jt",
            "AmazonVideo.PrimeVideo" => "pwbj9vvecjh7j",
            "1424566A.147190DF3DE79" => "nrkff0z59zh0p",
            "Clipchamp.Clipchamp" => "yxz26nhyzhsrt",
            "FACEBOOK.FACEBOOK" or "Facebook.Instagram" or "Facebook.InstagramBeta" => "8xx8rvfyw5nnt",
            "DropboxInc.Dropbox" or "DropboxInc.DropboxOEM" => "xbfy0k16fey96",
            "MicrosoftCorporationII.QuickAssist" or "MicrosoftCorporationII.MicrosoftFamily" => "8wekyb3d8bbwe",
            "MSTeams" or "MicrosoftTeams" => "8wekyb3d8bbwe",
            var name when name.StartsWith("AdobeSystemsIncorporated.", StringComparison.Ordinal) => "ynb6jyjzte8ga",
            var name when name.StartsWith("king.com.", StringComparison.Ordinal) => "kgqvnymyfvs32",
            var name when name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
                          name.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase) => "8wekyb3d8bbwe",
            _ => null
        };
        return publisher == null ? null : app.Name + "_" + publisher;
    }

    public static bool MatchesPackage(PackageDefinition app, string fullName) =>
        DismCommands.IsAppxId(fullName) && string.Equals(Family(fullName), CatalogFamily(app), StringComparison.OrdinalIgnoreCase);

    private static HashSet<string> Targets(IReadOnlyList<PackageDefinition> exclusions, string[]? families)
    {
        var targets = new HashSet<string>(families ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var app in exclusions)
            targets.Add(CatalogFamily(app) ?? throw new InvalidDataException($"Publicador não confirmado para {app.Name}."));
        return targets;
    }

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
        var targets = Targets(exclusions, families);
        var handled = requested.Where(c => c.Kind == "Appx").Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = requested.ToList();
        foreach (var item in inventory)
        {
            if (item.Kind != "Appx" || !DismCommands.IsAppxId(item.Name) ||
                !targets.Contains(Family(item.Name)) ||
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
        var targets = Targets(exclusions, families);
        foreach (var identity in identities.Where(DismCommands.IsAppxId)) targets.Add(Family(identity));
        var leftovers = remaining.Where(c => c.Kind == "Appx" &&
                (identities.Contains(c.Name) || DismCommands.IsAppxId(c.Name) && targets.Contains(Family(c.Name))))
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
        var selected = Resolve(apps.Select(p => p.Id).ToList());
        var targets = Targets(selected, families).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var plan = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(string.Join("\n", targets))));
        return $$"""
            # WinForge Studio. Na mesma conta, use -Status para consultar ou execute sem parâmetros para retomar.
            param([switch]$Status)
            $ErrorActionPreference = 'Stop'
            Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1" -ErrorAction Stop
            Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1" -ErrorAction Stop
            $families = @({{string.Join(", ", targets.Select(f => "'" + f + "'"))}})
            $plan = '{{plan}}'
            $statePath = Join-Path $env:LOCALAPPDATA 'WinForge-Apps.state.json'
            $log = Join-Path $env:LOCALAPPDATA 'WinForge-Apps.log'
            $results = [ordered]@{}
            foreach ($family in $families) { $results[$family] = 'pendente' }

            function Write-AppResult([string]$message) {
                try { Add-Content -LiteralPath $log -Encoding UTF8 -Value ("{0:s}  {1}" -f (Get-Date), $message) }
                catch { Write-Warning ("Falha ao gravar o log de apps: " + $_.Exception.Message) }
            }

            function Get-Summary {
                $counts = [ordered]@{ removidos=0; ausentes=0; preservados=0; falhas=0; pendentes=0 }
                foreach ($value in $results.Values) {
                    switch ($value) {
                        'removido'   { $counts.removidos++ }
                        'ausente'    { $counts.ausentes++ }
                        'preservado' { $counts.preservados++ }
                        'falha'      { $counts.falhas++ }
                        default      { $counts.pendentes++ }
                    }
                }
                return $counts
            }

            function Read-AppState {
                $file = [IO.FileInfo]::new($statePath)
                if (-not $file.Exists) { throw "Estado ainda não criado em $statePath." }
                if ($file.Length -gt 1MB -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                    throw "Arquivo de estado inseguro em $statePath."
                }
                $previous = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($statePath))
                if ($previous.versao -ne 1 -or $previous.plano -cne $plan) {
                    throw 'O estado não corresponde ao plano desta imagem. Confira o JSON antes de retomar.'
                }
                # O estado só registra progresso. Nunca fornece alvos ou comandos à execução.
                foreach ($family in $families) {
                    $value = $previous.familias.$family
                    if ($value -isnot [string] -or $value -cnotin @('pendente','falha','ausente','removido','preservado')) {
                        throw "Estado inválido para $family."
                    }
                    $results[$family] = $value
                }
                return $previous
            }

            function Save-AppState([string]$phase, [switch]$Initial) {
                $json = [ordered]@{
                    versao=1; plano=$plan; atualizadoUtc=[DateTime]::UtcNow.ToString('o')
                    situacao=$phase; resumo=(Get-Summary); familias=$results
                } | ConvertTo-Json -Depth 4 -Compress
                $temp = $statePath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
                $stream = [IO.File]::Open($temp,'CreateNew','Write','None')
                try {
                    try {
                        $bytes = [Text.Encoding]::UTF8.GetBytes($json)
                        $stream.Write($bytes,0,$bytes.Length)
                        $stream.Flush($true)
                    } finally { $stream.Dispose() }
                    if ($Initial) {
                        try { [IO.File]::Move($temp,$statePath) }
                        catch [IO.IOException] {
                            if (-not [IO.File]::Exists($statePath)) { throw }
                            Write-AppResult 'Outra execução já iniciou o estado. Aguardando a fila.'
                        }
                    } else {
                        [IO.File]::Replace($temp,$statePath,[NullString]::Value)
                    }
                } finally {
                    if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
                }
            }

            function Write-Summary([string]$phase) {
                $line = "$phase | plano $plan | " + (Get-Summary | ConvertTo-Json -Compress)
                Write-AppResult "$line | Fila em %SystemRoot%\Temp\WinForge_Setup*.log"
                try {
                    $path = Join-Path $env:SystemRoot 'Temp\WinForge_Apps_Summary.log'
                    if (Test-Path -LiteralPath $path) {
                        $path = Join-Path $env:SystemRoot ("Temp\WinForge_Apps_Summary-" + [Guid]::NewGuid().ToString('N') + '.log')
                    }
                    $writer = [IO.StreamWriter]::new([IO.File]::Open($path,'CreateNew','Write','Read'),[Text.Encoding]::UTF8)
                    try {
                        $writer.WriteLine($line)
                        $writer.WriteLine('Conta atual em %LOCALAPPDATA%\WinForge-Apps.log e %LOCALAPPDATA%\WinForge-Apps.state.json')
                        $writer.WriteLine('Fila de programas em %SystemRoot%\Temp\WinForge_Setup*.log')
                    } finally { $writer.Dispose() }
                    Write-AppResult "Resumo em $path"
                } catch { Write-AppResult ("Não foi possível publicar o resumo na pasta Temp do Windows. " + $_.Exception.Message) }
            }

            function Invoke-AppPlan {
                $pending = @($families | Where-Object { $results[$_] -in @('pendente','falha') })
                if ($pending.Count -eq 0) { return }
                Save-AppState 'em andamento'
                Import-Module "$PSHOME\Modules\Appx\Appx.psd1" -ErrorAction Stop
                $packages = @{}
                foreach ($item in @(Appx\Get-AppxPackage -PackageTypeFilter Main -ErrorAction Stop)) {
                    if ($item.PackageFamilyName -in $pending) { $packages[$item.PackageFamilyName] += @($item) }
                }
                # Persista ausências em lote. Só uma remoção precisa de gravação imediata.
                foreach ($family in $pending) {
                    if (-not $packages.ContainsKey($family)) { $results[$family] = 'ausente' }
                }
                Save-AppState 'em andamento'
                foreach ($family in $pending) {
                    if (-not $packages.ContainsKey($family)) { continue }
                    $matchesForFamily = @($packages[$family] | Where-Object {
                        $_.PackageFamilyName -eq $family -and $_.PackageFullName -and
                            $_.IsFramework -is [bool] -and $_.IsResourcePackage -is [bool] -and $_.NonRemovable -is [bool] -and
                            -not $_.IsFramework -and -not $_.IsResourcePackage -and -not $_.NonRemovable
                    })
                    if ($matchesForFamily.Count -ne $packages[$family].Count) {
                        $results[$family] = 'preservado'
                        Write-AppResult "Preservado por proteção ou metadados incompletos: $family"
                    } else {
                        try {
                            foreach ($app in $matchesForFamily) {
                                Appx\Remove-AppxPackage -Package $app.PackageFullName -ErrorAction Stop
                                Write-AppResult ("Removido: " + $app.PackageFullName)
                            }
                            $results[$family] = 'removido'
                        } catch {
                            $results[$family] = 'falha'
                            Write-AppResult ("Falha: " + $family + " - " + $_.Exception.Message)
                        }
                    }
                    Save-AppState 'em andamento'
                }
            }

            if ($Status) {
                Read-AppState | ConvertTo-Json -Depth 4
                exit 0
            }
            $mutex = $null
            $acquired = $false
            $loaded = $false
            $exitCode = 1
            try {
                if (-not [IO.File]::Exists($statePath)) { Save-AppState 'pendente' -Initial }
                $mutex = [Threading.Mutex]::new($false, 'Local\WinForge-FirstSignIn-v1')
                try { $acquired = $mutex.WaitOne(60000) }
                catch [Threading.AbandonedMutexException] {
                    $acquired = $true
                    Write-AppResult 'Sessão interrompida. Relendo o último estado salvo.'
                }
                if (-not $acquired) { throw 'Fila de programas ocupada por mais de 60 s. Nenhum aplicativo foi alterado nesta tentativa.' }
                $null = Read-AppState
                $loaded = $true
                Invoke-AppPlan
                $phase = if ($results.Values -contains 'falha') { 'com falhas' } else { 'concluido' }
                Save-AppState $phase
                Write-Summary $phase
                if ($phase -eq 'concluido') { $exitCode = 0 }
            } catch {
                Write-AppResult ("Conferência interrompida. " + $_.Exception.Message)
                if ($loaded) {
                    try { Save-AppState 'interrompido' }
                    catch { Write-AppResult ("Falha ao salvar estado de interrupção. " + $_.Exception.Message) }
                    Write-Summary 'interrompido'
                }
            } finally {
                if ($exitCode -ne 0) {
                    Write-AppResult 'Consulte %SystemRoot%\WinForge\FirstSignInApps.ps1 com -Status ou execute sem parâmetros para retomar na mesma conta.'
                }
                if ($null -ne $mutex) {
                    try { if ($acquired) { $mutex.ReleaseMutex() } }
                    finally { $mutex.Dispose() }
                }
            }
            exit $exitCode
            """;
    }

    internal static async Task WriteAsync(string mount, TweakDefinition? pins, PackageDefinition[] apps, CancellationToken ct,
        string[]? families = null)
    {
        ct.ThrowIfCancellationRequested();
        bool hasApps = apps.Length > 0 || families is { Length: > 0 };
        if (pins == null && !hasApps) return;
        var directory = OfflineRegistry.VerifiedPath(mount, RelativeRoot);
        Directory.CreateDirectory(directory);
        if (pins != null)
            await WriteFileAsync(Path.GetFileName(Catalog.StartLayoutPath),
                pins.TechnicalImplementation.WriteFiles![Catalog.StartLayoutPath], new UTF8Encoding(false));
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
