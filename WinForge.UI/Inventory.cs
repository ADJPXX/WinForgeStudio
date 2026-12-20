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
    public bool ShowInventoryList => HasSource || KindIndex == 5 || ShowPromotions;
    public bool ShowInventoryStart => !ShowInventoryList;
    public string CatalogButton => KindIndex == 5 ? "Ver detectados" : "Ver catálogo";
    public bool ShowUnlock => KindIndex is 3 or 4;
    public string ComponentCount => inventory is null ? "Escolha a edição e abra Apps da ISO para consultar os aplicativos." :
        (inventory.Apps.Apps.Count == 0 && inventory.Apps.Warning != null
            ? "Appx sem confirmação" : $"{inventory.Apps.Apps.Count} Appx provisionados") +
        (HasOneDrive ? "   •   OneDrive desktop" : "") +
        (inventory.Apps.StagedApps.Count == 0 ? "" : $"   •   {inventory.Apps.StagedApps.Count} por manifesto") +
        (inventory.Apps.SystemApps.Count == 0 ? "" : $"   •   {inventory.Apps.SystemApps.Count} do sistema") +
        (inventory.Apps.DesktopApps.Count == 0 ? "" : $"   •   {inventory.Apps.DesktopApps.Count} Win32");
    public string EditionTitle => Primary?.Data.Name ?? "Abra uma imagem para começar";
    public string InventoryNote
    {
        get
        {
            if (ShowPromotions) return "Ajuste os atalhos do Iniciar e escolha o que remover na primeira entrada de cada conta.";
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
                note = ("Leitura parcial. Veja o log. " + note).TrimEnd();
            return note;
        }
    }
    public string ListMessage
    {
        get
        {
            if (ShowPromotions) return ComponentList.Any()
                ? "Escolhas para novas contas. A lista inclui apps que podem chegar depois da instalação."
                : "Nenhuma opção com estes filtros.";
            if (KindIndex == 5) return ComponentList.Any()
                ? "Somente consulta. Estes itens ainda não foram identificados na edição." : "Nenhuma referência com estes filtros.";
            if (Primary == null) return "";
            if (KindIndex is 1 or 2 or 3 && inventory?.Other == null)
                return "Clique em Ler recursos e pacotes para consultar esta categoria.";
            if (inventory == null || ComponentList.Any()) return "";
            if (KindIndex == 0 && AppFilter.Trim().Length > 0)
                return "Sem detecção com estes filtros. Consulte Iniciar e promoções para apps que chegam depois.";
            return KindIndex == 0 && !inventory.Apps.Apps.Any() && !staged.Any() && !HasOneDrive
                ? "Nenhum aplicativo identificado. Consulte o log para conferir o resultado da leitura."
                : "Nenhum resultado com estes filtros.";
        }
    }

    private int Priority(Choice row) => row.Help.Id switch
    {
        _ when ShowPromotions && row.Item is TweakDefinition => Array.IndexOf(appSettings, row),
        _ when row.Group == "FirstSignIn" => PromotionPriority(((PackageDefinition)row.Item).Id),
        _ when row.Group == "FirstSignInFamily" => 20,
        "appx-microsoft-copilot" => 0,
        "priv-remove-onedrive" => 1,
        "appx-clipchamp" => 2,
        _ => row.Item is Component { Kind: "Appx" } ? 3 : row.Group == "Appx" ? 4 : 5
    };

    private static int PromotionPriority(string id)
    {
        int position = Array.IndexOf(Suggestions, id);
        return position < 0 ? 20 : 10 + position;
    }

    private IEnumerable<Choice> Unconfirmed()
    {
        var detected = Components.Concat(staged).Select(c => c.Help.Id).ToHashSet();
        return references.Where(row => !detected.Contains(row.Help.Id));
    }

    [RelayCommand]
    private void ToggleCatalog()
    {
        KindIndex = KindIndex == 5 ? 0 : 5;
        Inspector = Guide.Inventory;
        RiskIndex = 0;
        AppFilter = "";
        EnsureAppsVisible();
    }

    public IEnumerable<Choice> ComponentList
    {
        get
        {
            IEnumerable<Choice> rows = Components.Concat(staged);
            if (HasOneDrive) rows = rows.Append(oneDrive);
            string text = SearchIndex.Normalize(AppFilter.Trim());
            if (KindIndex == 5) rows = Unconfirmed();
            if (ShowPromotions) rows = appSettings.Concat(SignInChoices);
            // Mostrar também a opção condicional ao pesquisar um nome na lista de aplicativos.
            if (KindIndex == 0 && text.Length > 0 && inventory != null)
            {
                var confirmed = Components.Select(row => row.Help.Id).ToHashSet();
                rows = rows.Concat(firstSignIn.Where(row => row.Item is PackageDefinition app && !confirmed.Contains(app.Id) &&
                    SearchIndex.Normalize(app.Title).Contains(text, StringComparison.OrdinalIgnoreCase)));
            }
            return rows.Where(row => Accept(row.Help) && (KindIndex switch
                {
                    1 => row.Group == "Feature",
                    2 => row.Group == "Capability",
                    3 => row.Group == "Package",
                    4 or 5 or Promotions => true,
                    7 => (row.Group == "Appx" || row == oneDrive) && row.Available,
                    8 => row.Group == "SystemApps",
                    9 => row.Group == "Win32" || row == oneDrive,
                    _ => row.Group is "Appx" or "SystemApps" or "Win32" or "FirstSignIn" || row == oneDrive
                }) && (text.Length == 0 || SearchIndex.For(row.Help).Contains(text)))
                .OrderBy(Priority).ThenBy(row => row.Label, StringComparer.CurrentCultureIgnoreCase);
        }
    }

    partial void OnAppFilterChanged(string value)
    {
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
        foreach (var name in new[] { nameof(ComponentCount), nameof(InventoryNote), nameof(EditionTitle),
            nameof(ShowAdvanced), nameof(ShowUnlock), nameof(ShowInventoryList), nameof(ShowInventoryStart),
            nameof(ListMessage), nameof(CatalogButton), nameof(ShowPromotions), nameof(PromotionsButton), nameof(ShowAppSelection) })
            OnPropertyChanged(name);
    }

    private void ResetInventory()
    {
        searchRows = null;
        inventory = null;
        Components.Clear();
        staged.Clear();
        observedExclusions = [];
        UpdateExclusionHints();
        oneDrive.SetHint(oneDrive.Help.Subcategory);
        ResetAppFilters();
        NotifyInventory();
        Filter();
    }

    internal void SetInventory(EditionInventory result)
    {
        // Só reutilizar escolhas da mesma edição e de identidades exatas ainda disponíveis.
        var previous = Components.Where(c => c.Selected).Select(c => (Component)c.Item)
            .Select(c => (c.Kind, c.Name, c.Active)).ToHashSet();
        var entries = new List<Choice>();
        foreach (var item in result.Components)
        {
            var help = Catalog.Package(item.Kind, item.Name, item.Technical);
            string action = item.Locked ? "Protegido" : !item.Active ? "Ativar" : item.Kind == "Feature" ? "Desativar" : "Remover";
            string hint = item.Kind == "Appx" ? $"Appx provisionado  •  {action}" : $"{item.Kind}  •  {item.State}  →  {action}";
            if (item.Kind == "Appx" && !help.HasMetadata)
                help = help with { Title = item.Name.Split('_', 2)[0] };
            entries.Add(new Choice(item, help, item.Kind, hint, Changed)
            {
                Available = !item.Locked && (item.Kind != "Package" || Unlock.Selected)
            });
        }
        var observed = result.Apps.StagedApps.Select(id => ManifestRow(id, false))
            .Concat(result.Apps.SystemApps.Select(id => ManifestRow(id, true)))
            .Concat(result.Apps.DesktopApps.Select(DesktopRow)).ToArray();

        // Dois idiomas ou arquiteturas podem compartilhar a mesma ficha e o mesmo título.
        foreach (var group in entries.Concat(observed).GroupBy(c => c.Label, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() < 2) continue;
            foreach (var row in group)
            {
                var identity = row.Item switch { Component component => component.Name, DesktopApp app => app.Key, _ => (string)row.Item };
                row.SetHint($"{row.Hint}  •  {identity}");
            }
        }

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
            var selectedFamilies = observedExclusions.Where(c => c.Selected)
                .Select(c => (string)c.Item).ToHashSet(StringComparer.OrdinalIgnoreCase);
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
        if (View != 1 || KindIndex == 5 || ShowPromotions || !HasSource || Primary == null || !Idle || batch || inventory != null) return;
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
        var scan = await ScanAsync(edition, false, token, force);
        if (edition != Primary) return;
        SetInventory(scan with { Other = scan.Other ?? inventory?.Other });
        ResetAppFilters();
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task ScanAppsAsync() => RunAsync("Atualizar aplicativos", token => ReadAppsAsync(token, true));

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task InspectAsync() => RunAsync("Ler recursos e pacotes", async token =>
    {
        var edition = Primary ?? throw new InvalidOperationException("Abra uma imagem primeiro.");
        var scan = await ScanAsync(edition, true, token, force: true);
        if (edition != Primary) return;
        SetInventory(scan);
        RiskIndex = 0;
        AppFilter = "";
        if (KindIndex is <= 0 or 5) KindIndex = 1;
    });
}
