using static WinForge.KnowledgeBase.Risk;

namespace WinForge.KnowledgeBase;

public static partial class Catalog
{
    private static IEnumerable<TweakDefinition> Privacy()
    {
        const string area = "Privacidade e telemetria";

        yield return Tweak("diagnostics", area, "Solicitar o nível mínimo de telemetria do Windows",
            "A política AllowTelemetry solicita o nível zero. Nas edições Enterprise, Education e IoT Enterprise compatíveis, desliga o envio de dados de diagnóstico do Windows. Nas demais, o sistema pode manter o nível obrigatório.",
            "Reduz a saída de diagnósticos de uso e de falhas em uma frota com requisitos de minimização de dados. O serviço DiagTrack tem controle separado.",
            "Relatórios de integridade e análises corporativas podem perder informações. Não bloqueia o tráfego necessário de ativação, atualização ou aplicativos de terceiros.",
            Risk.Advanced, Policy("DataCollection", "AllowTelemetry", 0));

        yield return Tweak("feedback", area, "Silenciar pedidos de avaliação",
            "Oculta as notificações que perguntam como foi usar uma função do Windows. O Hub de Feedback continua disponível.",
            "Evita interrupções em terminais compartilhados, laboratórios e apresentações.",
            "As pessoas precisarão abrir o Hub manualmente para relatar problemas. Os dados de diagnóstico seguem uma configuração separada.",
            Safe, Policy("DataCollection", "DoNotShowFeedbackNotifications", 1));

        yield return Tweak("ad-id", area, "Desativar o ID de anúncio",
            "Bloqueia o identificador que os aplicativos podem usar para associar preferências e anúncios ao mesmo perfil do Windows.",
            "Dificulta a personalização baseada no uso de vários aplicativos.",
            "Os anúncios ainda podem aparecer. Sites, cookies e identificadores criados por outros fornecedores continuam sujeitos às próprias regras.",
            Safe, Policy("AdvertisingInfo", "DisabledByGroupPolicy", 1));

        yield return Tweak("tailored", area, "Evitar dicas baseadas em diagnóstico",
            "Impede que o Windows use dados de diagnóstico para adaptar recomendações ao comportamento de cada novo usuário.",
            "Separa a coleta de dados técnicos da personalização de sugestões e ofertas.",
            "Algumas dicas podem ser menos relevantes. A edição Home pode ignorar essa política de conteúdo.",
            Safe, UserPolicy("CloudContent", "DisableTailoredExperiencesWithDiagnosticData", 1));

        yield return Tweak("activity", area, "Desativar o histórico de atividades",
            "Desliga o feed de atividades, a publicação de eventos por aplicativos compatíveis e seu envio para uso entre dispositivos.",
            "Diminui o registro de tarefas recentes em instalações que ainda oferecem a Linha do Tempo.",
            "Pode impedir a retomada de atividades em outro computador. Versões recentes já retiraram parte dessa experiência. O histórico próprio de cada aplicativo é independente.",
            Moderate, Policy("System", "EnableActivityFeed", 0), Policy("System", "PublishUserActivities", 0), Policy("System", "UploadUserActivities", 0));

        yield return Tweak("clipboard-cloud", area, "Manter a área de transferência local",
            "Bloqueia a sincronização pela nuvem do que o usuário copia no Windows. Copiar e colar no mesmo computador continua disponível.",
            "Reduz a circulação de textos e imagens potencialmente confidenciais entre dispositivos da conta.",
            "Não será possível copiar em um PC e colar em outro pelo recurso do Windows. O redirecionamento da Área de Trabalho Remota tem regras próprias.",
            Safe, Policy("System", "AllowCrossDeviceClipboard", 0));

        yield return Tweak("clipboard-history", area, "Desativar o histórico de cópias",
            "Desabilita o painel do Windows que guarda vários itens copiados, acessível por Win + V.",
            "Evita que o próximo usuário de uma sessão encontre textos copiados anteriormente nesse painel.",
            "O usuário perde o acesso a itens fixados e a cópias anteriores. Aplicativos de terceiros ainda podem manter seu próprio histórico.",
            Moderate, Policy("System", "AllowClipboardHistory", 0));

        yield return Tweak("location", area, "Restringir a localização do dispositivo",
            "Desliga o recurso de localização da plataforma Windows para todos os usuários da máquina.",
            "Limita o uso de dados geográficos pelos aplicativos que consultam a plataforma.",
            "Mapas, previsão do tempo, fuso horário automático e Localizar meu dispositivo podem falhar. Sites ainda podem estimar a região pelo endereço IP.",
            Moderate, Policy("LocationAndSensors", "DisableLocation", 1));

        yield return Tweak("cloud-search", area, "Excluir resultados da nuvem da pesquisa",
            "Limita a pesquisa do Windows ao desativar a consulta a origens na nuvem, como arquivos do OneDrive associados à conta.",
            "Ajuda a separar os documentos locais dos recursos de trabalho pesquisados pela rede.",
            "Documentos disponíveis apenas online poderão sumir dos resultados. A pesquisa da web e arquivos já baixados seguem caminhos distintos.",
            Moderate, Policy("Windows Search", "AllowCloudSearch", 0));

        yield return Tweak("search-highlights", area, "Ocultar destaques da pesquisa",
            "Desativa os conteúdos em destaque, como ilustrações, datas e sugestões, na área de pesquisa do Windows.",
            "Deixa a abertura da pesquisa mais previsível em estações de atendimento.",
            "Usuários corporativos podem deixar de ver informações da organização. Só tem efeito nas versões que oferecem os destaques.",
            Safe, Policy("Windows Search", "EnableDynamicContentInWSB", 0));

        yield return Tweak("search-history", area, "Esquecer pesquisas do Explorador",
            "Impede o Explorador de Arquivos de guardar novas consultas na caixa de pesquisa e sugerir as buscas recentes.",
            "Mantém termos pesquisados fora das sugestões visíveis a quem usa o mesmo perfil.",
            "Consultas repetidas terão que ser digitadas novamente. Não limpa o histórico mantido pelo navegador.",
            Safe, UserPolicy("Explorer", "DisableSearchBoxSuggestions", 1));

        yield return Tweak("recent-docs", area, "Não manter uma lista de documentos recentes",
            "Restringe o acompanhamento de documentos abertos pelo shell do Windows e pelas listas de atalhos compatíveis.",
            "Reduz a exposição de nomes e caminhos de documentos em um computador compartilhado.",
            "O menu Iniciar e as listas de atalhos perdem parte da conveniência. Programas como editores podem manter listas internas.",
            Moderate, User(CurrentVersion + @"Policies\Explorer", "NoRecentDocsHistory", 1));

        yield return Tweak("start-suggestions", area, "Reduzir sugestões no menu Iniciar",
            "Desativa a preferência de sugestões ocasionais usada pelo menu Iniciar do Windows 10 para novos perfis.",
            "Abre espaço para os aplicativos escolhidos pelo usuário e reduz recomendações promocionais.",
            "Outras fontes de recomendações continuam ativas. O menu redesenhado do Windows 11 pode ignorar a preferência.",
            Safe, User(CurrentVersion + "ContentDeliveryManager", "SystemPaneSuggestionsEnabled", 0));

        yield return Tweak("promoted-apps", area, "Reduzir instalações de apps sugeridos",
            "Ajusta o Gerenciador de Entrega de Conteúdo do perfil padrão para recusar instalações silenciosas e ofertas de aplicativos da Microsoft ou do fabricante em novas contas.",
            "Reduz downloads automáticos e a presença de programas promocionais após a configuração inicial, mantendo o uso manual da Microsoft Store.",
            "São preferências que variam por versão. O Windows pode ignorá-las e utilitários oferecidos pelo fabricante podem faltar. A restauração de um backup, o menu Iniciar e os pacotes já provisionados têm controles próprios.",
            Moderate, User(CurrentVersion + "ContentDeliveryManager", "SilentInstalledAppsEnabled", 0),
            User(CurrentVersion + "ContentDeliveryManager", "PreInstalledAppsEnabled", 0),
            User(CurrentVersion + "ContentDeliveryManager", "OemPreInstalledAppsEnabled", 0));

        yield return Tweak("minimal-pins", area, "Iniciar só com Configurações e Explorador",
            "Substitui a lista inicial de atalhos fixados no Windows 11 por Configurações e Explorador de Arquivos. A política é aplicada uma vez e permite personalizar a lista depois.",
            "Evita atalhos promocionais como WhatsApp, Adobe Express e LinkedIn, inclusive quando o aplicativo ainda não foi baixado.",
            "Substitui os fixados iniciais e mantém os aplicativos instalados. A diretiva de grupo e a aplicação única requerem Windows 11 24H2 com KB5062660 (26100.4770) ou posterior em edição compatível. Políticas corporativas podem substituir a lista.",
            Moderate, Policy("Explorer", "ConfigureStartPins", 1),
            new Edit(Hive.Software, WinPolicy + "Explorer", "ConfigureStartPinsJSON", StartLayoutPath, RegistryType.ExpandString));

        yield return Tweak("consumer", area, "Desativar experiências de consumidor",
            "Pede ao Windows para omitir sugestões e promoções de aplicativos de consumo em estações gerenciadas.",
            "Reduz a oferta de atalhos e downloads promocionais após a criação de contas.",
            "A política requer uma edição compatível, como Enterprise ou Education. Home e Pro podem ignorá-la. Remova separadamente os pacotes provisionados e confira os atalhos do menu Iniciar.",
            Moderate, Policy("CloudContent", "DisableWindowsConsumerFeatures", 1));

        yield return Tweak("spotlight", area, "Desligar os Destaques do Windows",
            "Desativa o conjunto Windows Spotlight, que oferece imagens e recomendações em diferentes partes da interface, inclusive na tela de bloqueio.",
            "Reduz conteúdo baixado e deixa a apresentação dos computadores da organização mais uniforme.",
            "O usuário pode perder a rotação automática de imagens e dicas úteis. O suporte à política varia por edição.",
            Moderate, UserPolicy("CloudContent", "DisableWindowsSpotlightFeatures", 1));

        yield return Tweak("welcome", area, "Pular a apresentação de novidades",
            "Solicita que o Windows omita a experiência de boas-vindas exibida após atualizações ou mudanças de versão.",
            "Reduz interrupções no primeiro acesso de quem já conhece o sistema.",
            "Usuários podem não descobrir funções recém-instaladas. A política depende do suporte da edição a conteúdo de nuvem.",
            Safe, UserPolicy("CloudContent", "DisableWindowsSpotlightWindowsWelcomeExperience", 1));

        yield return Tweak("tips", area, "Ocultar dicas de uso do Windows",
            "Restringe as dicas contextuais que aparecem enquanto a pessoa explora a interface do sistema.",
            "Evita que avisos de aprendizado desviem a atenção durante demonstrações ou aulas.",
            "Usuários iniciantes terão menos orientação. Algumas edições podem ignorar a política e aplicações independentes ainda podem exibir dicas.",
            Safe, Policy("CloudContent", "DisableSoftLanding", 1));

        yield return Tweak("copilot", area, "Desligar o painel antigo do Copilot",
            "Aplica a política de usuário do Copilot integrado à barra de tarefas das versões compatíveis do Windows 10 e 11.",
            "Evita abrir o assistente integrado por engano e oculta seu ponto de entrada nas versões atendidas.",
            "O atalho Win + C e o botão antigos dependem do shell. Em 24H2 e 25H2 o aplicativo separado, a tecla Copilot, o Edge e o Microsoft 365 podem ignorar esta política legada.",
            Moderate, UserPolicy("WindowsCopilot", "TurnOffWindowsCopilot", 1));

        yield return Tweak("recall", area, "Impedir capturas do Recall",
            "Impede que a Busca Rápida (Recall) salve capturas periódicas da tela para pesquisar o que foi visto anteriormente.",
            "Impede a formação desse histórico visual local e o uso de disco correspondente em PCs compatíveis.",
            "Quando aplicada, a política exclui as capturas existentes. O Recall depende de um Copilot+ PC. A política requer Windows 11 24H2 com KB5055627 (26100.3915) ou posterior em edição compatível. Liberá-la mantém a exigência de consentimento do usuário.",
            Moderate, Policy("WindowsAI", "DisableAIDataAnalysis", 1));

        yield return Tweak("copilot-button", area, "Ocultar o botão legado do Copilot",
            "Define a preferência de visibilidade do botão integrado à barra de tarefas dos novos perfis. O painel e seu atalho de teclado têm um controle separado.",
            "Evita reservar espaço para um assistente pouco usado nas builds que ainda apresentam o botão integrado.",
            "Um aplicativo Copilot fixado no Windows 11 24H2 ou 25H2 não é esse botão. O shell novo pode ignorar ShowCopilotButton e a tecla física continua disponível.",
            Safe, ExplorerChoice("ShowCopilotButton", 0));

        yield return Tweak("settings-tips", area, "Ocultar sugestões nas Configurações",
            "Bloqueia o uso de conteúdo do Windows Spotlight no aplicativo Configurações para os usuários criados a partir do perfil padrão.",
            "Reduz cartões de descoberta de recursos e promoções que disputam espaço com as opções de administração.",
            "Pode ocultar orientações úteis sobre novidades. A disponibilidade da política depende da edição e ela não remove avisos de segurança ou de conta.",
            Safe, UserPolicy("CloudContent", "DisableWindowsSpotlightOnSettings", 1));

        yield return Tweak("start-sites", area, "Remover recomendações de sites no Iniciar",
            "Pede ao menu Iniciar do Windows 11 que não use o histórico de navegação para recomendar sites na área de itens sugeridos.",
            "Evita expor endereços visitados a quem olha a tela durante uma apresentação ou uma sessão compartilhada.",
            "Links sugeridos deixam de servir como atalho. A política requer uma versão do menu compatível e não apaga o histórico do navegador.",
            Safe, Policy("Explorer", "HideRecommendedPersonalizedSites", 1));

        yield return Tweak("web-search", area, "Restringir resultados do Bing na pesquisa do Iniciar",
            "Configura a política de pesquisa conectada para evitar consultas e resultados da web na pesquisa do Windows. A busca de arquivos locais continua usando o índice do dispositivo.",
            "Reduz o envio de termos ao serviço de busca e evita misturar páginas externas com nomes de programas e documentos.",
            "Respostas rápidas da internet podem desaparecer. Home e Pro podem ignorar a política. O navegador, a pesquisa em nuvem da organização e as versões recentes do shell têm controles próprios.",
            Moderate, Policy("Windows Search", "ConnectedSearchUseWeb", 0));

        yield return Tweak("wifi-sense", area, "Bloquear conexão automática do Wi-Fi Sense legado",
            "Desliga a preferência do Windows 10 para conexão a pontos de acesso abertos sugeridos pelo Wi-Fi Sense, quando a versão ainda oferece esse serviço.",
            "Permite ao usuário avaliar o nome e a origem da rede antes de ingressar em um ponto de acesso sugerido.",
            "Perde-se a conveniência da conexão sugerida. O serviço foi descontinuado. A chave pode não ter efeito em compilações novas e não modifica redes já salvas.",
            Safe, Machine(@"Microsoft\wcmsvc\wifinetworkmanager\config", "AutoConnectAllowedOEM", 0));

        yield return Tweak("typing", area, "Impedir aprendizagem de digitação e escrita à tinta",
            "Restringe a coleta implícita de texto digitado e de traços manuscritos usada para adaptar o dicionário e o reconhecimento à escrita do usuário.",
            "Diminui o reaproveitamento de nomes, termos profissionais e padrões de escrita na personalização do dispositivo.",
            "Sugestões do teclado de toque e a leitura da caligrafia podem perder precisão. Aplicativos com dicionários próprios não seguem necessariamente essas preferências.",
            Moderate, Machine(@"Policies\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1),
            Machine(@"Policies\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1));

        yield return Tweak("app-telemetry", area, "Desativar telemetria de impacto de aplicativos",
            "Desativa o mecanismo Application Impact Telemetry do subsistema de compatibilidade que registra como certos programas são usados no Windows.",
            "Limita a coleta de informações de utilização para avaliações de compatibilidade quando o mecanismo legado está presente.",
            "A equipe de suporte perde uma fonte de diagnóstico de incompatibilidades. Esta política não cobre eventos enviados diretamente pelos fornecedores nem desliga o assistente PcaSvc.",
            Moderate, Policy("AppCompat", "AITEnable", 0));

        yield return Tweak("error-reports", area, "Desativar relatórios de erros do Windows",
            "Instrui o Windows Error Reporting a interromper a geração e o envio de relatórios pelo mecanismo padrão quando aplicativos ou componentes falham.",
            "Reduz o risco de compartilhar trechos de memória e dados do ambiente durante o diagnóstico externo de falhas.",
            "A análise de travamentos e a busca de soluções ficam prejudicadas. Os eventos locais, despejos configurados separadamente e ferramentas de terceiros têm regras próprias.",
            Risk.Advanced, Policy("Windows Error Reporting", "Disabled", 1));

        yield return Tweak("edge-uninstall", area, "Solicitar a remoção gerenciada do Microsoft Edge",
            "Grava uma política do Edge Update 1.3.193.5 ou posterior. A próxima verificação automática pode desinstalar o canal estável mantendo dados do usuário. Exige domínio Active Directory e região do Espaço Econômico Europeu.",
            "Permite padronizar máquinas elegíveis com outro navegador. O instalador do Windows não precisa ser modificado para remover arquivos manualmente.",
            "Vale para Windows 10 22H2 e Windows 11 23H2 ou posterior nas edições aceitas. Fora dessas condições não há garantia de efeito. Aplicativos web, Widgets e modo IE podem parar. Preserve o WebView2, usado por outros programas. A política inversa não reinstala o Edge.",
            Risk.Advanced, Machine(@"Policies\Microsoft\EdgeUpdate", "Uninstall{56eb18f8-b008-4cbd-b6d2-8c97fe7e9062}", 1));

        yield return Tweak("onedrive-kfm", area, "Bloquear a transferência de pastas para o OneDrive",
            "A política de pastas conhecidas impede que novas configurações do cliente OneDrive transfiram a Área de Trabalho, Documentos e Imagens para a nuvem.",
            "Mantém essas pastas locais em novas contas e reduz solicitações de configurar o backup pelo OneDrive. Não move arquivos já sincronizados.",
            "O usuário perde a opção de proteger essas pastas pelo OneDrive. Providencie outro backup e verifique políticas de redirecionamento da organização.",
            Risk.Moderate, new Edit(Hive.Software, @"Policies\Microsoft\OneDrive", "KFMBlockOptIn", 1));

        yield return Tweak("onedrive", area, "Remover o instalador do OneDrive e bloquear a sincronização",
            "Remove as cópias do instalador nas pastas de sistema, esvazia o comando OneDriveSetup no perfil padrão e restringe a sincronização. Para incluir Microsoft.OneDriveSync e o bloqueio de pastas, use Remoção completa do OneDrive em Apps da ISO.",
            "Evita a instalação inicial pelos caminhos conhecidos e a sincronização automática de arquivos em novos perfis.",
            "A cópia de segurança de pastas e arquivos disponíveis só na nuvem pode ficar inacessível. Confirme cópias locais antes da migração. Atualizações ou outras ferramentas podem repor o instalador.",
            Risk.Advanced, User(CurrentVersion + "Run", "OneDriveSetup", ""), Policy("OneDrive", "DisableFileSyncNGSC", 1));
    }
}
