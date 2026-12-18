using static WinForge.KnowledgeBase.Risk;

namespace WinForge.KnowledgeBase;

public static partial class Catalog
{
    private static IEnumerable<TweakDefinition> Interface()
    {
        const string area = "Interface e Explorador";
        const string themes = CurrentVersion + @"Themes\Personalize";
        const string root = CurrentVersion + "Explorer";

        yield return Tweak("extensions", area, "Mostrar extensões de arquivos",
            "Exibe a terminação do nome mesmo quando o Windows já conhece o tipo do arquivo, como .pdf, .exe ou .ps1.",
            "Permite distinguir scripts de documentos e identificar nomes enganosos como fatura.pdf.exe.",
            "Ao renomear o arquivo também é possível alterar a extensão por engano e perder a associação de abertura.",
            Safe, ExplorerChoice("HideFileExt", 0));

        yield return Tweak("hidden", area, "Mostrar arquivos ocultos",
            "Faz o Explorador exibir itens marcados como ocultos, como a pasta AppData de cada usuário.",
            "Facilita o diagnóstico de perfis, a cópia de configurações e o acesso a pastas de ferramentas.",
            "Excluir esses arquivos pode apagar preferências e dados de aplicativos. Os arquivos protegidos do sistema têm um controle separado.",
            Moderate, ExplorerChoice("Hidden", 1));

        yield return Tweak("this-pc", area, "Abrir em Este Computador",
            "Configura a pasta inicial do Explorador para mostrar os discos e locais disponíveis no computador.",
            "Poupa uma etapa para quem trabalha com várias unidades internas, externas ou mapeadas.",
            "Os arquivos recentes deixam de ser a primeira tela. Unidades de rede desconectadas podem demorar para responder.",
            Safe, ExplorerChoice("LaunchTo", 1));

        yield return Tweak("classic-menu", area, "Solicitar o menu de contexto clássico",
            "Usa uma substituição local do registro de uma classe do shell para tentar abrir o menu antigo ao clicar com o botão direito no Windows 11.",
            "Expõe comandos de extensões e ferramentas antigas sem precisar abrir Mostrar mais opções.",
            "É um ajuste não documentado. Novas compilações podem ignorá-lo ou causar falhas no Explorador. Remova a chave criada no perfil para reverter.",
            Risk.Advanced, User(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", ""));

        yield return Tweak("aero-shake", area, "Desativar o gesto Aero Shake",
            "Impede que o Windows minimize as demais janelas ao sacudir a barra de título de uma janela com o mouse.",
            "Evita ocultar por acidente documentos, sessões remotas e painéis de monitoramento ao reposicionar uma janela.",
            "O gesto de limpar e restaurar a área de trabalho deixa de funcionar. Os comandos de encaixe de janelas são independentes.",
            Safe, UserPolicy("Explorer", "NoWindowMinimizingShortcuts", 1));

        yield return Tweak("hardware-notice", area, "Ocultar o aviso de hardware não compatível",
            "Solicita ao Windows 11 24H2 ou posterior que oculte a marca d’água da área de trabalho e a mensagem nas Configurações sobre requisitos mínimos de hardware.",
            "Remove a distração visual em ambientes de demonstração onde as limitações do equipamento já foram registradas.",
            "O equipamento continua incompatível e pode ficar sem suporte ou atualizações. A política não modifica a ativação, o TPM ou a verificação do instalador. Oculte o aviso somente se os responsáveis souberem da limitação.",
            Risk.Advanced, Machine(@"Microsoft\Windows\CurrentVersion\Policies\System", "HideUnsupportedHardwareNotifications", 1));

        const string associations = @"Microsoft\Windows Photo Viewer\Capabilities\FileAssociations";
        const string viewer = "PhotoViewer.FileAssoc.Tiff";
        yield return Tweak("photo-viewer", area, "Oferecer o Visualizador de Fotos clássico",
            "Registra JPEG, PNG e BMP nas capacidades do Visualizador de Fotos do Windows usando a classe já instalada para TIFF. Depois da instalação, escolha o visualizador em Aplicativos padrão.",
            "Oferece uma alternativa de abertura para fotografias comuns sem baixar um programa adicional ou substituir a escolha atual do usuário.",
            "Exige PhotoViewer.dll e o registro da classe PhotoViewer.FileAssoc.Tiff. Uma imagem reduzida pode não contê-los. O visualizador antigo tem limitações de codecs e não assume automaticamente as associações.",
            Moderate, Machine(associations, ".jpg", viewer), Machine(associations, ".jpeg", viewer),
            Machine(associations, ".png", viewer), Machine(associations, ".bmp", viewer));

        yield return Tweak("taskbar-left", area, "Alinhar a barra de tarefas à esquerda",
            "Posiciona os ícones e o botão Iniciar junto à borda esquerda nas versões compatíveis do Windows 11.",
            "Mantém a posição do botão previsível enquanto programas são abertos ou fechados.",
            "Substitui o alinhamento central dos novos perfis. No Windows 10 a barra já usa o alinhamento tradicional.",
            Safe, ExplorerChoice("TaskbarAl", 0));

        yield return Tweak("widgets", area, "Desativar Widgets do Windows 11",
            "Aplica a política que bloqueia o painel de Widgets e o atalho de notícias e clima na barra de tarefas.",
            "Reduz distrações e o carregamento dos cartões de notícias nesse painel.",
            "O usuário perde o acesso ao painel e a seus cartões. Outros recursos do Windows Web Experience Pack podem continuar ativos.",
            Moderate, Machine(@"Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0));

        yield return Tweak("chat", area, "Desabilitar o botão Chat",
            "Usa a política do Windows 11 para retirar o botão do Chat integrado e impedir que ele volte pelas configurações da barra.",
            "Libera espaço em dispositivos que usam outra ferramenta para chamadas.",
            "Nas versões recentes o atalho antigo foi substituído. Os aplicativos Teams instalados separadamente continuam disponíveis.",
            Safe, Policy("Windows Chat", "ChatIcon", 3));

        yield return Tweak("dark", area, "Aplicar tema escuro",
            "Seleciona o modo escuro para a interface do Windows e para aplicativos que seguem a preferência de cores do sistema.",
            "Reduz áreas muito claras em ambientes com pouca iluminação e uniformiza aplicativos compatíveis.",
            "Aplicativos antigos ou com tema próprio podem manter áreas claras. Confira o contraste de cada monitor.",
            Safe, User(themes, "AppsUseLightTheme", 0), User(themes, "SystemUsesLightTheme", 0));

        yield return Tweak("transparency", area, "Desativar transparência",
            "Substitui os efeitos de transparência do shell e de aplicativos compatíveis por superfícies opacas.",
            "Pode melhorar a legibilidade sobre fundos detalhados e reduzir composição gráfica em conexões remotas.",
            "Alguns painéis perderão o efeito de profundidade. Não há garantia de ganho perceptível de desempenho.",
            Safe, User(themes, "EnableTransparency", 0));

        yield return Tweak("task-view", area, "Ocultar o botão Visão de Tarefas",
            "Remove o botão usado para alternar janelas e gerenciar áreas de trabalho virtuais na barra de tarefas.",
            "Deixa mais espaço para ícones de programas, especialmente em telas compactas.",
            "Quem usa apenas o mouse terá menos opções de acesso. O atalho Win + Tab continua funcionando.",
            Safe, ExplorerChoice("ShowTaskViewButton", 0));

        yield return Tweak("search-box", area, "Ocultar a caixa de pesquisa",
            "Define a preferência inicial para esconder o campo ou ícone de pesquisa na barra de tarefas.",
            "Libera espaço sem desligar o indexador de arquivos ou a pesquisa do menu Iniciar.",
            "A pesquisa fica menos visível. Use Win + S ou abra o menu Iniciar e digite. A experiência inicial pode repor o ícone.",
            Safe, User(CurrentVersion + "Search", "SearchboxTaskbarMode", 0));

        yield return Tweak("seconds", area, "Mostrar segundos no relógio",
            "Atualiza a visualização do relógio da barra de tarefas a cada segundo em versões que aceitam a preferência.",
            "Facilita acompanhar tarefas curtas sem abrir o aplicativo Relógio.",
            "Atualizações mais frequentes podem consumir bateria. Algumas versões do Windows 11 não oferecem essa visualização.",
            Safe, ExplorerChoice("ShowSecondsInSystemClock", 1));

        yield return Tweak("end-task", area, "Adicionar Finalizar tarefa à barra",
            "Adiciona o comando de encerramento forçado ao menu de um aplicativo na barra de tarefas do Windows 11 em builds compatíveis.",
            "Permite fechar um programa congelado sem localizar seu processo no Gerenciador de Tarefas.",
            "O encerramento forçado pode descartar trabalho ainda não salvo, inclusive em outras janelas do mesmo aplicativo.",
            Moderate, User(Advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1));

        yield return Tweak("full-path", area, "Exibir o caminho no título da janela",
            "Mostra o caminho completo da pasta na barra de título do Explorador quando o layout da versão permite.",
            "Ajuda a diferenciar cópias de projetos com o mesmo nome em discos diferentes.",
            "Nomes de usuários, servidores ou clientes podem ficar visíveis em capturas de tela. Títulos longos podem aparecer cortados.",
            Safe, User(Explorer + "CabinetState", "FullPath", 1));

        yield return Tweak("file-checks", area, "Usar caixas de seleção para arquivos",
            "Acrescenta uma caixa de seleção a cada item do Explorador para marcar vários arquivos sem segurar Ctrl.",
            "Facilita operações com telas sensíveis ao toque e dispositivos de apontamento alternativos.",
            "Uma seleção anterior pode passar despercebida. Revise o conjunto marcado antes de mover ou excluir arquivos.",
            Safe, ExplorerChoice("AutoCheckSelect", 1));

        yield return Tweak("nav-expand", area, "Expandir a árvore até a pasta aberta",
            "Acompanha a navegação expandindo no painel lateral os diretórios que levam à pasta atual.",
            "Facilita subir níveis e identificar pastas vizinhas em uma estrutura grande.",
            "O painel pode ficar comprido e a enumeração de pastas de rede lentas pode causar atrasos.",
            Safe, ExplorerChoice("NavPaneExpandToCurrentFolder", 1));

        yield return Tweak("nav-all", area, "Mostrar todas as pastas na navegação",
            "Pede ao Explorador que apresente a árvore completa de locais do shell no painel de navegação.",
            "Torna locais como a Lixeira e pastas especiais mais fáceis de encontrar em layouts tradicionais.",
            "O painel ficará mais cheio. A posição de itens e a disponibilidade de locais especiais dependem da versão.",
            Safe, ExplorerChoice("NavPaneShowAllFolders", 1));

        yield return Tweak("no-thumbnails", area, "Usar ícones em vez de miniaturas",
            "Substitui prévias de imagens, vídeos e documentos pelos ícones dos tipos de arquivo no Explorador.",
            "Pode reduzir a leitura de arquivos grandes e as prévias visíveis em diretórios compartilhados.",
            "Identificar fotos visualmente fica mais trabalhoso. Arquivos de cache já existentes podem continuar no disco.",
            Safe, ExplorerChoice("IconsOnly", 1));

        yield return Tweak("no-recent", area, "Ocultar arquivos recentes na página inicial",
            "Desmarca a exibição de arquivos usados recentemente na seção inicial do Explorador.",
            "Mantém nomes de documentos pessoais fora da primeira tela durante compartilhamentos.",
            "Acesso rápido aos últimos arquivos fica menos prático. Outros aplicativos ainda mantêm históricos próprios.",
            Safe, User(root, "ShowRecent", 0));

        yield return Tweak("no-frequent", area, "Ocultar pastas frequentes",
            "Suprime as sugestões de pastas abertas com frequência no Acesso rápido do Explorador.",
            "Destaca os locais fixados manualmente e deixa a navegação mais estável.",
            "As pastas de uso diário precisarão ser fixadas pelo próprio usuário ou abertas pelo caminho completo.",
            Safe, User(root, "ShowFrequent", 0));

        yield return Tweak("sync-notifications", area, "Ocultar avisos de provedores no Explorador",
            "Desliga notificações que provedores de sincronização podem apresentar dentro das janelas do Explorador.",
            "Reduz mensagens promocionais e sugestões de configuração associadas a esses serviços.",
            "Alertas úteis sobre a configuração da sincronização também podem ficar ocultos. Consulte o cliente do serviço quando houver problemas.",
            Moderate, ExplorerChoice("ShowSyncProviderNotifications", 0));

        yield return Tweak("separate-process", area, "Isolar janelas do Explorador do shell",
            "Solicita ao Windows que execute janelas de pasta em um processo separado do shell da área de trabalho.",
            "Uma falha de extensão durante a navegação pode ser contida sem reiniciar a barra de tarefas.",
            "Um processo extra consome memória. Várias pastas ainda podem compartilhar o mesmo processo entre si.",
            Moderate, ExplorerChoice("SeparateProcess", 1));

        yield return Tweak("restore-folders", area, "Reabrir pastas após entrar",
            "Salva as janelas de pastas ao encerrar a sessão para tentar restaurá-las no próximo acesso.",
            "Ajuda a retomar um projeto com as pastas de trabalho já abertas.",
            "Pode expor nomes de pastas e atrasar a entrada ao tentar reconectar caminhos de rede ou discos removíveis.",
            Safe, ExplorerChoice("PersistBrowsers", 1));

        yield return Tweak("numlock", area, "Ativar Num Lock na tela de entrada",
            "Define o estado inicial do teclado numérico para a área de entrada do Windows, antes de carregar o perfil da pessoa.",
            "Ajuda quem digita um PIN com um teclado numérico externo ou de tamanho completo.",
            "Teclados compactos podem trocar letras por números. Firmware e Inicialização Rápida podem prevalecer sobre o valor inicial.",
            Safe, new Edit(Hive.Default, @"Control Panel\Keyboard", "InitialKeyboardIndicators", "2"));

        yield return Tweak("long-paths", area, "Aceitar caminhos longos em aplicativos compatíveis",
            "Permite que programas preparados para caminhos longos usem APIs de arquivos do Windows além do limite tradicional de 260 caracteres.",
            "Ajuda em repositórios com dependências profundamente aninhadas e diretórios de compilação.",
            "Ferramentas antigas podem continuar incapazes de abrir ou excluir esses arquivos. Verifique também a compatibilidade do backup.",
            Moderate, Control("FileSystem", "LongPathsEnabled", 1));

        yield return Tweak("autoplay", area, "Desativar a Reprodução Automática",
            "Impede que o shell proponha uma ação automática ao inserir mídias de diferentes tipos de unidade.",
            "Evita abrir players ou importadores sem necessidade ao conectar discos e mídias removíveis.",
            "O usuário deverá abrir o dispositivo pelo Explorador para importar fotos e executar instaladores legítimos.",
            Safe, Machine(@"Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoDriveTypeAutoRun", 255));
    }
}
