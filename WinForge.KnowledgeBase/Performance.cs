using static WinForge.KnowledgeBase.Risk;

namespace WinForge.KnowledgeBase;

public static partial class Catalog
{
    private const string Gaming = "Desempenho e jogos";

    private static TweakDefinition Power(string id, string title, string what, string why, string caveat, string command) =>
        new(id, new(title, Gaming, what, why, caveat, Risk.Advanced, "Após instalar o Windows\n" + command), [], Command: command);

    private static IEnumerable<TweakDefinition> Performance()
    {
        const string mmcss = @"Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
        const string mouse = @"Control Panel\Mouse";
        const string guard = @"DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";

        yield return Power("ultimate", "Ativar Desempenho Máximo",
            "Duplica o plano de energia Desempenho Máximo com um identificador fixo e seleciona a cópia no sistema instalado.",
            "Pode reduzir transições de economia de energia durante cargas contínuas em uma estação ligada à tomada.",
            "Aumenta calor e consumo, sem garantia de mais quadros por segundo. Computadores com Modern Standby ou restrições de fabricante podem rejeitar o plano.",
            PerformanceCommand);

        yield return Power("hibernate", "Desativar hibernação",
            "Pede ao Windows instalado para desligar a hibernação e remover o arquivo hiberfil.sys, usado para salvar o estado da máquina no disco.",
            "Recupera o espaço reservado para esse arquivo, que varia conforme a memória e a configuração.",
            "Também desliga a Inicialização Rápida e a suspensão híbrida. Em notebooks sem carga, o trabalho em memória poderá ser perdido.",
            HibernateCommand);

        yield return Tweak("mouse", Gaming, "Desativar a aceleração do mouse",
            "Desliga Aprimorar precisão do ponteiro e zera os limiares de aceleração do mouse para novos usuários.",
            "Torna os movimentos do ponteiro mais previsíveis para quem desenvolveu memória muscular com sensibilidade fixa.",
            "O ponteiro pode parecer lento em telas grandes. Jogos que leem o mouse diretamente por Raw Input podem ignorar a preferência.",
            Safe, User(mouse, "MouseSpeed", "0"), User(mouse, "MouseThreshold1", "0"), User(mouse, "MouseThreshold2", "0"));

        yield return Tweak("game-mode", Gaming, "Ativar o Modo de Jogo",
            "Configura a preferência inicial para que o Windows aplique o Modo de Jogo a programas reconhecidos como jogos.",
            "Pode ajudar a manter a regularidade dos quadros quando existem tarefas concorrentes.",
            "Não há garantia de menor latência. Programas de gravação e outras cargas simultâneas podem se comportar de modo diferente.",
            Safe, User(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1));

        yield return Tweak("game-dvr", Gaming, "Restringir captura e transmissão de jogos",
            "Desativa a política de gravação e transmissão de jogos do Windows e a preferência de captura pelo Game DVR.",
            "Evita o trabalho de captura nos dispositivos que não precisam salvar clipes da partida.",
            "Os atalhos de gravação da Xbox Game Bar podem parar de funcionar. Outros gravadores usam controles próprios.",
            Moderate, Policy("GameDVR", "AllowGameDVR", 0), User(CurrentVersion + "GameDVR", "AppCaptureEnabled", 0));

        yield return Tweak("mmcss-games", Gaming, "Ajustar prioridade multimídia de jogos",
            "Atribui categoria média e prioridade 6 às tarefas que aderem ao perfil Games do agendador multimídia MMCSS. Registra também a prioridade de GPU 8.",
            "Permite testar uma prioridade de CPU explícita para as tarefas participantes, sem alterar a prioridade de todos os processos.",
            "A documentação da Microsoft informa que o campo GPU Priority ainda não é usado. Outros fluxos de áudio e vídeo podem competir por CPU. Meça o efeito no seu jogo.",
            Risk.Advanced, Machine(mmcss + @"\Tasks\Games", "Scheduling Category", "Medium"),
            Machine(mmcss + @"\Tasks\Games", "Priority", 6), Machine(mmcss + @"\Tasks\Games", "GPU Priority", 8));

        yield return Tweak("mmcss-share", Gaming, "Reservar 10% para tarefas de baixa prioridade",
            "Ajusta a parcela de CPU que o agendador de classes multimídia deve garantir a tarefas de menor prioridade quando há concorrência.",
            "Se a reserva anterior era superior, fluxos multimídia registrados no MMCSS podem disputar uma parcela maior.",
            "Conversores, compiladores e tarefas em segundo plano podem progredir mais devagar. Teste áudio, vídeo e uso normal sob carga.",
            Risk.Advanced, Machine(mmcss, "SystemResponsiveness", 10));

        yield return Tweak("network-throttle", Gaming, "Testar a remoção do limite de rede multimídia",
            "Grava 0xFFFFFFFF no NetworkThrottlingIndex do perfil multimídia. É o valor histórico para suspender a limitação do processamento de pacotes durante reprodução de mídia.",
            "Permite comparar a vazão de transferências locais com áudio simultâneo em ambientes em que o mecanismo ainda limita a rede. Não reduz por si só a latência do provedor.",
            "Com tráfego intenso pode aumentar o uso de CPU e provocar cortes no áudio. O mecanismo é legado e não há garantia de ganho em Windows 10, 24H2 ou 25H2. Compare com a imagem original.",
            Risk.Advanced, Machine(mmcss, "NetworkThrottlingIndex", unchecked((int)0xffffffff)));

        yield return Tweak("background-recording", Gaming, "Desativar a gravação de jogos em segundo plano",
            "Desliga a preferência de captura histórica do Game DVR para novos perfis. Esse recurso mantém um trecho recente da partida para salvar os últimos segundos após um evento.",
            "Pode liberar tempo de codificação, memória e largura de banda do disco quando a captura retrospectiva estava ativa.",
            "A opção de salvar o que acabou de acontecer perde o histórico. A captura manual exige que o Game DVR esteja permitido. Gravadores do fabricante da GPU são independentes.",
            Moderate, User(CurrentVersion + "GameDVR", "HistoricalCaptureEnabled", 0));

        yield return Tweak("power-throttling", Gaming, "Desligar limitação de energia em segundo plano",
            "Desativa a política de economia que pode restringir o trabalho de processos em segundo plano em processadores compatíveis.",
            "Pode ajudar uma compilação ou codificação que precisa continuar depois de trocar de janela.",
            "Pode reduzir a autonomia e aumentar o ruído da ventoinha. O limite térmico do processador continua em vigor.",
            Risk.Advanced, Control(@"Power\PowerThrottling", "PowerThrottlingOff", 1));

        yield return Tweak("vbs", Gaming, "Ativar VBS e integridade da memória",
            "Usa a segurança baseada em virtualização e o isolamento de núcleo para verificar a integridade de código do kernel. Requer Inicialização Segura e deixa a configuração sem trava UEFI.",
            "Protege a verificação do código de drivers em uma região isolada pelo hipervisor, com possibilidade de reconfiguração pelo administrador.",
            "Drivers incompatíveis podem impedir o boot. Exige virtualização e Secure Boot. Em alguns jogos a integridade de memória pode reduzir FPS ou aumentar o tempo de quadro, sobretudo em CPUs antigas. Desligá-la retira uma defesa do kernel. Compare medições antes de decidir.",
            Risk.Advanced, Control("DeviceGuard", "EnableVirtualizationBasedSecurity", 1),
            Control("DeviceGuard", "RequirePlatformSecurityFeatures", 1), Control("DeviceGuard", "Locked", 0),
            Control(guard, "Enabled", 1), Control(guard, "Locked", 0));

        yield return Tweak("fast-startup", Gaming, "Usar desligamento completo",
            "Desmarca a Inicialização Rápida do Windows para descartar a sessão do kernel ao desligar normalmente, mesmo com hibernação disponível.",
            "Ajuda no diagnóstico de drivers que mantêm estado entre inicializações e em computadores com mais de um sistema.",
            "O próximo início pode demorar mais. Políticas que exigem Inicialização Rápida podem prevalecer sobre a preferência.",
            Moderate, Control(@"Session Manager\Power", "HiberbootEnabled", 0));

        yield return Tweak("window-animation", Gaming, "Reduzir animações de janelas",
            "Desliga a animação usada pelo Windows ao minimizar e restaurar janelas em interfaces compatíveis.",
            "Pode reduzir a sensação de espera ao alternar aplicativos em um ambiente remoto.",
            "A troca fica mais abrupta e pode dificultar perceber para onde uma janela foi enviada. Outros efeitos permanecem.",
            Safe, User(@"Control Panel\Desktop\WindowMetrics", "MinAnimate", "0"));

        yield return Tweak("taskbar-animation", Gaming, "Reduzir animações da barra de tarefas",
            "Desativa a preferência de efeitos de movimento da barra nos layouts que a respeitam.",
            "Diminui distrações visuais e mudanças de posição animadas ao abrir e fechar aplicativos.",
            "Alguns sinais visuais de mudança de estado podem ficar mais discretos. Versões recentes podem ignorar a preferência.",
            Safe, ExplorerChoice("TaskbarAnimations", 0));

        yield return Tweak("menu-delay", Gaming, "Reduzir a espera dos submenus para 150 ms",
            "Ajusta o tempo de permanência do ponteiro sobre um item antes que um submenu clássico seja aberto.",
            "Pode agilizar o uso de menus em cascata sem eliminar totalmente o intervalo de espera.",
            "Passar o ponteiro sobre uma opção por engano pode abrir outro submenu. Interfaces modernas costumam gerenciar o tempo separadamente.",
            Safe, User(@"Control Panel\Desktop", "MenuShowDelay", "150"));

        yield return Tweak("drag-outline", Gaming, "Mover janelas pelo contorno",
            "Desmarca a opção de mostrar todo o conteúdo da janela enquanto ela é arrastada nos ambientes que aceitam esse ajuste.",
            "Pode diminuir as atualizações de tela necessárias em uma conexão remota limitada.",
            "O conteúdo só reaparece no destino e posicionar janelas com precisão pode ser menos intuitivo. Algumas sessões remotas impõem preferências próprias.",
            Safe, User(@"Control Panel\Desktop", "DragFullWindows", "0"));
    }

    private static IEnumerable<TweakDefinition> Updates()
    {
        const string area = "Windows Update";
        const string wu = "WindowsUpdate";
        const string au = wu + @"\AU";

        yield return Tweak("wu-drivers", area, "Excluir drivers das atualizações de qualidade",
            "Orienta o Windows Update a omitir atualizações classificadas como drivers durante a atualização normal de qualidade.",
            "Ajuda a preservar versões homologadas para rede, vídeo e outros dispositivos de uma frota.",
            "A manutenção dos drivers fica a cargo do administrador. A instalação inicial, atualizações de versão e pacotes integrados ao sistema ainda podem trazer drivers.",
            Moderate, Policy(wu, "ExcludeWUDriversInQualityUpdate", 1));

        yield return Tweak("wu-defer", area, "Adiar atualizações de versão por 30 dias",
            "Adia a oferta de novas versões por 30 dias a partir do lançamento, nas edições que permitem adiamento pelo Windows Update.",
            "Dá tempo para testar aplicativos e drivers antes de adotar uma nova versão. A regra mantém o calendário de atualizações de qualidade.",
            "Não estende o suporte da versão em uso. Edições Home e dispositivos gerenciados por outras políticas podem ignorar o período.",
            Moderate, Policy(wu, "DeferFeatureUpdates", 1), Policy(wu, "DeferFeatureUpdatesPeriodInDays", 30));

        yield return Tweak("wu-restart", area, "Evitar reinício agendado com usuário conectado",
            "Configura o modo de instalação automática agendada, todos os dias às 03h, e pede que atualizações nesse modo aguardem o reinício manual se houver sessão ativa.",
            "Reduz o risco de interromper trabalho aberto nas versões que respeitam essa política legada.",
            "Sessões permanentes podem adiar correções importantes. Prazos obrigatórios, reinícios escolhidos pelo usuário e políticas modernas podem prevalecer.",
            Risk.Advanced, Policy(au, "NoAutoUpdate", 0), Policy(au, "AUOptions", 4),
            Policy(au, "ScheduledInstallDay", 0), Policy(au, "ScheduledInstallTime", 3), Policy(au, "NoAutoRebootWithLoggedOnUsers", 1));

        yield return Tweak("wu-active", area, "Proteger o horário ativo das 8h às 20h",
            "Define uma faixa fixa no horário local para o Windows evitar reinicializações automáticas de atualização.",
            "Acomoda uma jornada longa com menos interrupções e deixa a madrugada disponível para manutenção.",
            "Substitui o cálculo automático de horas ativas. Prazos de conformidade podem gerar reinício fora da regra. Revise outras políticas de reinicialização.",
            Moderate, Policy(wu, "SetActiveHours", 1), Policy(wu, "ActiveHoursStart", 8), Policy(wu, "ActiveHoursEnd", 20));

        yield return Tweak("wu-peers", area, "Baixar sem compartilhar com outros computadores",
            "Coloca a Otimização de Entrega no modo HTTP sem pares. Downloads compatíveis usam as fontes de conteúdo configuradas.",
            "Evita que o computador envie partes das atualizações a outros PCs e reduz tráfego de saída.",
            "Uma rede com muitos computadores poderá baixar os mesmos dados várias vezes da internet e gastar mais banda externa.",
            Moderate, Policy("DeliveryOptimization", "DODownloadMode", 0));

        yield return Tweak("wu-signin", area, "Exigir entrada manual após reinicialização",
            "Bloqueia o uso de dados de entrada pelo Windows para concluir automaticamente a configuração da última sessão após um reinício compatível.",
            "Dá ao usuário controle sobre quando a sessão será reaberta depois da manutenção.",
            "A próxima entrada pode demorar mais porque algumas tarefas serão concluídas nesse momento. O logon automático do arquivo de respostas tem configuração própria.",
            Moderate, Machine(@"Microsoft\Windows\CurrentVersion\Policies\System", "DisableAutomaticRestartSignOn", 1));
    }
}
