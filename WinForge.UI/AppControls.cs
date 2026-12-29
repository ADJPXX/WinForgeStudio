using CommunityToolkit.Mvvm.Input;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public sealed partial class StudioViewModel
{
    private const int Promotions = 6, FirstAccess = 13;
    private readonly Choice[] appSettings;
    private readonly Choice[] firstSignIn;
    private readonly Dictionary<string, Choice> firstSignInById;
    private Choice[] observedExclusions = [];
    private IEnumerable<Choice> SignInChoices => firstSignIn.Concat(observedExclusions).Concat(pendingFamilies);
    private static readonly string[] Suggestions = ["appx-whatsapp", "appx-adobe-express", "appx-linkedin", "appx-spotify"];
    public bool ShowPromotions => KindIndex == Promotions;
    public bool ShowAppSelection => KindIndex is 7 or FirstAccess;
    public string PromotionsButton => ShowPromotions ? "Voltar aos apps" : "Iniciar e promoções";

    private Choice OneDriveFolders { get; }
    private Choice OneDriveSync => firstSignInById["appx-onedrive-sync"];
    public bool HasOneDriveNotice => oneDrive.Selected && (!OneDriveFolders.Selected || !OneDriveSync.Selected);
    public string OneDriveNotice
    {
        get
        {
            if (!HasOneDriveNotice) return "";
            const string package = "remover Microsoft.OneDriveSync se encontrado";
            const string folders = "bloquear o redirecionamento de pastas para o OneDrive";
            string missing = OneDriveFolders.Selected ? package : OneDriveSync.Selected ? folders : package + " e " + folders;
            return $"Remoção parcial do OneDrive. Falta {missing}.";
        }
    }

    public Help OneDrivePlan => oneDrive.Help with
    {
        Title = "Remoção completa do OneDrive",
        Description = "Seleciona três ações independentes. Retira os instaladores, verifica Microsoft.OneDriveSync no DISM e no primeiro acesso, restringe a sincronização e impede o novo redirecionamento das pastas conhecidas.",
        Risks = oneDrive.Help.Risks + "\n\n" + OneDriveFolders.Help.Risks,
        Technical = string.Join("\n\n", oneDrive.Help.Technical, OneDriveFolders.Help.Technical, OneDriveSync.Help.Technical)
    };

    [RelayCommand(CanExecute = nameof(Idle))]
    private void SelectOneDrive()
    {
        if (!Idle) return;
        Inspector = OneDrivePlan;
        if (!dialogs.Confirm(Inspector.Description + "\n\n" + Inspector.Risks +
            "\n\nAdicionar as três ações? Você pode revisar e desmarcar cada uma em Construir.")) return;
        batch = true;
        try { oneDrive.Selected = OneDriveFolders.Selected = OneDriveSync.Selected = true; }
        finally { batch = false; }
        Refresh();
    }

    private Choice NewExclusion(PackageDefinition app)
    {
        var help = app.ReferenceHelp with
        {
            Id = "first-sign-in-" + app.Id,
            Title = "Remover " + app.Title,
            Category = "Imagem e primeiro acesso",
            Description = app.Description + "\n\nSe o DISM encontrar este pacote, o WinForge retira seu provisionamento. " +
                "Na primeira entrada de cada nova conta, o Windows PowerShell verifica uma vez se o app está registrado e tenta removê-lo para essa conta.",
            Risks = app.Risks + "\n\nNão impede reinstalações futuras, aplicativos web ou downloads posteriores. A política de scripts pode impedir a execução. Para alterar apenas os atalhos, use a opção de fixados.",
            Technical = $"DISM /Remove-ProvisionedAppxPackage somente para a família {AppExclusions.CatalogFamily(app)}.\n\n" +
                AppExclusions.RunOnce.Describe() + "\n\nGet-AppxPackage -PackageTypeFilter Main\n" +
                $"PackageFamilyName • {AppExclusions.CatalogFamily(app)}\nRemove-AppxPackage -Package $app.PackageFullName\n" +
                "Preserva frameworks, recursos e itens não removíveis.\nLog • %LOCALAPPDATA%\\WinForge-Apps.log"
        };
        return new Choice(app, help, "FirstSignIn", ConditionalHint, Changed);
    }

    private const string ConditionalHint = "Catálogo  •  Se encontrado na ISO ou no primeiro acesso";

    private void UpdateExclusionHints()
    {
        var detected = Components.Where(c => c.Group == "Appx" && c.SignInOption != null)
            .Select(c => c.Help.Id).ToHashSet();
        foreach (var row in firstSignIn)
        {
            string id = ((PackageDefinition)row.Item).Id;
            row.SetHint(detected.Contains(id) ? "Provisionado  •  Remover da imagem e conferir no primeiro acesso" :
                ConditionalHint);
        }
    }

    private Choice ObservedExclusion(string family) => ObservedExclusion(family, false);

    private Choice ObservedExclusion(string family, bool pending)
    {
        string name = family.Split('_')[0];
        var help = new Help("Remover " + name, "Primeiro acesso • família da edição",
            pending ? "Família solicitada pelo perfil, ainda sem confirmação pela imagem. A geração exige confirmação do publicador e do nome." :
            "A edição contém uma aplicação sem ficha específica no catálogo. O nome e o identificador do publicador são conferidos novamente durante a construção.",
            "Se o DISM confirmar o provisionamento, ele será retirado. No primeiro acesso, o Windows PowerShell procura esta família exata e tenta removê-la apenas da nova conta.",
            "A função e as dependências desse aplicativo não foram revisadas. Verifique o fornecedor. Uma pasta com manifesto não é apagada manualmente e downloads posteriores continuam possíveis.",
            Risk.Advanced, "PackageFamilyName • " + family + "\nDISM /Remove-ProvisionedAppxPackage apenas com PackageName confirmado\n" +
                AppExclusions.RunOnce.Describe() + "\nGet-AppxPackage -PackageTypeFilter Main\nRemove-AppxPackage -Package $app.PackageFullName");
        return new Choice(family, help, "FirstSignInFamily", (pending ? "Do JSON • a conferir  •  " : "Imagem e primeiro acesso  •  ") + family, Changed);
    }

    [RelayCommand]
    private void TogglePromotions()
    {
        KindIndex = ShowPromotions ? 0 : Promotions;
        RiskIndex = 0;
        AppFilter = "";
        Inspector = ShowPromotions ? Guide.Promotions : Guide.Inventory;
        EnsureAppsVisible();
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private void SelectFilteredApps(string mode)
    {
        if (!Idle || !ShowAppSelection || mode is not ("select" or "clear")) return;
        bool select = mode == "select";
        var rows = ComponentList.Where(c => c.Available && c.Selected != select).ToArray();
        if (rows.Length == 0) return;
        if (select)
        {
            int advanced = rows.Count(c => c.Help.Risk == Risk.Advanced);
            string list = string.Join("\n• ", rows.Take(8).Select(c => c.Label));
            if (rows.Length > 8) list += $"\nE mais {rows.Length - 8} item(ns) da lista filtrada.";
            string scope = KindIndex == FirstAccess ? "O WinForge verificará a família na imagem e no primeiro acesso de cada nova conta.\n\n" : "";
            if (!dialogs.Confirm(scope + $"Marcar a remoção de {rows.Length} aplicativo(s) da lista filtrada? " +
                $"{advanced} opção(ões) de risco avançado.\n\n• {list}\n\n" +
                "Apps e recursos dependentes podem parar de funcionar. Confira todas as escolhas em Construir antes de gerar a imagem.")) return;
        }
        batch = true;
        try { foreach (var row in rows) row.Selected = select; }
        finally { batch = false; }
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private void SelectPromotions()
    {
        if (!Idle) return;
        bool includeLayout = Compatible(Catalog.FindTweak("ui-minimal-start-pins").Help);
        var rows = firstSignIn.Where(c => Suggestions.Contains(((PackageDefinition)c.Item).Id))
            .Concat(appSettings.Where(c => c.Help.Id == "priv-reduce-promoted-apps" ||
                includeLayout && c.Help.Id == "ui-minimal-start-pins")).ToArray();
        if (!dialogs.Confirm("Adicionar estas escolhas ao plano?\n\n• " +
            string.Join("\n• ", rows.Select(c => c.Help.Title)) +
            "\n\nA remoção verifica o provisionamento e usa o PowerShell uma vez por nova conta. " +
            (includeLayout ? "O layout substitui todos os fixados iniciais nas edições compatíveis. " :
                "Layout fora da seleção automática porque não foi confirmado para esta edição e revisão. ") +
            "Você pode desmarcar qualquer item antes de gerar a imagem.")) return;

        batch = true;
        try { foreach (var row in rows) row.Selected = true; }
        finally { batch = false; }
        KindIndex = Promotions;
        RiskIndex = 0;
        AppFilter = "";
        Inspector = Guide.Promotions;
        Refresh();
    }

    private Choice? VerifiedLink(string id, string identity) =>
        firstSignInById.GetValueOrDefault(id) is { Item: PackageDefinition app } choice &&
        AppExclusions.MatchesPackage(app, identity) ? choice : null;

    private Choice ManifestRow(string identity, bool system)
    {
        string folder = system ? @"Windows\SystemApps" : @"Program Files\WindowsApps";
        string location = $@"{folder}\{identity}\AppxManifest.xml";
        var help = Catalog.Package("Appx", identity, "Bloqueado pelo WinForge • " + location);
        help = help with
        {
            Title = help.HasMetadata ? help.Title : identity.Split('_', 2)[0],
            Category = system ? "Aplicativos do sistema" : "Arquivos na imagem",
            Description = (help.HasMetadata ? help.Description + "\n\n" : "") +
                "O manifesto declara um aplicativo. A leitura do DISM não confirmou um pacote provisionado correspondente.",
            Benefits = "O caminho identifica a origem na imagem sem precisar instalar o Windows ou alterar as permissões das pastas.",
            Risks = system ? "Este componente pode fazer parte da interface, do login ou da manutenção do Windows. O WinForge preserva seus arquivos." :
                "A existência dos arquivos não confirma que o aplicativo será instalado. Apagar a pasta diretamente pode danificar dependências.",
            Technical = location + "\nSomente leitura. Nenhum comando DISM será gerado a partir de um manifesto."
        };
        return new Choice(identity, help, system ? "SystemApps" : "Appx",
            system ? "SystemApps  •  Protegido" : "Apenas arquivos  •  Somente leitura", Changed)
        {
            Available = false,
            SignInOption = system ? null : VerifiedLink(help.Id, identity)
        };
    }

    private static readonly Dictionary<string, PackageDefinition> KnownAppNames = Catalog.Packages
        .Where(app => app.Kind == "Appx").ToDictionary(app => app.Name, StringComparer.OrdinalIgnoreCase);

    private Choice StartRow(StartEntry entry)
    {
        bool pin = entry.Identity != null;
        string origin = pin ? "Fixado no layout" : "Atalho do Iniciar";
        string title = pin && KnownAppNames.TryGetValue(entry.Name, out var app) ? app.Title : entry.Name;
        var help = new Help(title, "Menu Iniciar",
            pin ? "O layout da edição contém uma referência a este item. Ele pode abrir um app, um site ou uma oferta de instalação."
                : "O menu Iniciar da imagem contém um atalho com este nome. O WinForge lê o nome do arquivo sem abrir o destino.",
            "Permite distinguir os ícones que podem aparecer em contas novas dos pacotes provisionados. Veja as opções de layout em Iniciar e promoções.",
            "Um ícone não comprova a instalação. Alterar o layout pode afetar outros fixados. Esta entrada é apenas informativa e não executa uma desinstalação.",
            Risk.Safe, entry.RelativePath + (pin ? "\nDestino declarado • " + entry.Identity : "") +
                "\nSomente leitura. Nenhum destino é executado.");
        return new Choice(entry, help, "Start", origin + "  •  Somente leitura", Changed) { Available = false };
    }

    private Choice DesktopRow(DesktopApp app)
    {
        string details = string.Join(" • ", new[] { app.Publisher, app.Version }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var help = new Help(app.Name, "Programas de desktop",
            "O Registro da imagem contém uma entrada de desinstalação para este programa. Ela pode ser residual e não confirma que o executável esteja funcional.",
            "Permite identificar programas tradicionais incluídos pelo fabricante e consultar o fornecedor e a versão antes da instalação.",
            "Um desinstalador tradicional depende do Windows em execução. O WinForge não o executa no computador atual nem apaga as pastas do programa.",
            Risk.Advanced, $"[{app.Key}]\nDisplayName • {app.Name}\nPublisher • {app.Publisher}\nDisplayVersion • {app.Version}\nSomente leitura.");
        return new Choice(app, help, "Win32", "Win32  •  Somente leitura" + (details.Length == 0 ? "" : "  •  " + details),
            Changed) { Available = false };
    }
}
