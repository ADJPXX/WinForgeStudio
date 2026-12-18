namespace WinForge.KnowledgeBase;

public static partial class Catalog
{
    private const string Modes = "Automático (2) solicita o início com o Windows. Manual (3) permite iniciar por solicitação ou gatilho. Desativado (4) impede o início e preserva os arquivos do serviço.";

    private static TweakDefinition Service(string name, string title, string description,
        string benefit, string risk, Risk level = Risk.Moderate)
    {
        var option = Tweak("service-" + name.ToLowerInvariant(), "Serviços do Windows", title,
            description + "\n\n" + Modes, benefit, risk, level,
            new Edit(Hive.System, @"CurrentControlSet\Services\" + name, "Start", 4));
        return option with { Service = name };
    }

    public static TweakDefinition SetServiceMode(TweakDefinition definition, int mode)
    {
        if (mode is not (2 or 3 or 4)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (definition.Service is null || definition.Edits is not [{ Hive: Hive.System, Name: "Start" }])
            throw new ArgumentException("O ajuste não representa um serviço do Windows.", nameof(definition));
        var edit = definition.Edits[0] with { Value = mode };
        return definition with { Edits = [edit], Help = definition.Help with { Technical = edit.Describe() } };
    }

    private static IEnumerable<TweakDefinition> Services()
    {
        yield return Service("DiagTrack", "Experiências conectadas e telemetria",
            "O DiagTrack coleta eventos de diagnóstico e de uso e os encaminha conforme as opções de privacidade do Windows. Esses dados permitem identificar falhas e incompatibilidades.",
            "Desativar interrompe a coleta gerenciada por esse serviço em máquinas com requisitos específicos de privacidade. Para ajustar o volume enviado, examine primeiro a política AllowTelemetry.",
            "Relatórios e análises de compatibilidade podem ficar incompletos. Relatórios de erros, aplicativos e outros componentes têm canais de diagnóstico independentes.",
            Risk.Advanced);

        yield return Service("Spooler", "Fila de impressão",
            "O Spooler recebe os documentos dos aplicativos, organiza a fila e os encaminha ao driver da impressora física ou virtual selecionada.",
            "Desativar evita processar novos trabalhos em terminais dedicados que dispensam impressão, inclusive a impressão em arquivo.",
            "A impressão em papel, o Microsoft Print to PDF e o gravador XPS dependem da fila. A função de imprimir em PDF pode falhar mesmo com o recurso opcional instalado.",
            Risk.Advanced);

        yield return Service("WSearch", "Indexação do Windows Search",
            "O Windows Search mantém um índice de nomes, propriedades e conteúdo dos arquivos em locais selecionados. O Explorador e aplicativos como o Outlook clássico consultam esse índice.",
            "Desativar a indexação evita as leituras de disco para construir e atualizar o índice. Se apenas uma pasta muda muito, experimente excluí-la do índice antes de alterar o serviço.",
            "A busca local pode ficar lenta ou incompleta. O Outlook clássico pode deixar de localizar mensagens e o menu Iniciar pode omitir arquivos nos resultados.",
            Risk.Advanced);

        yield return Service("SysMain", "Pré-carregamento de aplicativos pelo SysMain",
            "O SysMain, antes chamado Superfetch, observa padrões de uso e pode antecipar leituras na memória disponível. Em um HD mecânico, isso pode poupar deslocamentos da cabeça de leitura. Um SSD NVMe já atende leituras aleatórias com menor latência.",
            "Se o monitor de recursos atribuir leituras excessivas ao SysMain, desativá-lo em uma imagem de teste permite comparar a atividade de disco e o tempo de abertura dos mesmos programas.",
            "O início de aplicativos pode ficar mais lento, sobretudo em HDs. O Windows pode reaproveitar a memória de cache quando necessário. Desativar o serviço por usar um SSD não garante mais RAM disponível ou FPS.",
            Risk.Advanced);

        yield return Service("BITS", "Transferência inteligente em segundo plano",
            "O BITS organiza uma fila de downloads e envios, ajusta o uso da conexão à largura de banda disponível e pode retomar transferências após interrupções de rede ou reinicializações.",
            "O início manual permite atender aos pedidos de aplicativos que precisam retomar downloads, sem exigir que o serviço seja iniciado em toda inicialização.",
            "Desativar pode deixar transferências pendentes e interromper atualizações ou a distribuição de software por agentes de gestão que dependem do BITS. A Otimização de Entrega usa um serviço separado.",
            Risk.Advanced);

        yield return Service("DoSvc", "Otimização de Entrega de atualizações",
            "O DoSvc baixa conteúdo para o Windows Update e a Microsoft Store. Conforme a política da organização, pode combinar downloads HTTP com partes já disponíveis em outros computadores.",
            "Manter o serviço disponível permite aproveitar o cache e reduzir downloads repetidos. Se o objetivo for evitar a troca entre computadores, use a política DODownloadMode com valor 0 para conservar o download por HTTP.",
            "Desativar o DoSvc pode interromper downloads de aplicativos e atualizações. O próprio serviço pode parar quando está ocioso. O estado parado, por si só, não indica falha.",
            Risk.Advanced);

        yield return Service("Fax", "Envio e recebimento de fax",
            "O serviço Fax controla os trabalhos de envio e recebimento de documentos por fax usando dispositivos e recursos de fax configurados na estação.",
            "Manter o início manual permite usar um modem de fax ocasionalmente. Desativar impede que programas locais encaminhem documentos pela fila de fax desse serviço.",
            "O envio e o recebimento por esse serviço deixam de funcionar. O recurso Fax e Scanner do Windows pode estar ausente nas imagens 24H2 e 25H2. A digitalização por WIA depende do serviço stisvc.");

        yield return Service("RemoteRegistry", "Administração remota do Registro",
            "Permite que ferramentas autorizadas consultem e alterem chaves do Registro deste computador pela rede. O acesso continua sujeito às permissões da conta e das chaves.",
            "Quando a administração é exclusivamente local, manter o serviço desativado impede conexões pela interface de Registro Remoto. O Editor do Registro local continua disponível.",
            "Inventários, auditorias e ferramentas de suporte que consultam o Registro por essa interface podem perder dados. Confirme o método de gestão da organização antes de alterar o modo de início.",
            Risk.Advanced);

        yield return Service("TermService", "Serviços de Área de Trabalho Remota",
            "O TermService sustenta sessões interativas de Área de Trabalho Remota pelo protocolo RDP. Receber conexões exige uma edição compatível, configuração de acesso e permissões adequadas.",
            "O modo manual mantém a infraestrutura disponível para suporte remoto sob demanda. Para impedir conexões de entrada, prefira desativar a Área de Trabalho Remota nas configurações do Windows.",
            "Desativar o serviço pode impedir o acesso administrativo via RDP. Em um equipamento sem teclado ou tela, verifique antes uma forma alternativa de entrar. Iniciá-lo não habilita a hospedagem de sessões na edição Home.",
            Risk.Advanced);

        yield return Service("wisvc", "Programa Windows Insider",
            "O wisvc oferece a infraestrutura usada pelo Windows para configurar a participação no programa Insider e receber compilações de prévia pelo canal escolhido.",
            "Manter o início manual permite usar os canais de teste quando necessário. Em estações destinadas apenas a versões estáveis, desativar impede o uso da infraestrutura local do Insider.",
            "A inscrição e a gestão de versões de prévia podem falhar. Desativar o serviço não reverte uma compilação de teste já instalada nem substitui o procedimento de saída do programa.");

        yield return Service("MapsBroker", "Gerenciador de mapas baixados",
            "O MapsBroker atende a programas que consultam pacotes de mapas armazenados no computador, inclusive quando não há conexão com a internet.",
            "Em estações fixas sem uso de cartografia offline, desativar impede consultas por esse serviço. Para recuperar espaço, examine os pacotes de mapas já baixados separadamente.",
            "Rotas e mapas locais podem ficar indisponíveis nos aplicativos que dependem dessa interface. A presença do serviço varia com a edição e os componentes instalados.");

        yield return Service("WMPNetworkSvc", "Biblioteca de mídia na rede",
            "O compartilhamento do Windows Media Player disponibiliza a biblioteca local para dispositivos compatíveis na rede.",
            "Desativar evita compartilhar mídia a partir de uma estação que serve apenas para reprodução local.",
            "Reprodutores DLNA deixam de descobrir a biblioteca. Este serviço pode estar ausente se o player clássico não estiver instalado.");

        yield return Service("WbioSrvc", "Biometria do Windows",
            "O Windows Biometric Service controla a captura e a comparação de amostras biométricas de sensores compatíveis. O Windows Hello pode usá-lo para verificar o rosto ou a impressão digital.",
            "Desativar impede o uso dos leitores pela plataforma biométrica em estações compartilhadas que adotam outros meios de autenticação.",
            "O cadastramento e a entrada por reconhecimento facial ou impressão digital podem falhar mesmo com os drivers instalados. Teste a entrada por PIN ou outro método autorizado antes de desativar.",
            Risk.Advanced);

        yield return Service("bthserv", "Suporte a Bluetooth",
            "O bthserv permite descobrir dispositivos Bluetooth próximos, fazer o pareamento com o Windows e manter a associação com acessórios já conhecidos.",
            "Pode ficar sob demanda em uma máquina que só conecta periféricos sem fio ocasionalmente.",
            "Desativar pode impedir o uso de teclado, mouse, controle ou fone Bluetooth, inclusive na tela de entrada.",
            Risk.Advanced);

        yield return Service("lfsvc", "Serviço de geolocalização",
            "A plataforma de localização informa a posição estimada do computador e pode avisar aplicativos autorizados quando o usuário entra ou sai de uma região cadastrada.",
            "Restringir o serviço reduz consultas por essa interface em dispositivos de local fixo.",
            "Mapas, alertas por região e ajuste automático do fuso horário podem perder a posição. Sites ainda podem estimar a região pelo endereço IP.");

        yield return Service("SCardSvr", "Cartão inteligente",
            "Coordena a comunicação dos programas com leitores de cartões inteligentes usados para certificados e identificação.",
            "O início manual permite carregar o serviço quando um leitor for necessário em uma estação compatível.",
            "Desativar pode impedir assinaturas digitais, autenticação corporativa e acesso a recursos que exigem certificados em cartões.",
            Risk.Advanced);

        yield return Service("stisvc", "Aquisição de imagens do Windows",
            "O WIA fornece uma interface para obter imagens com scanners, câmeras e impressoras multifuncionais.",
            "Permite reservar a inicialização para quando um aplicativo ou dispositivo solicitar digitalização.",
            "O scanner da multifuncional pode deixar de responder mesmo se a impressão continuar funcionando.");

        yield return Service("TrkWks", "Rastreamento de links distribuídos",
            "Ajuda o Windows a reencontrar destinos de atalhos e vínculos de documentos movidos entre volumes NTFS compatíveis.",
            "Pode reduzir trabalho de rastreamento em terminais isolados com estrutura de arquivos estável.",
            "Mover um documento ou pasta pode deixar atalhos quebrados e vínculos em documentos precisarão de correção manual.");

        yield return Service("WpnService", "Notificações por push do Windows",
            "O WpnService mantém a conexão do dispositivo com o serviço de notificações por push da Microsoft. Aplicativos usam essa conexão para receber avisos mesmo quando estão em segundo plano.",
            "Manter o início automático permite que aplicativos recebam alertas assim que a conexão estiver disponível. Para silenciar um aplicativo específico, ajuste as permissões dele nas configurações de notificações.",
            "Desativar afeta todos os usuários. Chamadas, mensagens, eventos de agenda e avisos de aplicativos da Store podem chegar atrasados ou não aparecer.",
            Risk.Advanced);

        yield return Service("PcaSvc", "Assistente de compatibilidade de programas",
            "O PcaSvc observa falhas de instalação e execução de aplicativos de desktop e pode propor ajustes de compatibilidade ao detectar problemas conhecidos.",
            "Em terminais com programas já homologados, desativar pode evitar recomendações repetitivas após o encerramento de um instalador antigo.",
            "Aplicativos legados podem falhar sem oferecer nova execução com configurações compatíveis. Avalie principalmente instaladores antigos e ferramentas internas da empresa.");

        yield return Service("WerSvc", "Relatório de erros do Windows",
            "O WerSvc organiza relatórios de programas que travaram ou deixaram de responder. As políticas de diagnóstico determinam se o Windows pode enviar os relatórios para análise.",
            "O início manual permite chamar o serviço quando ocorre uma falha. Para limitar o envio de informações, examine também a política de Relatório de Erros do Windows.",
            "Desativar pode impedir a coleta de informações necessárias para reproduzir travamentos e localizar soluções. O Visualizador de Eventos pode continuar registrando erros por outros mecanismos.",
            Risk.Advanced);

        yield return Service("WlanSvc", "Configuração automática de Wi-Fi",
            "Localiza redes sem fio, aplica perfis de segurança e gerencia conexões com adaptadores Wi-Fi.",
            "A inicialização automática ajuda notebooks a se reconectarem antes que o usuário abra a sessão.",
            "Desativar pode deixar o dispositivo sem acesso à rede durante a configuração e o uso diário. Tenha Ethernet disponível.",
            Risk.Advanced);

        yield return Service("XblAuthManager", "Autenticação do Xbox Live",
            "Gerencia credenciais e identidade da conta Xbox para jogos e aplicativos compatíveis.",
            "O modo manual pode preservar a autenticação sob demanda em computadores de uso misto.",
            "Desativar pode impedir o login em jogos da Microsoft Store e no Game Pass, mesmo com o Xbox Identity Provider instalado.");

        yield return Service("XblGameSave", "Sincronização de jogos do Xbox Live",
            "O XblGameSave transfere partidas salvas entre o computador e a nuvem para jogos que usam o recurso de salvamento do Xbox Live.",
            "O início manual permite sincronizar o progresso quando um jogo solicitar. Desativar interrompe essas transferências em estações que dispensam o salvamento na nuvem.",
            "O progresso pode divergir entre computadores e consoles. Confirme se há uma cópia local atual antes de desativar e confira a versão da partida ao retomar a sincronização.",
            Risk.Advanced);

        yield return Service("XboxNetApiSvc", "Rede do Xbox Live",
            "Oferece suporte de rede a aplicativos que usam as APIs de jogos e comunicação do Xbox Live.",
            "Permite manter o suporte disponível apenas quando jogos compatíveis solicitarem a conexão.",
            "Desativar pode impedir partidas multijogador ou comunicação em grupo, mesmo que a navegação comum funcione.");

        yield return Service("XboxGipSvc", "Acessórios do Xbox",
            "Faz a mediação entre o Windows e acessórios compatíveis, incluindo controles Xbox e recursos de configuração.",
            "O modo manual permite iniciar a integração quando houver necessidade de usar um acessório.",
            "Desativar pode impedir configuração, detecção ou funcionamento de certos controles e periféricos em jogos.");
    }
}
