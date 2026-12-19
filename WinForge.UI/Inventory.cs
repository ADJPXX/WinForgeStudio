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
    public bool ShowInventoryList => HasSource || KindIndex == 5;
    public bool ShowInventoryStart => !ShowInventoryList;
    public string CatalogButton => KindIndex == 5 ? "Ver detectados" : "Ver catálogo";
    public bool ShowUnlock => KindIndex is 3 or 4;
    public string ComponentCount => inventory is null ? "Escolha a edição e abra Apps da ISO para consultar os aplicativos." :
        (inventory.Apps.Apps.Count == 0 && inventory.Apps.Warning != null
            ? "Appx sem confirmação" : $"{inventory.Apps.Apps.Count} Appx provisionados") +
        (HasOneDrive ? "   •   OneDrive desktop" : "") +
        (staged.Count == 0 ? "" : $"   •   {staged.Count} só para consulta");
    public string EditionTitle => Primary?.Data.Name ?? "Abra uma imagem para começar";
    public string InventoryNote
    {
        get
        {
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
            if (KindIndex == 5) return ComponentList.Any()
                ? "Somente consulta. Estes itens ainda não foram identificados na edição." : "Nenhuma referência com estes filtros.";
            if (Primary == null) return "";
            if (KindIndex is 1 or 2 or 3 && inventory?.Other == null)
                return "Clique em Ler recursos e pacotes para consultar esta categoria.";
            if (inventory == null || ComponentList.Any()) return "";
            return KindIndex == 0 && !inventory.Apps.Apps.Any() && !staged.Any() && !HasOneDrive
                ? "Nenhum aplicativo identificado. Consulte o log para conferir o resultado da leitura."
                : "Nenhum resultado com estes filtros.";
        }
    }

    private static int Priority(Choice row) => row.Help.Id switch
    {
        "appx-microsoft-copilot" => 0,
        "priv-remove-onedrive" => 1,
        "appx-clipchamp" => 2,
        _ => row.Item is Component { Kind: "Appx" } ? 3 : row.Group == "Appx" ? 4 : 5
    };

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
            if (KindIndex == 5) rows = Unconfirmed();
            string text = SearchIndex.Normalize(AppFilter.Trim());
            return rows.Where(row => Accept(row.Help) && (KindIndex switch
                {
                    1 => row.Group == "Feature",
                    2 => row.Group == "Capability",
                    3 => row.Group == "Package",
                    4 or 5 => true,
                    _ => row.Group == "Appx" || row == oneDrive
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
            nameof(ListMessage), nameof(CatalogButton) })
            OnPropertyChanged(name);
    }

    private void ResetInventory()
    {
        searchRows = null;
        inventory = null;
        Components.Clear();
        staged.Clear();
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
        var observed = result.Apps.StagedApps.Select(id =>
        {
            var help = Catalog.Package("Appx", id, "Bloqueado pelo WinForge. Apenas arquivos na imagem.\n" +
                $@"Program Files\WindowsApps\{id}\AppxManifest.xml") with { Category = "Arquivos na imagem" };
            return new Choice(id, help, "Appx", "Apenas arquivos  •  Somente leitura", Changed) { Available = false };
        }).ToArray();

        // Dois idiomas ou arquiteturas podem compartilhar a mesma ficha e o mesmo título.
        foreach (var group in entries.Concat(observed).GroupBy(c => c.Label, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() < 2) continue;
            foreach (var row in group)
            {
                var identity = row.Item is Component component ? component.Name : (string)row.Item;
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
        if (View != 1 || KindIndex == 5 || !HasSource || Primary == null || !Idle || batch || inventory != null) return;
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
