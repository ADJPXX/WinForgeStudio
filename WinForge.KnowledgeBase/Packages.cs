namespace WinForge.KnowledgeBase;

public partial record PackageDefinition(string Kind, string Name, string Title, string Description, string Benefits, string Risks, Risk Risk);

public static partial class Catalog
{
    internal const string ServicingStack = "Package_for_ServicingStack";

    public static IReadOnlyList<PackageDefinition> Packages { get; } =
        Array.AsReadOnly(Appx().Concat(Features()).Concat(Capabilities()).Concat(SystemPackages()).ToArray());

    private static readonly Dictionary<string, PackageDefinition> PackageIndex =
        Packages.ToDictionary(p => p.Kind + ":" + p.Name, StringComparer.OrdinalIgnoreCase);

    public static Help Package(string kind, string name, string technical, bool? enable = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string category = kind switch
        {
            "Appx" => "Aplicativos provisionados",
            "Feature" => "Recursos opcionais",
            "Capability" => "Recursos sob demanda",
            "Package" => "Pacotes do sistema",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        // A versão e a arquitetura variam por mídia. Nunca altere a identidade usada no comando.
        string family = kind switch
        {
            "Appx" => name.Split('_', 2)[0],
            "Capability" or "Package" => name.Split('~', 2)[0],
            _ => name
        };
        if (kind == "Capability" && family.ToLowerInvariant() is "hello.face.17763" or "hello.face.18967")
            family = "Hello.Face.20134";
        // O CBS também inclui a revisão numérica no nome da pilha, antes do primeiro til.
        if (kind == "Package" && family.StartsWith(ServicingStack + "_", StringComparison.OrdinalIgnoreCase)
            && family.Length > ServicingStack.Length + 1 && family[(ServicingStack.Length + 1)..].All(char.IsAsciiDigit))
            family = ServicingStack;
        if (string.IsNullOrWhiteSpace(technical)) technical = name;
        var installing = enable ?? (technical.Contains("/Enable-Feature", StringComparison.OrdinalIgnoreCase)
                      || technical.Contains("/Add-Capability", StringComparison.OrdinalIgnoreCase));
        var effect = kind switch
        {
            "Appx" => "A remoção do provisionamento evita a instalação automática desse pacote em novas contas.",
            "Feature" when installing => "O DISM também habilita recursos dos quais este depende. Pode ser preciso fornecer os arquivos de origem.",
            "Feature" => "A desativação pode conservar os arquivos do recurso na imagem.",
            "Capability" when installing => "A inclusão offline requer conteúdo compatível com a edição, idioma e versão do Windows.",
            "Capability" => "Restaurar o recurso mais tarde pode exigir uma fonte de Recursos sob Demanda compatível.",
            _ => "A remoção altera a base de manutenção do Windows e pode impedir a instalação de atualizações."
        };
        if (technical.StartsWith("Bloqueado pelo WinForge", StringComparison.OrdinalIgnoreCase))
            effect = "O WinForge bloqueou a seleção desta identidade ou estado. O motor preservará esse componente.";
        if (PackageIndex.TryGetValue(kind + ":" + family, out var item))
            return item.ToHelp(effect, technical);

        return new(name, category,
            $"O DISM identificou o componente «{name}». A função específica desta identidade ainda não foi revisada no catálogo. " + effect,
            installing
                ? "Só habilite se uma aplicação ou documentação da edição exigir esta identidade exata."
                : "Uma redução de espaço ou de atividade depende dos arquivos compartilhados. Não há estimativa confiável para esta identidade.",
            kind == "Package"
                ? "Pode ser um componente permanente ou essencial à inicialização. Mantenha-o até confirmar suas dependências nessa compilação."
                : "Aplicativos e recursos dependentes podem parar de funcionar. Mantenha o estado atual até verificar o fornecedor e reproduzir a mudança em uma máquina virtual.",
            Risk.Advanced, technical);
    }

    private static IEnumerable<PackageDefinition> Appx()
    {
        static PackageDefinition App(string id, string title, string what, string why, string risk, Risk level = Risk.Moderate)
            => new("Appx", id, title, what, why, risk, level);

        yield return App("5319275A.WhatsAppDesktop", "WhatsApp",
            "Cliente de mensagens e chamadas que vincula o computador à conta do WhatsApp. Um ícone fixado no Iniciar pode ser apenas uma oferta de instalação pela Store.",
            "Evita que novas contas recebam este cliente pela imagem. É útil em computadores compartilhados onde se prefere abrir a versão web sob demanda.",
            "Chamadas, notificações e compartilhamento pelo aplicativo exigirão instalação posterior. O Windows ainda pode sugerir o atalho ou restaurar o app a partir da conta.");
        yield return App("AdobeSystemsIncorporated.AdobeCreativeCloudExpress", "Adobe Express",
            "Aplicativo de criação de cartazes, vídeos e publicações com modelos da Adobe, também chamado Creative Cloud Express. A oferta no Iniciar pode aparecer sem um pacote local.",
            "Dispensa a implantação do editor em novos perfis e mantém disponíveis as outras ferramentas de criação já escolhidas para a imagem.",
            "Os usuários precisarão do site ou de outra instalação para abrir seus projetos no Express. Acrobat Reader, Photoshop Express e o instalador de desktop da Creative Cloud têm identidades próprias.");
        yield return App("7EE7776C.LinkedInforWindows", "LinkedIn",
            "Aplicativo que dá acesso à rede profissional, a oportunidades de emprego e a mensagens. A versão da Store pode abrir o serviço em uma janela baseada na Web.",
            "Mantém o acesso pelo navegador sem distribuir este cliente e sua entrada na lista de aplicativos para as novas contas.",
            "Links e avisos integrados ao aplicativo podem deixar de funcionar. Um atalho promocional do Iniciar ou um site instalado pelo navegador pode permanecer.");
        yield return App("SpotifyAB.SpotifyMusic", "Spotify",
            "Cliente da Microsoft Store para ouvir músicas e podcasts. Algumas versões permitem iniciar o reprodutor junto com a sessão do Windows.",
            "Dispensa a implantação desse cliente em perfis novos e evita sua opção de início automático quando a cópia da Store é a única presente.",
            "Links do Spotify podem abrir no navegador. Conteúdo baixado para uso offline exige o aplicativo e uma cópia instalada por executável pode continuar disponível.");
        yield return App("4DF9E0F8.Netflix", "Netflix",
            "Aplicativo da Store para acessar o catálogo de filmes e séries da Netflix. A experiência de reprodução varia conforme a versão distribuída pela loja.",
            "Elimina a implantação do reprodutor em novas contas, por exemplo em laboratórios que oferecem somente aplicativos de estudo.",
            "O acesso à assinatura pelo site continua disponível. Recursos de reprodução e proteção de conteúdo podem variar conforme o navegador escolhido.");
        yield return App("BytedancePte.Ltd.TikTok", "TikTok",
            "Acesso ao serviço de vídeos curtos da ByteDance distribuído pela Microsoft Store. O Windows também pode apresentar uma sugestão para baixar o aplicativo.",
            "Evita distribuir o cliente de entretenimento para cada conta que iniciar uma sessão com a imagem personalizada.",
            "Os atalhos associados a este pacote deixarão de abrir o cliente. O site e eventuais aplicativos instalados pelo navegador permanecem acessíveis.");
        yield return App("FACEBOOK.FACEBOOK", "Facebook",
            "Aplicativo da rede social Facebook que oferece acesso ao feed, às publicações e aos avisos da conta em uma janela própria do Windows.",
            "Exclui a integração deste pacote em novos perfis e reduz a quantidade de clientes de redes sociais oferecidos aos usuários.",
            "As notificações próprias do cliente deixam de estar disponíveis. O Messenger e as notificações permitidas em navegadores são administrados separadamente.");
        yield return App("Facebook.Instagram", "Instagram",
            "Cliente do Instagram oferecido pela Store para visualizar fotos, vídeos e mensagens. A identidade deste pacote corresponde ao canal estável.",
            "Dispensa a instalação do cliente em novos perfis que usam o serviço somente pelo navegador ou pelo telefone.",
            "Os links de publicações podem mudar de aplicativo padrão. Um pacote de testes do Instagram ou um atalho da Web pode continuar na lista de aplicativos.");
        yield return App("Facebook.InstagramBeta", "Instagram Beta",
            "Edição de testes do Instagram que já foi distribuída com uma identidade própria, separada do canal estável disponível para o Windows.",
            "Retira a edição experimental de imagens antigas e permite manter apenas o cliente estável quando ambos estão provisionados.",
            "A disponibilidade da versão de testes na loja pode ter mudado. Fluxos de trabalho que dependem especificamente dessa edição precisarão de revisão.");
        yield return App("Disney.37853FC22B2CE", "Disney+",
            "Aplicativo do serviço Disney+ distribuído pela Store para reprodução de filmes e séries com a assinatura vinculada ao usuário.",
            "Evita adicionar a biblioteca de entretenimento da Disney à lista de aplicativos de cada novo usuário do computador.",
            "Para assistir será necessário usar o navegador ou instalar o aplicativo depois. A assinatura permanece ativa e sua cobrança continua independente do Windows.");
        yield return App("AmazonVideo.PrimeVideo", "Amazon Prime Video",
            "Cliente do Prime Video para Windows. Permite acessar títulos vinculados à conta Amazon, incluindo compras e aluguéis quando disponíveis.",
            "Dispensa a distribuição desse reprodutor nas contas em que o consumo de vídeo é feito exclusivamente pelo navegador.",
            "Alguns recursos do cliente podem faltar no site. Compras e aluguéis continuam vinculados à conta Amazon e seguem seus prazos originais.");
        yield return App("1424566A.147190DF3DE79", "Pinterest",
            "Aplicativo para pesquisar referências visuais e organizar imagens em pastas do Pinterest. A identidade técnica do pacote usa um código alfanumérico.",
            "Permite excluir este acesso da Store sem ter de reconhecer o nome numérico na lista de pacotes da edição.",
            "A conta e as pastas salvas no serviço permanecem online. Uma extensão de navegador para salvar imagens deve ser gerenciada no próprio navegador.");
        yield return App("king.com.CandyCrushSaga", "Candy Crush Saga",
            "Jogo de combinar peças da King que apareceu em imagens de consumo e em ofertas da Store. O pacote corresponde ao título original da série.",
            "Reduz a lista inicial de jogos em computadores compartilhados sem afetar os serviços de jogos do Windows.",
            "O jogador precisará reinstalar este título para continuar. O progresso depende da conta vinculada ao jogo e da sincronização realizada anteriormente.");
        yield return App("king.com.CandyCrushSodaSaga", "Candy Crush Soda Saga",
            "Variação da série Candy Crush com fases e objetivos próprios. O Windows registra o jogo Soda Saga sob uma identidade distinta da versão original.",
            "Permite tirar apenas o Soda Saga da implantação e conservar os outros jogos da King que tenham sido selecionados para a mídia.",
            "Atalhos que apontam para esta edição podem ficar sem destino. Instalar outra variante da franquia não recupera as fases do Soda Saga.");
        yield return App("king.com.CandyCrushFriends", "Candy Crush Friends Saga",
            "Jogo da King com personagens e desafios específicos da edição Friends. Pode coexistir com Candy Crush Saga e Soda Saga na mesma instalação.",
            "Evita provisionar a variante Friends em máquinas que precisam de uma lista de jogos reduzida e previsível.",
            "Quem precisar dos desafios e personagens do Friends terá de obter o mesmo título na loja e conferir se o progresso foi sincronizado.");
        yield return App("king.com.FarmHeroesSaga", "Farm Heroes Saga",
            "Jogo casual da King com fases temáticas de fazenda. Algumas imagens do Windows o oferecem junto com outros títulos da mesma editora.",
            "Dispensa a instalação desse jogo na criação de contas escolares ou de trabalho e preserva os demais títulos provisionados.",
            "O acesso às fases depende de uma nova instalação do Farm Heroes Saga. O serviço de sincronização do jogo pode exigir uma conta própria.");
        yield return App("AdobeSystemsIncorporated.AdobePhotoshopExpress", "Adobe Photoshop Express",
            "Editor de imagens com ferramentas de retoque e filtros rápidos. Este pacote da Store corresponde ao Photoshop Express, um produto distinto do Adobe Express.",
            "Permite padronizar o tratamento de imagens em outro editor sem instalar o Photoshop Express para cada novo perfil.",
            "A opção de editar fotos com este cliente ficará indisponível. Uma instalação do Photoshop de desktop administrada pela Creative Cloud seguirá seu próprio ciclo de atualização.");
        yield return App("DropboxInc.Dropbox", "Dropbox da Microsoft Store",
            "Aplicativo da Store para acessar arquivos e pastas do Dropbox. A instalação clássica do sincronizador de desktop pode existir no mesmo computador.",
            "Evita incluir este cliente nas contas que usam outro provedor de arquivos ou uma edição do Dropbox administrada pela organização.",
            "O acesso a arquivos disponíveis somente na nuvem exigirá o site ou outro cliente configurado. Confirme o método de sincronização antes de mudar de aplicativo.");
        yield return App("DropboxInc.DropboxOEM", "Dropbox oferecido pelo fabricante",
            "Pacote fornecido em computadores de alguns fabricantes para apresentar o Dropbox ou oferecer a configuração do serviço durante o primeiro uso.",
            "Evita distribuir a oferta do fabricante para novos usuários e permite instalar separadamente a versão adotada pela empresa.",
            "O usuário pode perder o caminho para ativar uma promoção vinculada ao equipamento. Instaladores de desktop fornecidos pelo fabricante podem continuar presentes.");
        yield return App("AdobeSystemsIncorporated.AdobeLightroom", "Adobe Lightroom da Microsoft Store",
            "Versão do Lightroom distribuída pela Microsoft Store para editar e organizar fotografias com os serviços da conta Adobe.",
            "Evita distribuir o editor fotográfico às novas contas em estações que já usam outra ferramenta de tratamento de imagens.",
            "Os usuários precisarão de um cliente compatível para retomar as edições. Confirme a sincronização das fotos e a disponibilidade dos originais antes de migrar.");
        yield return App("Microsoft.Whiteboard", "Microsoft Whiteboard",
            "Quadro branco colaborativo da Microsoft para escrever, desenhar e reunir anotações em grupo. Pode ser usado em conjunto com reuniões do Teams.",
            "Permite dispensar o aplicativo dedicado em ambientes onde as equipes já usam a versão web ou outra ferramenta de colaboração.",
            "A abertura de links para quadros no aplicativo local dependerá de reinstalação. Confira o acesso à versão web e as regras da organização antes de remover.");
        yield return App("MicrosoftCorporationII.MicrosoftFamily", "Microsoft Family Safety",
            "Interface do grupo familiar da Microsoft para consultar atividades, combinar limites de uso e gerenciar contas da família em computadores compatíveis.",
            "Dispensa a interface familiar em estações de trabalho institucionais cujas restrições são administradas pela organização.",
            "Os responsáveis podem perder o acesso direto aos controles pelo aplicativo. As restrições configuradas na conta da família podem continuar valendo.");
        yield return App("Microsoft.MicrosoftJournal", "Microsoft Journal",
            "Caderno digital desenhado para escrita à mão com caneta, organização de páginas e anotações em dispositivos com suporte a tinta digital.",
            "Dispensa a instalação do caderno em computadores sem uso de caneta e preserva o mecanismo de escrita utilizado por outros aplicativos.",
            "Cadernos existentes podem exigir o Journal para edição. Confira como os usuários vão abrir seus arquivos antes de preparar a nova instalação.");
        yield return App("Microsoft.Print3D", "Microsoft Print 3D",
            "Aplicativo legado para preparar modelos tridimensionais e encaminhá-los a impressoras 3D compatíveis com as interfaces do Windows.",
            "Evita incluir o utilitário em estações sem impressora 3D ou que usam exclusivamente o programa do fabricante do equipamento.",
            "O preparo de modelos pelo Print 3D ficará indisponível. Em versões recentes do Windows pode ser difícil obter o aplicativo novamente na loja.");
        yield return App("Microsoft.4297127D64EC6", "Minecraft Launcher",
            "Iniciador do Minecraft distribuído pela Microsoft Store para acessar edições do jogo vinculadas à conta do jogador e gerenciar sua execução.",
            "Dispensa o ponto de entrada para o Minecraft em novas contas sem remover os serviços compartilhados de jogos da Microsoft.",
            "O jogador pode precisar reinstalar o iniciador para acessar os jogos. Cada edição do Minecraft pode ter seu próprio pacote e mundos salvos separadamente.");
        yield return App("Microsoft.OneDriveSync", "Integração do OneDrive",
            "Pacote associado ao cliente que sincroniza pastas locais com o OneDrive. O instalador de desktop e o comando executado na entrada do usuário têm outro ciclo de implantação.",
            "Retira esse pacote dos novos perfis em estações que usam outro provedor de arquivos. Para remover também os instaladores de sistema e bloquear a sincronização, consulte o ajuste do OneDrive.",
            "O cliente de desktop pode continuar presente. Antes de restringir a sincronização, baixe os arquivos sob demanda e valide o backup de Documentos, Imagens e Área de Trabalho.", Risk.Advanced);
        yield return App("Microsoft.Copilot", "Microsoft Copilot",
            "Aplicativo independente do assistente de IA para consumidores. Conversas e pedidos de resumo são enviados ao serviço online. O cliente atual substituiu a experiência da barra lateral nas versões atualizadas do Windows 10 e 11.",
            "Evita distribuir o cliente de conversa aos novos usuários de uma estação compartilhada.",
            "O atalho ou a tecla Copilot pode perder o destino. A remoção deixa disponíveis outras formas de acesso, como o navegador e o aplicativo Microsoft 365 Copilot.");
        yield return App("Microsoft.Windows.Ai.Copilot.Provider", "Provedor do Copilot",
            "Componente que integra o Copilot à interface do Windows em compilações que disponibilizam esse provedor. Ele pode existir independentemente do aplicativo de conversa.",
            "Identificar o provedor ajuda a distinguir um atalho integrado ao sistema de uma cópia do aplicativo Microsoft Copilot distribuída pela loja.",
            "Recursos integrados de IA e atalhos podem falhar. Algumas compilações protegem o provedor. Para retirar só o cliente de conversa, confira a identidade Microsoft.Copilot.", Risk.Advanced);
        yield return App("MicrosoftWindows.Client.AIX", "Host de experiências de IA do Windows",
            "O Windows 11 pode incluir este pacote de sistema na pasta SystemApps. Ele hospeda interfaces de IA associadas ao Recall, também chamado de Busca Rápida, em computadores compatíveis. Sua presença não indica que a captura de instantâneos esteja ativa.",
            "Reconhecer essa dependência permite manter o host e controlar a captura pela política de instantâneos ou administrar o recurso opcional Recall separadamente.",
            "Remover o host pode impedir a abertura de interfaces de IA e prejudicar a manutenção do Windows. A seleção é protegida. O pacote pode não aparecer no inventário de aplicativos provisionados.", Risk.Advanced);
        yield return App("Microsoft.GamingApp", "Xbox para PC",
            "Aplicativo que apresenta o catálogo do Game Pass, instala jogos e administra a biblioteca do Xbox.",
            "Reduz atalhos de entretenimento em dispositivos destinados ao trabalho.",
            "Instalar e gerenciar títulos pelo Game Pass ficará mais difícil. Jogos podem solicitar que o aplicativo seja reinstalado.");
        yield return App("Microsoft.XboxApp", "Companheiro de Console Xbox",
            "Cliente descontinuado que conectava o PC à conta Xbox e ao console. Imagens antigas podem conservar essa identidade mesmo após a migração para o Xbox para PC.",
            "Evita fornecer um cliente legado em imagens antigas do Windows 10.",
            "A integração de console que dependia desse cliente deixa de estar disponível. O aplicativo Xbox atual tem outro pacote.");
        yield return App("Microsoft.XboxIdentityProvider", "Provedor de identidade do Xbox",
            "Autentica a conta Xbox dentro dos jogos compatíveis. O jogo pode solicitar essa identidade mesmo quando o usuário já entrou no Windows com uma conta Microsoft.",
            "Em terminais sem jogos, permite dispensar a integração de entrada na rede Xbox sem retirar o cliente da Microsoft Store.",
            "Remover o Xbox Identity Provider impede o login em jogos da Microsoft Store e do PC Game Pass que dependem dele. Recursos multijogador e salvamentos na nuvem podem ficar inacessíveis.", Risk.Advanced);
        yield return App("Microsoft.XboxGamingOverlay", "Xbox Game Bar",
            "Sobreposição de jogos com captura de clipes, métricas, bate-papo e atalhos acessíveis por Win + G.",
            "Evita abrir a sobreposição em PCs que usam outras ferramentas de captura.",
            "Atalhos e controles podem solicitar um aplicativo para o protocolo ms-gamingoverlay. Capturas integradas e painéis deixam de funcionar.");
        yield return App("Microsoft.XboxGameOverlay", "Sobreposição clássica do Xbox",
            "Integra comandos de jogos às versões antigas da barra do Xbox, permitindo abrir controles sobre o jogo sem sair da partida.",
            "Remove a oferta do componente legado em uma imagem sem uso de jogos.",
            "Alguns títulos e atalhos podem perder a interface de sobreposição. O pacote Xbox Gaming Overlay é distinto.");
        yield return App("Microsoft.Xbox.TCUI", "Interface de conta Xbox",
            "Exibe as caixas de diálogo que os jogos Xbox usam para selecionar a conta da partida, aceitar convites e interagir com outros jogadores.",
            "Permite omitir a interface em computadores que não usam a plataforma de jogos.",
            "Jogos podem não apresentar o seletor de conta ou convites, impedindo autenticação e multijogador.", Risk.Advanced);
        yield return App("Microsoft.XboxSpeechToTextOverlay", "Transcrição de voz do Xbox",
            "Sobreposição de acessibilidade que ajuda a converter fala e texto em jogos compatíveis.",
            "Pode ser dispensada em postos sem aplicativos ou comunicação do Xbox.",
            "Participantes que dependem de transcrição ou leitura de mensagens perdem uma função de acessibilidade.");
        yield return App("Microsoft.GamingServices", "Serviços de jogos da Microsoft",
            "Fornece a infraestrutura local para instalar, atualizar e executar diversos títulos distribuídos pelo Xbox e pela Store.",
            "A remoção só faz sentido em uma imagem especializada e sem jogos dependentes.",
            "O Game Pass e títulos adquiridos podem deixar de iniciar. Reinstalar somente o aplicativo Xbox pode ser insuficiente.", Risk.Advanced);
        yield return App("Clipchamp.Clipchamp", "Clipchamp",
            "Editor de vídeo que organiza clipes, imagens, títulos e áudio em uma linha do tempo e exporta o resultado como arquivo de vídeo.",
            "Reduz a oferta de ferramentas criativas em terminais que só executam aplicativos de escritório.",
            "Atalhos de edição de vídeo poderão abrir a Store ou ficar sem destino. Instale outro editor se necessário.", Risk.Safe);
        yield return App("MSTeams", "Microsoft Teams unificado",
            "Cliente de reuniões, mensagens e chamadas que reúne contas pessoais, profissionais e escolares. Empresas também podem provisioná-lo em uma etapa posterior de implantação.",
            "Evita instalar o cliente em estações sem contas de colaboração ou que usam outra plataforma.",
            "Links de reunião poderão depender do navegador. Chamadas, alertas e integrações locais do Teams podem ficar indisponíveis.");
        yield return App("MicrosoftTeams", "Teams pessoal e Chat",
            "Cliente que abria conversas e chamadas pessoais pelo botão Chat da barra de tarefas nas primeiras versões do Windows 11.",
            "Remove o cliente antigo de computadores que adotam outra solução de comunicação.",
            "O botão Chat pode perder destino ou oferecer uma reinstalação. O novo cliente MSTeams é distribuído separadamente.");
        yield return App("Microsoft.BingWeather", "Clima do MSN",
            "Aplicativo do MSN que apresenta condições atuais, previsão por hora e alertas meteorológicos para os locais escolhidos pelo usuário.",
            "Evita uma instalação dedicada à previsão do tempo e suas notificações.",
            "Atalhos do aplicativo podem ficar indisponíveis. A previsão exibida em Widgets pode continuar por outra fonte.", Risk.Safe);
        yield return App("Microsoft.BingNews", "Notícias do MSN",
            "Leitor do MSN que reúne manchetes, artigos e destaques em uma seleção personalizada pelos tópicos de interesse do usuário.",
            "Retira o leitor de notícias e seus alertas em estações voltadas ao atendimento ao público.",
            "O leitor dedicado deixará de abrir links compatíveis. Manchetes do Edge e de Widgets têm controles próprios.", Risk.Safe);
        yield return App("Microsoft.BingFinance", "Finanças do MSN",
            "Aplicativo legado do Bing Finance para acompanhar notícias econômicas, cotações e listas de ativos. Pode aparecer em imagens antigas do Windows 10 mesmo quando a organização já usa um portal financeiro.",
            "Dispensa o leitor de cotações e seus atalhos em máquinas coletivas. Os usuários ainda podem consultar o portal escolhido no navegador.",
            "Listas salvas pelo aplicativo e links associados ao cliente podem ficar inacessíveis. Confira as fontes de dados usadas pelos usuários antes da migração.", Risk.Safe);
        yield return App("Microsoft.BingSports", "Esportes do MSN",
            "Cliente legado do Bing Sports que exibia placares, calendários de jogos e notícias de equipes. A ficha se aplica a mídias antigas que ainda trazem o pacote.",
            "Evita instalar o leitor esportivo e seus atalhos em perfis destinados ao trabalho ou ao atendimento público.",
            "Links que abriam o aplicativo ficam sem destino e as preferências de times salvas localmente podem não migrar para o portal da web.", Risk.Safe);
        yield return App("Microsoft.MicrosoftSolitaireCollection", "Microsoft Solitaire Collection",
            "Reúne jogos de cartas como Paciência, Spider e FreeCell. A integração com a conta Xbox permite acompanhar desafios e progresso.",
            "Evita distribuir a coleção de jogos casuais em perfis de trabalho ou em laboratórios de ensino.",
            "Os jogos de cartas e desafios locais ficam indisponíveis até a reinstalação.", Risk.Safe);
        yield return App("Microsoft.Windows.DevHome", "Dev Home",
            "Painel para configurar o ambiente de desenvolvimento, acompanhar repositórios e monitorar recursos do computador. O Dev Home foi descontinuado em maio de 2025, mas pode constar em imagens anteriores.",
            "Evita provisionar um painel especializado em imagens de uso geral.",
            "Atalhos e fluxos de configuração que chamam o Dev Home podem falhar. O Terminal e o subsistema Linux são independentes.", Risk.Safe);
        yield return App("Microsoft.WindowsStore", "Microsoft Store",
            "Catálogo usado para instalar, atualizar e recuperar aplicativos da Microsoft Store. Ele também participa da aquisição de aplicativos pagos com o componente de compras da loja.",
            "Manter a loja preserva um canal de atualização de aplicativos e codecs. Em ambientes gerenciados, prefira restringir o acesso dos usuários por política.",
            "ALERTA CRÍTICO. A Microsoft não dá suporte à desinstalação da Store. A remoção pode interromper instalações, atualizações e verificações de licença. A recuperação com suporte pode exigir restaurar ou reinstalar o Windows. O WinForge bloqueia esta operação.", Risk.Advanced);
        yield return App("Microsoft.StorePurchaseApp", "Compras da Microsoft Store",
            "Oferece componentes da experiência de compra, aquisição e confirmação de licenças da Store.",
            "Permite identificar a dependência a manter em imagens que usam a loja.",
            "Compras e confirmação de licenças podem falhar mesmo que a janela da Microsoft Store abra normalmente.", Risk.Advanced);
        yield return App("Microsoft.DesktopAppInstaller", "Instalador de Aplicativos e WinGet",
            "Fornece a abertura de pacotes MSIX e App Installer e distribui o gerenciador de pacotes WinGet.",
            "Manter preserva um método de instalação e automação usado por equipes de suporte e desenvolvimento.",
            "Remover pode quebrar scripts que chamam winget e o fluxo gráfico de instalação de pacotes assinados.", Risk.Advanced);
        yield return App("Microsoft.WindowsTerminal", "Terminal do Windows",
            "Hospeda sessões de PowerShell, Prompt de Comando e outros shells em guias e perfis.",
            "É possível omitir o emulador moderno em ambientes com console alternativo validado.",
            "Atalhos que chamam wt.exe e perfis do Terminal deixam de funcionar. Os interpretadores de comandos são componentes distintos.");
        yield return App("Microsoft.WindowsNotepad", "Bloco de Notas",
            "Editor de texto simples usado para abrir arquivos de configuração, registros em texto e scripts.",
            "Uma imagem com editor alternativo pode dispensar o aplicativo moderno.",
            "Associações de arquivos .txt e rotinas que usam notepad.exe podem deixar de abrir um editor.");
        yield return App("Microsoft.WindowsCalculator", "Calculadora",
            "Oferece cálculo básico, científico e de programação, além de conversões de unidades.",
            "Permite retirar uma ferramenta de uso geral em dispositivos de finalidade única.",
            "O atalho de calculadora de teclados e programas que chamam calc.exe pode perder o destino.", Risk.Safe);
        yield return App("Microsoft.Paint", "Paint",
            "Editor de imagens do Windows 11 que permite recortar capturas, fazer anotações e salvar desenhos em formatos como PNG e JPEG.",
            "Evita distribuir um segundo editor quando a organização já definiu outro aplicativo para imagens.",
            "Atalhos de edição e associações com mspaint.exe podem deixar de funcionar.", Risk.Safe);
        yield return App("Microsoft.MSPaint", "Paint 3D",
            "Editor de imagens e objetos tridimensionais que vinha em algumas edições do Windows 10. O Paint 3D saiu da loja em novembro de 2024 e pode persistir em imagens atualizadas.",
            "Retira a ferramenta de modelagem de PCs que precisam somente de edição de imagens planas.",
            "O Paint comum não substitui as funções de modelagem. Verifique se os projetos podem ser abertos em outro aplicativo antes de remover o pacote.");
        yield return App("Microsoft.Windows.Photos", "Fotos",
            "Visualizador e gerenciador de imagens com edição simples, importação e organização de álbuns.",
            "Permite padronizar um visualizador alternativo e suas associações.",
            "Arquivos JPG, PNG e outros formatos podem ficar sem aplicativo padrão. Defina outro visualizador na instalação.");
        yield return App("Microsoft.ScreenSketch", "Ferramenta de Captura",
            "Captura parte da tela, uma janela ou toda a área de trabalho para anotações. Versões recentes no Windows 11 também gravam vídeo.",
            "Pode ser substituída por uma ferramenta homologada de captura em terminais especializados.",
            "Win + Shift + S e a tecla Print Screen podem deixar de abrir o recorte. A remoção não impede outros métodos de captura.");
        yield return App("Microsoft.WindowsCamera", "Câmera",
            "Permite visualizar o enquadramento, tirar fotos e gravar vídeos com uma webcam integrada ou conectada ao computador.",
            "Dispensa o aplicativo de captura em terminais sem câmera ou que usam um programa próprio para fotografar documentos.",
            "O aplicativo padrão de fotos pela webcam ficará indisponível. Navegadores e reuniões ainda podem usar o dispositivo.", Risk.Safe);
        yield return App("Microsoft.WindowsSoundRecorder", "Gravador de Som",
            "Grava áudio do microfone ou da entrada selecionada no Windows. Organiza as gravações locais para ouvir e compartilhar posteriormente.",
            "Dispensa o gravador integrado em computadores que utilizam outra ferramenta.",
            "Capturas de voz precisarão de um aplicativo alternativo. Permissões do microfone permanecem separadas.", Risk.Safe);
        yield return App("Microsoft.ZuneMusic", "Media Player e Groove Música",
            "Organiza a biblioteca de música e as listas de reprodução do usuário. A mesma identidade passou a fornecer o Media Player moderno, que também reproduz vídeos.",
            "Evita manter dois reprodutores em máquinas que padronizam outro programa para abrir áudio e vídeo.",
            "Associações de áudio e playlists podem ficar sem player. O Windows Media Player clássico é administrado separadamente.");
        yield return App("Microsoft.ZuneVideo", "Filmes e TV",
            "Reprodutor de vídeo associado à biblioteca de filmes e programas da conta Microsoft.",
            "Evita um segundo reprodutor de vídeo quando a imagem já inclui uma alternativa.",
            "Conteúdo protegido associado à conta e certos links de reprodução podem exigir o aplicativo original.");
        yield return App("Microsoft.YourPhone", "Vincular ao Celular",
            "Vincula o telefone à sessão do Windows para receber notificações, enviar mensagens e atender chamadas. As funções disponíveis variam com o aparelho, a conexão e as permissões.",
            "Dispensa o compartilhamento de dados do celular por esse cliente em terminais coletivos.",
            "Os recursos de continuidade, chamadas e leitura de SMS pelo PC podem ficar indisponíveis.");
        yield return App("Microsoft.MicrosoftOfficeHub", "Microsoft 365 e Office Hub",
            "Central de acesso a arquivos e serviços do Microsoft 365, incluindo a experiência Copilot em versões recentes.",
            "Retira o aplicativo agregador quando programas e atalhos do Office são implantados separadamente.",
            "Links que abrem o Hub podem perder o destino. Word, Excel e o Copilot independente têm instalação própria.");
        yield return App("Microsoft.OutlookForWindows", "Novo Outlook para Windows",
            "Reúne as caixas de entrada, calendários e convites de contas pessoais e profissionais. É o sucessor dos aplicativos Email e Calendário do Windows.",
            "Permite usar um cliente corporativo diferente já preparado para as contas da organização.",
            "Convites e links de email podem ficar sem associação. O Outlook clássico e os serviços de email têm distribuição independente.");
        yield return App("microsoft.windowscommunicationsapps", "Email e Calendário clássicos",
            "Clientes de email e calendário que acompanhavam o Windows 10 e as primeiras edições do Windows 11. O suporte terminou em dezembro de 2024 e a Microsoft direcionou os usuários para o novo Outlook.",
            "Remove um cliente legado quando a organização já concluiu a migração.",
            "Links de email e convites precisarão de um novo cliente. Confirme a disponibilidade dos dados na conta de origem.");
        yield return App("Microsoft.GetHelp", "Obter Ajuda",
            "Canal integrado de orientação, solução de problemas e encaminhamento ao suporte da Microsoft.",
            "Dispensa o aplicativo de assistência em um ambiente atendido por equipe local.",
            "Soluções de problemas das Configurações podem depender dele para iniciar diagnósticos e solicitar suporte.");
        yield return App("Microsoft.Getstarted", "Introdução e Dicas",
            "Apresenta tutoriais de primeiros passos e dicas sobre atalhos, configurações e recursos incluídos em atualizações do Windows.",
            "Encurta a lista de programas para equipes que já recebem treinamento.",
            "Novos usuários perdem os tutoriais integrados. A remoção preserva os canais de diagnóstico do aplicativo Obter Ajuda.", Risk.Safe);
        yield return App("Microsoft.WindowsFeedbackHub", "Hub de Feedback",
            "Recebe relatos de erros, sugestões e dados apresentados voluntariamente para análise.",
            "Dispensa o canal integrado de envio de sugestões em instalações de uso restrito.",
            "O atalho Win + F pode perder o destino e o envio de relatos técnicos ficará menos prático.", Risk.Safe);
        yield return App("Microsoft.MicrosoftStickyNotes", "Notas Autoadesivas",
            "Permite criar pequenas notas na área de trabalho e sincronizá-las com contas compatíveis.",
            "Retira o bloco de lembretes em terminais sem dados pessoais persistentes.",
            "O usuário pode perder acesso às notas pelo cliente local. Confirme a sincronização antes de migrar perfis.");
        yield return App("Microsoft.WindowsAlarms", "Relógio",
            "Reúne alarmes, temporizadores, relógios mundiais e cronômetro. As versões recentes também organizam sessões de foco com intervalos.",
            "Dispensa esses utilitários em quiosques que exibem somente o aplicativo de atendimento.",
            "Alarmes e sessões de foco que usam esse aplicativo deixarão de estar disponíveis.", Risk.Safe);
        yield return App("Microsoft.WindowsMaps", "Mapas",
            "Aplicativo de consulta de rotas e mapas que deixou de vir pré-instalado no Windows 11 a partir da versão 24H2. A distribuição pela Store terminou em julho de 2025.",
            "Remove o atalho de um cliente descontinuado em imagens antigas e permite orientar o usuário para outro serviço de mapas.",
            "Planeje outro destino para links de localização e rotas. Os arquivos de mapas offline e o serviço MapsBroker têm manutenção própria.", Risk.Safe);
        yield return App("MicrosoftWindows.Client.WebExperience", "Windows Web Experience Pack",
            "Fornece o painel de Widgets do Windows 11 e componentes da interface que exibem conteúdo da Web, como notícias e previsão do tempo.",
            "Remover só é apropriado em uma imagem de teste que dispense todas as integrações dependentes.",
            "Widgets, painéis conectados e partes do shell podem quebrar. Prefira a política que desliga apenas os Widgets.", Risk.Advanced);
        yield return App("Microsoft.MicrosoftEdge.Stable", "Microsoft Edge • integração do navegador",
            "Pacote que permite ao navegador de desktop exibir notificações do sistema e fixar sites no menu Iniciar ou na barra de tarefas. A versão dessa integração pode diferir da versão do navegador.",
            "Identificar o pacote evita confundir a integração com a instalação do navegador. Manter a integração preserva notificações e atalhos dos sites fixados.",
            "Retirar o pacote pode quebrar atalhos e notificações sem desinstalar o navegador. Preserve também o runtime WebView2, usado por programas que exibem conteúdo da Web em suas próprias janelas.", Risk.Advanced);
        yield return App("Microsoft.MicrosoftEdge", "Microsoft Edge herdado",
            "Navegador integrado a versões antigas do Windows 10, anterior à edição do Microsoft Edge baseada em Chromium.",
            "Identificar o cliente antigo permite avaliar os atalhos e sistemas a migrar em uma imagem legada.",
            "O shell e aplicativos podem depender de componentes dessa versão. A remoção direta pode ser bloqueada ou deixar links sem destino.", Risk.Advanced);
        yield return App("Microsoft.BingSearch", "Pesquisa na Web do Bing",
            "Integra a consulta a resultados da internet à experiência de pesquisa do Windows nas versões que separam esse provedor.",
            "Pode reduzir a apresentação de resultados da web quando a estação é dedicada à pesquisa de arquivos locais.",
            "As consultas online integradas podem deixar de funcionar. A disponibilidade da remoção também varia conforme a região.");
        yield return App("Microsoft.Todos", "Microsoft To Do",
            "Organiza tarefas, datas de entrega e lembretes em listas que podem ser sincronizadas com outros dispositivos pela conta do usuário.",
            "Permite adotar um único organizador quando outra ferramenta gerencia as tarefas da equipe.",
            "O acesso local a listas, lembretes e integrações de produtividade pode ser perdido. Verifique a sincronização antes da migração.", Risk.Safe);
        yield return App("Microsoft.PowerAutomateDesktop", "Power Automate para desktop",
            "Cliente para criar fluxos que automatizam ações entre janelas, arquivos e programas do computador.",
            "Pode ser omitido em terminais sem processos automatizados ou com outra solução gerenciada.",
            "Fluxos de desktop podem deixar de abrir ou executar. Verifique se a equipe de operações depende do cliente.");
        yield return App("MicrosoftWindows.CrossDevice", "Experiências entre dispositivos",
            "Componente de integração entre o Windows e dispositivos móveis em versões recentes do sistema.",
            "Permite identificar uma dependência adicional em estações sem integração com telefones.",
            "Acesso a recursos do telefone pelo Explorador e o uso da câmera do celular no computador podem falhar.", Risk.Advanced);
        yield return App("MicrosoftCorporationII.QuickAssist", "Assistência Rápida da Store",
            "Aplicativo de assistência remota que permite compartilhar a tela com um técnico. O usuário autoriza a conexão e pode permitir o controle do computador.",
            "Dispensa um segundo canal de suporte em imagens que utilizam uma ferramenta corporativa própria.",
            "Chamados assistidos e o atalho Ctrl + Win + Q podem deixar de funcionar. O aplicativo da Store depende do WebView2. Remover a versão antiga de recurso sob demanda é uma operação separada.");
        yield return App("Microsoft.People", "Pessoas",
            "Central de contatos associada ao email e às contas do Windows em versões anteriores. O suporte à experiência Pessoas terminou em dezembro de 2024 junto com o suporte a Email e Calendário.",
            "Pode ser omitida quando a equipe já usa o catálogo de contatos do cliente de email atual.",
            "Atalhos de pessoas e algumas experiências antigas de compartilhamento podem perder a busca de contatos.");
        yield return App("Microsoft.SkypeApp", "Skype",
            "Cliente de comunicação distribuído pela Store em imagens anteriores à migração para o Teams.",
            "Retira atalhos e um cliente legado em organizações que já mudaram de plataforma.",
            "Links associados ao Skype podem perder o destino. Confirme a migração do histórico e dos contatos necessários.", Risk.Safe);
        yield return App("Microsoft.Office.OneNote", "OneNote para Windows 10",
            "Aplicativo de blocos de anotações distribuído pela Store, distinto da versão desktop do Office.",
            "Permite evitar dois clientes de anotações após a migração para a versão desktop.",
            "Cadernos ainda não sincronizados e links associados ao cliente antigo exigem atenção antes de migrar a conta.");
        yield return App("Microsoft.Microsoft3DViewer", "Visualizador 3D",
            "Abre modelos tridimensionais para girar a peça, observar detalhes da geometria e conferir como a iluminação afeta os materiais.",
            "Dispensa um visualizador especializado em computadores que lidam apenas com documentos comuns.",
            "Modelos 3D podem ficar sem aplicativo associado. Verifique se a equipe usa a ferramenta para validar arquivos de projeto.", Risk.Safe);
        yield return App("Microsoft.MixedReality.Portal", "Portal de Realidade Mista",
            "Auxilia a configuração e o uso de visores compatíveis com o Windows Mixed Reality. O Windows 11 removeu a plataforma e o portal a partir da versão 24H2.",
            "Pode ser dispensado em ambientes sem equipamentos de realidade mista.",
            "Visores e jogos ligados ao Windows Mixed Reality, inclusive pela integração com o SteamVR, podem perder a inicialização em máquinas legadas.");
        yield return App("Microsoft.HEIFImageExtension", "Extensões de imagem HEIF",
            "Adiciona suporte ao contêiner de fotos HEIF usado, por exemplo, em fotografias de celulares no formato HEIC.",
            "Manter ajuda o Explorador e o Fotos a exibir imagens diretamente do telefone.",
            "Miniaturas e abertura de fotos podem falhar sem o pacote. Certas imagens também precisam do codec HEVC.");
        yield return App("Microsoft.WebMediaExtensions", "Extensões de mídia da Web",
            "Fornece componentes para interpretar mídias em contêineres e codecs abertos, como Ogg, Vorbis e Theora.",
            "Conserva a compatibilidade com arquivos de áudio e vídeo reproduzidos pelas APIs de mídia do sistema.",
            "Sem as extensões, alguns programas perdem reprodução ou áudio nesses formatos. Reprodutores com codecs próprios podem se comportar de outro modo.");
        yield return App("Microsoft.RawImageExtension", "Extensão de imagem RAW",
            "Permite visualizar arquivos brutos de câmeras fotográficas compatíveis e seus metadados no Windows.",
            "Manter facilita selecionar imagens pelo Explorador antes de abrir o programa de revelação.",
            "Fotos em formatos RAW podem perder miniaturas, metadados e prévias em aplicativos do sistema.", Risk.Safe);
        yield return App("Microsoft.WebpImageExtension", "Extensão de imagem WebP",
            "Implementa leitura do formato de imagem WebP para programas que usam os componentes gráficos do Windows.",
            "Permite consultar arquivos baixados da web sem precisar convertê-los ou abrir o navegador.",
            "A exibição de arquivos WebP no Explorador, editores e visualizadores que usam o codec do sistema pode falhar.");
        yield return App("Microsoft.VP9VideoExtensions", "Extensões de vídeo VP9",
            "Fornece suporte à decodificação do formato VP9 em aplicativos que usam a plataforma de mídia do Windows.",
            "Ajuda na reprodução de vídeos WebM com VP9 por programas sem decodificador incorporado.",
            "Vídeos podem deixar de abrir ou reproduzir apenas o áudio. O suporte de outros codecs não substitui o VP9.");
        yield return App("Microsoft.HEVCVideoExtension", "Extensões de vídeo HEVC",
            "Adiciona suporte ao vídeo HEVC ou H.265 e à decodificação de determinadas fotos HEIC.",
            "Ajuda na reprodução de vídeos de celulares e câmeras e na abertura de imagens comprimidas.",
            "Remover pode interromper vídeos e fotos recentes. Reinstalar o pacote pode exigir licença ou fornecimento pelo fabricante.");
        yield return App("Microsoft.AV1VideoExtension", "Extensão de vídeo AV1",
            "Disponibiliza a decodificação de vídeo AV1 a aplicativos que usam o mecanismo de mídia do Windows.",
            "Preserva o suporte a vídeos recentes em programas que dependem de codecs fornecidos pelo sistema.",
            "Vídeos AV1 podem ficar indisponíveis. A aceleração de hardware também depende da GPU e do driver.");
        yield return App("Microsoft.MPEG2VideoExtension", "Extensão de vídeo MPEG-2",
            "Adiciona decodificação de vídeo MPEG-2 a aplicativos compatíveis com a plataforma de mídia do Windows.",
            "É útil para gravações de TV e arquivos de vídeo antigos armazenados nesse formato.",
            "Programas sem codec próprio podem perder a reprodução de arquivos MPEG-2. DVDs comerciais podem exigir software adicional.");
        yield return App("Microsoft.VCLibs.140.00", "Bibliotecas de execução Visual C++ 14",
            "Dependência compartilhada por aplicativos empacotados que usam bibliotecas nativas do Visual C++.",
            "Manter assegura a disponibilidade das funções nativas exigidas pelos aplicativos que declaram esse pacote.",
            "A remoção pode impedir instalação, atualização e abertura de vários aplicativos da Store de uma vez.", Risk.Advanced);
        yield return App("Microsoft.VCLibs.140.00.UWPDesktop", "Visual C++ para aplicativos desktop empacotados",
            "Bibliotecas de execução para programas desktop que usam a distribuição em pacotes do Windows.",
            "Preserva a compatibilidade de programas empacotados em cada arquitetura instalada.",
            "Remover pode impedir a abertura de utilitários do sistema. Um redistribuível MSI ou EXE não satisfaz necessariamente a dependência do pacote.", Risk.Advanced);
        yield return App("Microsoft.NET.Native.Framework.2.2", "Bibliotecas do .NET Native 2.2",
            "Coleção compartilhada de bibliotecas que aplicativos UWP compilados para .NET Native podem exigir.",
            "Manter preserva as APIs da versão solicitada pelos aplicativos provisionados.",
            "Outras versões do .NET ou runtimes modernos não substituem necessariamente essa identidade. A ativação de aplicativos pode falhar.", Risk.Advanced);
        yield return App("Microsoft.NET.Native.Runtime.2.2", "Runtime do .NET Native 2.2",
            "Fornece suporte de execução aos aplicativos UWP compilados com a cadeia de ferramentas .NET Native 2.2.",
            "Evita quebrar a cadeia de dependências de aplicativos que solicitam esse ambiente de execução.",
            "A remoção pode impedir a inicialização de vários aplicativos. A dependência pode existir em mais de uma arquitetura.", Risk.Advanced);
        yield return App("Microsoft.UI.Xaml.2.8", "Biblioteca de interface WinUI 2.8",
            "Fornece controles e estilos XAML compartilhados por aplicativos UWP que dependem dessa versão do WinUI.",
            "Conservar a biblioteca preserva os controles gráficos e recursos visuais de múltiplos programas.",
            "A interface de programas da Store pode falhar na abertura. Versões mais novas podem ter identidade de pacote diferente.", Risk.Advanced);
    }
}
