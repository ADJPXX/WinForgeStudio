global using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public sealed partial class StudioViewModel : ObservableObject
{
    private readonly IStudioSession session;
    private readonly Dialogs dialogs;
    public ConsoleModel Log { get; }
    public Section[] Nav { get; } =
    [
        new("Imagem", "disc", "Escolha a origem e as edições que entram na sua mídia."),
        new("Apps da ISO", "grid", "Confira a origem de cada aplicativo antes de marcar a remoção."),
        new("Ajustes", "sliders", "Defina preferências da máquina e dos novos usuários."),
        new("Serviços", "services", "Marque os serviços que receberão um novo tipo de inicialização."),
        new("Programas", "box", "Incorpore instaladores e defina a sequência de execução."),
        new("Instalação", "monitor", "Configure as respostas do Windows Setup e confira o XML."),
        new("Integrações", "chip", "Adicione drivers e atualizações à imagem offline."),
        new("Perfis", "profiles", "Compare os presets ou reutilize sua seleção em JSON."),
        new("Construir", "build", "Revise o plano e escolha um novo arquivo de destino.")
    ];
    public List<Choice> Tweaks { get; }
    public List<Choice> Services { get; }
    public List<Choice> Components { get; } = [];
    public List<ProfileRow> Presets { get; }
    public List<AppRow> SoftwareCatalog { get; } = Provision.Catalog.Select(a => new AppRow(a)).ToList();
    private readonly BatchCollection<QueueRow> programRows = [];
    private readonly BatchCollection<Integration> integrationRows = [];
    public ObservableCollection<QueueRow> Queue => programRows;
    public ObservableCollection<Integration> Integrations => integrationRows;
    private SetupOptions setup = new();
    private List<Field> fields = [];
    public IEnumerable<Field> Options => fields.Where(f => !f.Help.Category.StartsWith("Programas"));
    public IEnumerable<Field> AppOptions => fields.Except(Options);
    public string[] Risks { get; } = ["Todos os riscos", "Seguro", "Moderado", "Avançado"];
    public string[] Categories { get; }
    public string[] Kinds { get; } = ["Todos os aplicativos", "Recursos opcionais", "Recursos sob demanda", "Pacotes do sistema",
        "Imagem e recursos", "Só no catálogo", "Iniciar e promoções", "Apps removíveis", "Apps do sistema", "Programas Win32",
        "Só na imagem", "Atalhos e fixados", "Windows instalado", "Primeiro acesso"];
    public Choice Compression { get; }
    public Choice Split { get; }
    public string[] Writers { get; } = ["Automático", "IMAPI2 do Windows", "Oscdimg do ADK"];
    [ObservableProperty] private int writerIndex;
    [ObservableProperty] private string volumeLabel = "WINFORGE";
    partial void OnWriterIndexChanged(int value) => Product = PreviewText = null;
    partial void OnVolumeLabelChanged(string value) => Product = PreviewText = null;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreview))]
    private string? previewText;
    public bool HasPreview => PreviewText != null;
    public Choice Prompt { get; }
    public Choice Unlock { get; }
    private bool batch;

    [ObservableProperty] private Help inspector = Guide.Source;
    [ObservableProperty] private int page;
    [ObservableProperty] private string query = "";
    [ObservableProperty] private int riskIndex;
    [ObservableProperty] private int categoryIndex;
    [ObservableProperty] private int kindIndex;
    [ObservableProperty] private string? product;
    [ObservableProperty] private EditionRow[] editions = [];
    [ObservableProperty] private EditionRow[] boots = [];
    [ObservableProperty] private EditionRow? primary;
    [ObservableProperty] private EditionRow? boot;
    [ObservableProperty] private string? featureSource;
    public int View => string.IsNullOrWhiteSpace(Query) ? Math.Max(0, Page) : 9;
    public string Heading => View == 9 ? "Resultados" : View == 0 ? "Imagem do Windows" : Nav[View].Name;
    public string Caption => View == 9 ? "Pesquisa no catálogo, na descrição técnica e nas consequências." : Nav[View].Caption;
    public bool HasSource => session.Source != null;
    public bool NeedsSource => !HasSource;
    public bool IsStart => View == 0 && NeedsSource;
    public bool HasIso => session.Source?.Media != null;
    public string FileLabel => session.Source is { } src ? Path.GetFileName(src.Original) : "Nenhuma imagem aberta";
    public string SourceTitle => HasSource ? FileLabel : "Abra uma imagem do Windows";
    public string SourceInfo => HasSource ? session.Source!.Original : "Selecione uma ISO oficial ou um arquivo WIM ou ESD do Windows 10 ou 11.";
    public string SourceButton => HasSource ? "Trocar imagem" : "Abrir imagem";
    public bool HasQueue => Queue.Count != 0;
    public bool HasIntegrations => Integrations.Count != 0;
    public bool IsLoaded => Product != null;
    private int? ImageBuild => Version.TryParse(Primary?.Data.Version, out var version) && version.Build > 0
        ? version.Build : null;
    private bool Compatible(Help help) => Primary == null ||
        Version.TryParse(Primary.Data.Version, out var version) &&
        Catalog.SupportsBuild(help, version, string.IsNullOrWhiteSpace(Primary.Data.EditionId)
            ? Primary.Data.Name : Primary.Data.EditionId);
    public string CompatibilityNote => Inspector.HasMetadata && !Compatible(Inspector)
        ? $"Suporte não confirmado em {Primary?.Data.Name} ({Primary?.Data.Version}). A opção pode não existir ou ser ignorada." : "";
    public bool OutsideSupport => CompatibilityNote.Length > 0;
    partial void OnInspectorChanged(Help value)
    {
        OnPropertyChanged(nameof(CompatibilityNote));
        OnPropertyChanged(nameof(OutsideSupport));
    }
    public string[] Modes { get; } = ["Automático", "Manual", "Desativado"];

    public StudioViewModel(IStudioSession session, Dialogs dialogs, ConsoleModel log, IRecoveryPreferences? preferences = null)
    {
        this.session = session;
        recoveryPreferences = preferences ?? new RecoveryPreferences();
        this.dialogs = dialogs;
        Log = log;
        Choice Make(TweakDefinition t) => new(t, t.Help, t.Category,
            t.Service == null ? t.Subcategory : $"{t.Service}  •  {t.Subcategory}", Changed);
        Tweaks = Catalog.Tweaks.Where(t => t.Service == null).Select(Make).ToList();
        Categories = ["Todas as categorias", .. Tweaks.Select(t => t.Group).Distinct()];
        oneDrive = Tweaks.Single(c => c.Help.Id == "priv-remove-onedrive");
        OneDriveFolders = Tweaks.Single(c => c.Help.Id == "priv-block-onedrive-folder-move");
        appSettings = new[] { "ui-minimal-start-pins", "priv-reduce-promoted-apps", "priv-disable-consumer-experiences" }
            .Select(id => Tweaks.Single(c => c.Help.Id == id)).ToArray();
        firstSignIn = AppExclusions.Options.Select(NewExclusion).ToArray();
        firstSignInById = firstSignIn.ToDictionary(row => ((PackageDefinition)row.Item).Id);
        references = Catalog.Packages.Select(p => new Choice(p, p.ReferenceHelp, p.Kind,
            $"Referência • {p.Subcategory} • sem detecção confirmada", Changed) { Available = false }).ToArray();
        Services = Catalog.Tweaks.Where(t => t.Service != null).Select(Make).ToList();
        Compression = new("esd", Guide.Esd, "Saída", "install.wim → install.esd", Changed);
        Split = new("swm", Guide.Split, "Saída", "ISO • Dividir WIM acima do limite do FAT32", Changed);
        Prompt = new("noprompt", Guide.NoPrompt, "Saída", "Somente para UEFI", Changed);
        Unlock = new("packages", Guide.Packages, "Proteção", "Acesso avançado nesta sessão", Changed);
        Presets = Catalog.Presets.Select(p =>
        {
            var list = p.Ids.Select(Catalog.FindTweak).ToArray();
            var technical = string.Join("\n", list.Select(t => "+ " + t.Help.Title));
            int high = list.Count(t => t.Help.Risk == Risk.Advanced);
            return new ProfileRow(p, new Help(p.Name, "Preset", p.Summary, Guide.Presets.Benefits,
                Guide.Presets.Risks + $" Opções avançadas incluídas: {high}.", list.Max(t => t.Help.Risk), technical),
                $"{list.Length} alterações  •  {high} avançadas");
        }).ToList();
        SetOptions(setup);
        Queue.CollectionChanged += (_, _) => Refresh();
        Integrations.CollectionChanged += (_, _) => Refresh();
    }

    private void SetOptions(SetupOptions options)
    {
        setup = options;
        Log.SetPasswordMask(options.Password);
        fields = typeof(SetupOptions).GetProperties().Select(p =>
            new Field(setup, p, Provision.Options[p.Name], f =>
            {
                if (f.Secret) Log.SetPasswordMask(setup.Password);
                if (f.Key is nameof(SetupOptions.DiskNumber) or nameof(SetupOptions.Partition))
                    fields.Single(d => d.Key == nameof(SetupOptions.ConfirmErase)).Text = "";
                Inspector = f.Help;
                Refresh();
            })).ToList();
        OnPropertyChanged(nameof(Options));
        OnPropertyChanged(nameof(AppOptions));
    }

    partial void OnPageChanged(int value)
    {
        if (value < 0) return;
        Query = "";
        RiskIndex = 0;
        Inspector = Guide.Sections[value];
        NotifyView();
        EnsureAppsVisible();
    }
    private void NotifyView()
    {
        OnPropertyChanged(nameof(View));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(IsStart));
    }
    partial void OnQueryChanged(string? oldValue, string newValue)
    {
        results = null;
        if (string.IsNullOrWhiteSpace(oldValue) != string.IsNullOrWhiteSpace(newValue)) NotifyView();
        OnPropertyChanged(nameof(Results));
    }
    partial void OnRiskIndexChanged(int value) => Filter();
    partial void OnCategoryIndexChanged(int value) => OnPropertyChanged(nameof(TweakList));
    partial void OnKindIndexChanged(int value)
    {
        filteredComponents = null;
        OnPropertyChanged(nameof(ComponentList));
        NotifyInventory();
        if (value == InstalledWindows)
        {
            RiskIndex = 0;
            Inspector = InstalledGuide;
        }
        else Inspector = value is Promotions or FirstAccess ? Guide.Promotions : Guide.Inventory;
        EnsureAppsVisible();
    }
    partial void OnPrimaryChanged(EditionRow? value)
    {
        foreach (var row in Editions) row.Primary = row == value;
        if (value != null) value.Keep = true;
        ResetInventory();
        OnPropertyChanged(nameof(CompatibilityNote));
        OnPropertyChanged(nameof(OutsideSupport));
        Unlock.Selected = false;
        Refresh();
        EnsureAppsVisible();
    }
    partial void OnFeatureSourceChanged(string? value)
    {
        Inspector = value == null ? Guide.Payload : Guide.Payload with { Technical = Guide.Payload.Technical.Replace("<pasta>", value) };
        Refresh();
    }
    partial void OnProductChanged(string? value) => OnPropertyChanged(nameof(IsLoaded));
    partial void OnBootChanged(EditionRow? value) => Refresh();

    private void Changed(Choice choice)
    {
        if (batch) return;
        Inspector = choice.Help;
        if (choice == Unlock)
        {
            batch = true;
            try
            {
                foreach (var c in Components.Where(c => c.Item is Component { Kind:"Package", Locked:false }))
                {
                    if (!Unlock.Selected) c.Selected = false;
                    c.Available = Unlock.Selected;
                }
            }
            finally { batch = false; }
        }
        Refresh();
    }

    private void Filter()
    {
        filteredComponents = null;
        results = null;
        OnPropertyChanged(nameof(ListMessage));
        foreach (string prop in new[] { nameof(TweakList), nameof(ServiceList), nameof(ComponentList), nameof(Results) })
            OnPropertyChanged(prop);
    }

    private bool Accept(Help help) => RiskIndex <= 0 || RiskIndex == (int)help.Risk + 1;
    public IEnumerable<Choice> TweakList => Tweaks.Where(c => Accept(c.Help) &&
        (CategoryIndex <= 0 || c.Group == Categories[CategoryIndex]));
    public IEnumerable<Choice> ServiceList => Services.Where(c => Accept(c.Help));

    private List<ResultRow> All(bool selected)
    {
        List<ResultRow> rows = [];
        void Add(Help help, int page) => rows.Add(new(help, page, Nav[page].Name));
        foreach (var row in profileApps.Where(c => !selected || c.Selected))
            rows.Add(new(row.Help, 1, "Do JSON • alteração a conferir na imagem"));
        foreach (var entry in Components.Concat(Tweaks).Concat(Services).Where(c => !selected || c.Selected))
        {
            if (appSettings.Contains(entry)) rows.Add(new(entry.Help, 1, "Iniciar e promoções"));
            else if (entry.Item is Component || (entry == oneDrive && HasOneDrive))
                rows.Add(new(entry.Help, 1, "Na imagem • " + entry.Hint));
            else Add(entry.Help, entry.IsService ? 3 : 2);
        }
        foreach (var row in SignInChoices.Where(c => !selected || c.Selected))
            rows.Add(new(row.Help, 1, "Iniciar e promoções • " + row.Hint));
        foreach (var f in fields.Where(f => !selected || f.Active))
            Add(f.Help, f.Help.Category.StartsWith("Programas") ? 4 : 5);
        foreach (var q in Queue) Add(q.Help, 4);
        foreach (var item in Integrations) Add(item.Help with { Title = item.Name }, 6);
        if (!selected || FeatureSource != null) Add(Guide.Payload with
        {
            Technical = Guide.Payload.Technical.Replace("<pasta>", FeatureSource ?? "<pasta>")
        }, 1);
        if (!selected || Compression.Selected) Add(Compression.Help, 8);
        if (!selected || Split.Selected) Add(Split.Help, 8);
        if (!selected || Prompt.Selected) Add(Prompt.Help, 8);
        if (!selected)
        {
            foreach (var row in staged) rows.Add(new(row.Help, 1, row.Hint));
            foreach (var row in installedRows) rows.Add(new(row.Help, 1, row.Hint));
            foreach (var row in Unconfirmed()) rows.Add(new(row.Help, 1, row.Hint));
            foreach (var app in SoftwareCatalog) Add(app.Help, 4);
            foreach (var preset in Presets) Add(preset.Help, 7);
            for (var i = 0; i < Nav.Length; i++) Add(Guide.Sections[i], i);
            Add(Guide.Updates, 6); Add(Guide.Boot, 0); Add(Guide.Editions, 0); Add(Guide.Packages, 1); Add(Guide.Recovery, 0);
            Add(Guide.AutoRecovery, 0);
            Add(Guide.Residues, 0);
            Add(Guide.Workspace, 0);
            Add(Guide.IsoWriterOptions, 8);
        }
        return rows;
    }

    private List<ResultRow>? review;
    public List<ResultRow> Review => review ??= All(true);
    // Cabeçalho e alterações rolam juntos. O painel virtualizado só materializa o que está à vista.
    public object[] ReviewItems => [this, .. Review];
    public string CountText => Review.Count == 1 ? "1 alteração" : $"{Review.Count} alterações";
    private Edition[] OrderedEditions() => Primary is null ? [] :
        [Primary.Data, .. Editions.Where(e => e.Keep && e != Primary).Select(e => e.Data)];
    public bool HasEditionNotice => Primary != null && Editions.Any(e => e.Keep && e != Primary);
    public string EditionNotice => StudioSession.EditionScope(OrderedEditions(), HasIso, setup.Partition);
    public string Summary => Primary == null ? "Abra uma imagem para habilitar a exportação." :
        $"{Primary.Label}   •   {Editions.Count(e => e.Keep)} edição(ões) na saída\n" +
        $"{Review.Count} alterações   •   {Review.Count(c => c.Help.Risk == Risk.Advanced)} avançadas   •   {Queue.Count} programa(s)";
    private List<ResultRow>? results;
    private List<ResultRow>? searchRows;
    public List<ResultRow> Results
    {
        get
        {
            if (View != 9) return [];
            if (results != null) return results;
            var needle = SearchIndex.Normalize(Query.Trim());
            if (needle.Length == 0) return results = [];
            var exact = new List<ResultRow>();
            var partial = new List<ResultRow>();
            foreach (var row in searchRows ??= All(false))
            {
                if (!Accept(row.Help)) continue;
                var index = SearchIndex.For(row.Help);
                if (index.IsKeyword(needle)) exact.Add(row);
                else if (needle.Length < 3 ? index.StartsWith(needle) : index.Contains(needle)) partial.Add(row);
            }
            exact.AddRange(partial);
            return results = exact;
        }
    }
    private const string PasswordNotice = "A senha ficará em texto claro no autounattend.xml da ISO. Use uma senha temporária e proteja a mídia.";
    public string SetupNotice
    {
        get
        {
            string advice = SetupCompatibility.OobeAdvice(Primary?.Data, setup);
            if (setup.OmitLocalPassword || (setup.Password.Length == 0 && setup.UserName.Length == 0)) return advice;
            return advice.Length == 0 ? PasswordNotice : PasswordNotice + "\n" + advice;
        }
    }
    public string Xml
    {
        get
        {
            bool hasQueue = HasQueue || Tweaks.Any(t => t.Selected && t.Item is TweakDefinition { Command: not null });
            try
            {
                var xml = Provision.Xml(setup, Primary?.Data.Architecture ?? "x64", hasQueue, preview: true);
                return xml.Length == 0 ? "<!-- Nenhuma resposta configurada. O XML será omitido. -->" : xml;
            }
            catch (Exception ex) { return "Confira os valores. " + Log.Redact(ex.Message); }
        }
    }
    private void Refresh()
    {
        PreviewText = null;
        searchRows = null;
        results = null;
        review = null;
        if (batch) return;
        foreach (string name in new[] { nameof(HasSource), nameof(NeedsSource), nameof(IsStart), nameof(HasIso), nameof(FileLabel), nameof(SourceTitle),
            nameof(SourceInfo), nameof(SourceButton),
            nameof(Review), nameof(ReviewItems), nameof(CountText), nameof(Summary), nameof(HasPendingRemovals), nameof(PendingNotice),
            nameof(HasOneDriveNotice), nameof(OneDriveNotice), nameof(HasEditionNotice), nameof(EditionNotice),
            nameof(HasQueue), nameof(HasIntegrations), nameof(Xml), nameof(SetupNotice),
            nameof(Results) }) OnPropertyChanged(name);
    }

    [RelayCommand] private void Navigate(string value)
    {
        Query = "";
        Page = int.Parse(value);
        if (Page == 1)
        {
            ResetAppFilters();
            EnsureAppsVisible();
        }
    }
    [RelayCommand] private void Clear() => Query = "";
    [RelayCommand] private void GoTo(ResultRow result)
    {
        // Só a página final pode disparar a leitura da edição. Alterar um filtro
        // enquanto a página anterior ainda está visível não deve montar a imagem.
        bool previous = batch;
        batch = true;
        try
        {
            RiskIndex = CategoryIndex = 0;
            KindIndex = installedRows.Any(c => ReferenceEquals(c.Help, result.Help)) ? InstalledWindows :
                SignInChoices.Concat(appSettings).Any(c => c.Help == result.Help) ? Promotions :
                references.Any(c => c.Help == result.Help) ? 5 :
                Components.Any(c => c.Help == result.Help && c.Group != "Appx") ? 4 : 0;
            AppFilter = "";
            Page = result.Page;
            Query = "";
        }
        finally { batch = previous; }
        EnsureAppsVisible();
        Inspector = result.Help;
        FocusRequested?.Invoke(result.Help.Title);
    }
    public event Action<string>? FocusRequested;
}
