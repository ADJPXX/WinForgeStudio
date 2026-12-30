using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public sealed partial class StudioViewModel
{
    private readonly Choice oneDrive;
    private readonly Choice[] references;
    private readonly List<Choice> staged = [];
    private EditionInventory? inventory;
    // Apenas dados da cópia privada desta sessão. Nunca guardar seleções nem handles.
    private readonly Dictionary<EditionRow, EditionInventory> scans = [];
    [ObservableProperty] private string appFilter = "";

    private bool HasOneDrive => inventory?.Apps.OneDriveInstallers.Count > 0;
    public bool ShowAdvanced => KindIndex is > 0 and < 5;
    private const int ImageOnly = 10, StartMenu = 11;
    public bool ShowPromotionSelection => KindIndex is 0 or Promotions;
    public bool ShowUnlock => KindIndex is 3 or 4;
    public string ComponentCount => HasProfileApps ? $"{profileApps.Length + pendingFamilies.Length} itens do JSON  •  Imagem ainda não conferida" :
        inventory is null ? "Escolha a edição e abra Apps da ISO para consultar os aplicativos." :
        (inventory.Apps.Apps.Count == 0 && inventory.Apps.Warning != null
            ? "Appx sem confirmação" : $"{inventory.Apps.Apps.Count} Appx provisionados") +
        (HasOneDrive ? "   •   OneDrive desktop" : "") +
        (inventory.Apps.StagedApps.Count == 0 ? "" : $"   •   {inventory.Apps.StagedApps.Count} por manifesto") +
        (inventory.Apps.SystemApps.Count == 0 ? "" : $"   •   {inventory.Apps.SystemApps.Count} do sistema") +
        (inventory.Apps.DesktopApps.Count == 0 ? "" : $"   •   {inventory.Apps.DesktopApps.Count} Win32") +
        (inventory.Apps.StartEntries.Count == 0 ? "" : $"   •   {inventory.Apps.StartEntries.Count} no Iniciar") +
        (inventory.Apps.Warning == null ? "" : "   •   Leitura parcial");
    public string EditionTitle => Primary?.Data.Name ?? "Abra uma imagem para começar";
    public string InventoryNote
    {
        get
        {
            if (ShowPromotions) return "Ajuste os atalhos do Iniciar e escolha o que remover na primeira entrada de cada conta.";
            if (HasProfileApps) return "Edite as remoções agora. Conferir apps monta a imagem para verificar os pacotes antes da geração.";
            if (inventory == null) return Primary == null
                ? "Escolha uma ISO, WIM ou ESD em Imagem. A leitura dos aplicativos é automática."
                : "Aguarde a leitura. Se foi interrompida, use Atualizar apps.";
            var ids = Components.Concat(staged).Select(c => c.Help.Id).ToHashSet();
            var missing = new List<string>();
            if (!ids.Contains("appx-microsoft-copilot")) missing.Add("Copilot");
            if (!HasOneDrive && !Components.Concat(staged).Any(row => row.Group == "Appx" &&
                    row.Label.Contains("OneDrive", StringComparison.OrdinalIgnoreCase))) missing.Add("OneDrive");
            if (!ids.Contains("appx-clipchamp")) missing.Add("Clipchamp");
            string note = missing.Count == 0 ? "" :
                "Sem detecção confirmada de " + string.Join(", ", missing) + ". Alguns apps chegam após a instalação.";
            if (inventory.Apps.Warning != null)
                note = ("Veja no log quais origens ficaram pendentes. " + note).TrimEnd();
            return note;
        }
    }
    public string ListMessage
    {
        get
        {
            if (ShowInstalled) return InstalledSummary;
            if (KindIndex == FirstAccess) return ComponentList.Any()
                ? "Conferir no primeiro acesso de cada conta. O DISM só remove famílias confirmadas na imagem."
                : "Nenhuma família de aplicativo com estes filtros.";
            if (ShowPromotions) return ComponentList.Any()
                ? "Escolhas para novas contas. A lista inclui apps que podem chegar depois da instalação."
                : "Nenhuma opção com estes filtros.";
            if (KindIndex == 5) return ComponentList.Any()
                ? "Somente consulta. Estes itens ainda não foram identificados na edição." : "Nenhuma referência com estes filtros.";
            if (KindIndex == 0)
            {
                var rows = ComponentList;
                if (!rows.Any()) return "Nenhum aplicativo com estes filtros.";
                int catalog = rows.Count(c => c.Item is PackageDefinition);
                if (HasProfileApps) return $"{rows.Count(c => c.Group == "ProfileApp")} do perfil a conferir  •  {catalog} do catálogo";
                int shortcuts = rows.Count(c => c.Item is StartEntry);
                int detected = rows.Count() - catalog - shortcuts;
                return inventory == null
                    ? $"{catalog} no catálogo  •  Abra uma imagem para verificar a edição."
                    : $"{detected} na imagem  •  {shortcuts} no Iniciar  •  {catalog} do catálogo sem instalação confirmada";
            }
            if (Primary == null && inventory == null) return "Abra uma imagem para consultar esta categoria.";
            if (KindIndex is 1 or 2 or 3 && inventory?.Other == null)
                return "Clique em Ler recursos e pacotes para consultar esta categoria.";
            if (HasProfileApps) return "Use Conferir apps para consultar os aplicativos presentes na imagem.";
            if (inventory == null) return "Aguardando a leitura da edição.";
            if (!ComponentList.Any()) return "Nenhum resultado com estes filtros.";
            return KindIndex == StartMenu ? "Atalhos e fixados podem abrir sites ou a Store. A instalação não é garantida." : "";
        }
    }

    private int Priority(Choice row)
    {
        if (ShowPromotions && row.Item is TweakDefinition) return Array.IndexOf(appSettings, row);
        if (KindIndex is 0 or Promotions)
        {
            string id = row.Item is PackageDefinition app ? app.Id : row.Help.Id;
            int suggestion = Array.IndexOf(Suggestions, id);
            if (suggestion >= 0) return ShowPromotions ? 10 + suggestion : suggestion - Suggestions.Length - 1;
            if (row.Group == "ProfileApp") return -1;
            if (row.Item is PackageDefinition || row.Group == "FirstSignInFamily") return 20;
        }
        return row.Help.Id switch
        {
            "appx-microsoft-copilot" => 0,
            "priv-remove-onedrive" => 1,
            "appx-clipchamp" => 2,
            _ => row.Item is Component { Kind: "Appx" } ? 3 : row.Group == "Appx" ? 4 : 5
        };
    }

    private IEnumerable<Choice> Unconfirmed()
    {
        var detected = Components.Concat(staged).Select(c => c.Help.Id).ToHashSet();
        return references.Where(row => !detected.Contains(row.Help.Id));
    }

    // Um pacote confirmado mantém a identidade completa do DISM e sua seleção original.
    // Nunca deduplicar por título, nome de atalho ou semelhança entre fornecedores.
    private IEnumerable<Choice> AppCatalogRemainder()
    {
        var represented = Components.Concat(staged).Concat(profileApps).Select(c => c.Help.Id).ToHashSet();
        foreach (var option in firstSignIn)
            if (represented.Add(((PackageDefinition)option.Item).Id)) yield return option;
        foreach (var reference in references)
            if (reference.Group == "Appx" && represented.Add(reference.Help.Id)) yield return reference;
    }

    // A lista e o aviso de lista vazia consultam o mesmo conjunto já ordenado.
    private Choice[]? filteredComponents;
    public IEnumerable<Choice> ComponentList => filteredComponents ??= FilterComponents().ToArray();

    private IEnumerable<Choice> FilterComponents()
    {
        if (ShowInstalled) return FilterInstalledApps();
        IEnumerable<Choice> rows = Components.Concat(staged);
        if (HasOneDrive) rows = rows.Append(oneDrive);
        string text = SearchIndex.Normalize(AppFilter.Trim());
        if (KindIndex == 5) rows = Unconfirmed();
        if (ShowPromotions) rows = appSettings.Concat(SignInChoices);
        if (KindIndex == FirstAccess) rows = SignInChoices;
        if (KindIndex == 0) rows = rows.Concat(profileApps).Concat(AppCatalogRemainder());
        return rows.Where(row => Accept(row.Help) && (KindIndex switch
            {
                1 => row.Group == "Feature",
                2 => row.Group == "Capability",
                3 => row.Group == "Package",
                4 or 5 or Promotions or FirstAccess => true,
                7 => (row.Group == "Appx" || row == oneDrive) && row.Available,
                8 => row.Group == "SystemApps",
                9 => row.Group == "Win32" || row == oneDrive,
                ImageOnly => row.Group is "Appx" or "SystemApps" or "Win32" || row == oneDrive,
                StartMenu => row.Group == "Start",
                _ => row.Group is "Appx" or "SystemApps" or "Win32" or "FirstSignIn" or "Start" or "ProfileApp" || row == oneDrive
            }) && (text.Length == 0 || MatchesApp(row, text)))
            .OrderBy(Priority).ThenBy(row => row.Label, StringComparer.CurrentCultureIgnoreCase);
    }

    private bool MatchesApp(Choice row, string text)
    {
        // As descrições de outras fichas podem citar o app buscado nas dependências.
        // Na visão geral, procure as sugestões por nome, apelido e identidade técnica.
        return KindIndex == 0 && row.Item is PackageDefinition app
            ? SearchIndex.For(row.Help).MatchesNameOrKeyword(text) || app.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
            : SearchIndex.For(row.Help).Contains(text);
    }

    partial void OnAppFilterChanged(string value)
    {
        filteredComponents = null;
        OnPropertyChanged(nameof(ComponentList));
        OnPropertyChanged(nameof(ListMessage));
    }

    private void ResetAppFilters()
    {
        KindIndex = RiskIndex = 0;
        AppFilter = "";
    }

    private void NotifyInventory()
    {
        foreach (var name in new[] { nameof(ComponentCount), nameof(InventoryNote), nameof(EditionTitle), nameof(ScanAppsLabel),
            nameof(ShowAdvanced), nameof(ShowUnlock), nameof(ShowPromotionSelection), nameof(ShowInstalled), nameof(ShowImageTools),
            nameof(ListMessage), nameof(ShowPromotions), nameof(PromotionsButton), nameof(ShowAppSelection) })
            OnPropertyChanged(name);
    }

    private void ResetInventory()
    {
        filteredComponents = null;
        searchRows = null;
        inventory = null;
        profileApps = pendingFamilies = [];
        waitingForMedia = null;
        Components.Clear();
        staged.Clear();
        observedExclusions = [];
        UpdateExclusionHints();
        oneDrive.SetHint(oneDrive.Help.Subcategory);
        ResetAppFilters();
        NotifyInventory();
        Filter();
    }

    internal void SetInventory(EditionInventory result, Component[]? matchedProfile = null,
        IEnumerable<string>? matchedFamilies = null)
    {
        // Só reutilizar escolhas da mesma edição e de identidades exatas ainda disponíveis.
        var previous = (matchedProfile ?? Components.Where(c => c.Selected).Select(c => (Component)c.Item))
            .Select(c => (c.Kind, c.Name, c.Active)).ToHashSet();
        var entries = new List<Choice>();
        foreach (var item in result.Components)
        {
            var help = Catalog.Package(item.Kind, item.Name, item.Technical);
            string action = item.Locked ? "Protegido" : !item.Active ? "Ativar" : item.Kind == "Feature" ? "Desativar" : "Remover";
            string hint = item.Kind == "Appx" ? $"Appx provisionado  •  {action}" : $"{item.Kind}  •  {item.State}  →  {action}";
            if (item.Kind == "Appx" && !help.HasMetadata)
                help = help with { Title = item.Name.Split('_', 2)[0] };
            var signIn = item.Kind == "Appx" ? firstSignInById.GetValueOrDefault(help.Id) : null;
            if (signIn?.Item is PackageDefinition definition && !AppExclusions.MatchesPackage(definition, item.Name))
            {
                signIn = null;
                hint = "Appx • publicador diferente do catálogo • " + item.Name;
                help = help with { Risk = Risk.Advanced,
                    Risks = "Identidade diferente da família catalogada. Confira o publicador antes de remover. " + help.Risks };
            }
            entries.Add(new Choice(item, help, item.Kind, hint, Changed)
            {
                SignInOption = signIn,
                Available = !item.Locked && (item.Kind != "Package" || Unlock.Selected)
            });
        }
        var observed = result.Apps.StagedApps.Select(id => ManifestRow(id, false))
            .Concat(result.Apps.SystemApps.Select(id => ManifestRow(id, true)))
            .Concat(result.Apps.DesktopApps.Select(DesktopRow))
            .Concat(result.Apps.StartEntries.Select(StartRow)).ToArray();

        // Dois idiomas ou arquiteturas podem compartilhar a mesma ficha e o mesmo título.
        foreach (var group in entries.Concat(observed).GroupBy(c => c.Label, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() < 2) continue;
            foreach (var row in group)
            {
                var identity = row.Item switch
                {
                    Component component => component.Name,
                    DesktopApp app => app.Key,
                    StartEntry start => start.Identity ?? start.RelativePath,
                    _ => (string)row.Item
                };
                row.SetHint($"{row.Hint}  •  {identity}");
            }
        }

        filteredComponents = null;
        profileApps = pendingFamilies = [];
        inventory = result;
        var batching = batch;
        batch = true;
        try
        {
            Components.Clear();
            Components.AddRange(entries);
            foreach (var row in entries.Where(row => row.Available))
            {
                var item = (Component)row.Item;
                row.Selected = previous.Remove((item.Kind, item.Name, item.Active));
            }
            if (!batching && previous.Count > 0)
                Log.Report(new("Aplicativos", $"{previous.Count} seleção(ões) indisponíveis após a nova leitura. Confira a revisão."));
            staged.Clear();
            staged.AddRange(observed);
            var selectedFamilies = (matchedFamilies ?? observedExclusions.Where(c => c.Selected)
                .Select(c => (string)c.Item)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            observedExclusions = AppExclusions.ObservedFamilies(result.Apps).Select(ObservedExclusion).ToArray();
            foreach (var row in observedExclusions) row.Selected = selectedFamilies.Remove((string)row.Item);
            if (!batching && selectedFamilies.Count > 0)
                Log.Report(new("Primeiro acesso", $"{selectedFamilies.Count} família(s) não confirmada(s) após atualizar a edição."));
            UpdateExclusionHints();
            oneDrive.SetHint(HasOneDrive ? "Instalador de desktop  •  " + string.Join(" e ",
                result.Apps.OneDriveInstallers.Select(p => Path.GetFileName(Path.GetDirectoryName(p)))) : oneDrive.Help.Subcategory);
        }
        finally { batch = batching; }
        if (result.Apps.Warning is { } warning) Log.Report(new("Aviso do inventário", warning));
        NotifyInventory();
        Filter();
        Refresh();
    }

    private void EnsureAppsVisible()
    {
        if (View != 1 || KindIndex is 5 or FirstAccess || ShowPromotions || ShowInstalled || HasProfileApps ||
            !HasSource || Primary == null || !Idle || batch || inventory != null) return;
        _ = RunAsync("Ler aplicativos da edição", ReadAppsAsync);
    }

    private async Task<EditionInventory> ScanAsync(EditionRow edition, bool advanced, CancellationToken token,
        bool force = false)
    {
        token.ThrowIfCancellationRequested();
        bool canCache = session.Source?.Media != null;
        if (!force && canCache && scans.TryGetValue(edition, out var cached) && (!advanced || cached.Other != null))
        {
            Log.Report(new("Inventário", "Reutilizando leitura da sessão • " + edition.Label));
            return cached;
        }
        Log.Report(new("Ler aplicativos", edition.Label));
        var scan = await Task.Run(() => session.InspectEditionAsync(edition.Data.Index, advanced, token), token);
        token.ThrowIfCancellationRequested();
        if (canCache)
        {
            if (!advanced && scans.TryGetValue(edition, out var previous)) scan = scan with { Other = previous.Other };
            if (scan.Apps.Warning == null) scans[edition] = scan;
            else scans.Remove(edition);
        }
        return scan;
    }

    private Task ReadAppsAsync(CancellationToken token) => ReadAppsAsync(token, false);

    private async Task ReadAppsAsync(CancellationToken token, bool force)
    {
        var edition = Primary ?? throw new InvalidOperationException("Abra uma imagem primeiro.");
        var scan = await ScanAsync(edition, NeedsFullInventory, token, force);
        if (edition != Primary) return;
        if (!AcceptInspection(scan with { Other = scan.Other ?? inventory?.Other }, token)) return;
        if (force && ShowAdvanced) ResetAppFilters();
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task ScanAppsAsync() => RunAsync(ScanAppsLabel, async token =>
    {
        if (Primary == null)
        {
            if (dialogs.Open(ImageFilter).FirstOrDefault() is not string image) return;
            await OpenImageAsync(image, token);
        }
        await ReadAppsAsync(token, !HasProfileApps);
    });

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task InspectAsync() => RunAsync("Ler recursos e pacotes", async token =>
    {
        var edition = Primary ?? throw new InvalidOperationException("Abra uma imagem primeiro.");
        var scan = await ScanAsync(edition, true, token, force: true);
        if (edition != Primary) return;
        if (!AcceptInspection(scan, token)) return;
        RiskIndex = 0;
        AppFilter = "";
        if (KindIndex is <= 0 or 5) KindIndex = 1;
    });
}
