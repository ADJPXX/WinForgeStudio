namespace WinForge.KnowledgeBase;

public static partial class Catalog
{
    private static IEnumerable<PackageDefinition> Features()
    {
        static PackageDefinition F(string id, string title, string what, string why, string risk, Risk level = Risk.Moderate)
            => new("Feature", id, title, what, why, risk, level);

        yield return F("Printing-PrintToPDFServices-Features", "Impressora Microsoft Print to PDF",
            "Registra uma impressora virtual que converte as páginas de um trabalho de impressão em um arquivo PDF local.",
            "Ativar permite arquivar recibos e formulários em PDF mesmo quando o programa oferece somente a opção Imprimir.",
            "Desativar quebra rotinas que selecionam essa impressora pelo nome. Ela também depende do serviço de fila de impressão, o Spooler.");
        yield return F("Printing-XPSServices-Features", "Impressora Microsoft XPS Document Writer",
            "Fornece a impressora virtual Microsoft XPS Document Writer para gerar arquivos de layout fixo.",
            "É possível dispensá-la quando o arquivo e o compartilhamento de documentos usam exclusivamente PDF.",
            "Aplicativos que imprimem diretamente em XPS ou OXPS podem falhar. O visualizador XPS é outro componente.", Risk.Safe);
        yield return F("Printing-Foundation-Features", "Base dos serviços de impressão",
            "Agrupa funções do Windows usadas por componentes de impressão e comunicação com servidores de impressão.",
            "Permite preparar uma estação para impressoras que exigem recursos adicionais do sistema.",
            "Desativar o grupo pode afetar vários recursos filhos e a conexão com impressoras da rede.", Risk.Advanced);
        yield return F("Printing-Foundation-InternetPrinting-Client", "Cliente de impressão pela internet",
            "Inclui suporte do Windows à conexão com serviços de impressão publicados por HTTP.",
            "Conserva a compatibilidade com filas corporativas que usam esse mecanismo de conexão.",
            "Remover pode impedir a instalação e o uso de impressoras publicadas por servidores web.");
        yield return F("FaxServicesClientPackage", "Cliente de fax e digitalização integrado",
            "Ativa a interface clássica de envio de fax e aquisição de imagens em versões do Windows 10 que ainda a listam como recurso opcional.",
            "Desativar retira esse cliente em estações que já utilizam os aplicativos do fabricante do scanner.",
            "O envio pelo cliente integrado e os atalhos de digitalização podem parar. Se a edição oferecer Print.Fax.Scan, verifique qual mecanismo ela usa.");
        yield return F("Recall", "Windows Recall • Pesquisa em instantâneos",
            "Disponibiliza a pesquisa por IA em capturas locais de atividades anteriores nos PCs Copilot+ compatíveis. A presença do componente no Windows 11 24H2 ou 25H2, por si só, não ativa a gravação.",
            "Desativar deixa a pesquisa visual indisponível na instalação. A política de instantâneos permite controlar a coleta separadamente.",
            "A reativação depende da compilação, do hardware, das políticas e de arquivos compatíveis. A remoção pode apagar o histórico de capturas. Teste antes de distribuir.", Risk.Advanced);
        yield return F("MediaPlayback", "Recursos de mídia",
            "Grupo de componentes usados para reprodução de conteúdo multimídia em aplicativos do Windows.",
            "Manter ajuda a preservar a compatibilidade com programas que usam as bibliotecas de mídia do sistema.",
            "Desligar o grupo pode afetar reprodução, câmeras, vídeos de jogos e chamadas, mesmo quando outro player está instalado.", Risk.Advanced);
        yield return F("WindowsMediaPlayer", "Windows Media Player clássico",
            "Ativa o controle de reprodução clássico dentro do grupo Recursos de mídia. Alguns programas antigos usam esse controle para abrir áudio e vídeo na própria janela.",
            "Desativar oculta a experiência clássica em estações que já utilizam outro reprodutor. A imagem pode manter os arquivos disponíveis para reativação.",
            "O compartilhamento de bibliotecas e os controles incorporados do WMP podem parar. Evite combinar esta alteração com a remoção de Media.WindowsMediaPlayer.");
        yield return F("Internet-Explorer-Optional-amd64", "Internet Explorer de 64 bits",
            "Recurso de integração do Internet Explorer em mídias x64 do Windows 10. O aplicativo de área de trabalho já foi aposentado em muitas edições.",
            "A remoção da função opcional ajuda a aposentar fluxos antigos depois que a migração de sites for verificada.",
            "Portais internos e aplicações com dependências antigas precisam de testes. Confirme também o funcionamento do modo IE do Edge.", Risk.Advanced);
        yield return F("Internet-Explorer-Optional-x86", "Internet Explorer de 32 bits",
            "Controla a integração do navegador legado em edições x86 do Windows 10. Instalar o recurso não reverte a aposentadoria do aplicativo.",
            "Permite reduzir componentes de navegação legados depois de migrar aplicações internas.",
            "Portais antigos, controles de documentos e integrações de aplicações podem depender dos componentes do navegador.", Risk.Advanced);
        yield return F("NetFx3", ".NET Framework 3.5",
            "Instala os componentes do .NET Framework 3.5, incluindo suporte a aplicações antigas das gerações 2.0 e 3.0.",
            "Habilitar evita pedidos de instalação no primeiro uso de aplicativos de gestão antigos.",
            "Use sources\\sxs da mesma versão. Desativar o recurso pode impedir o uso de programas que exigem o CLR 2.0. A partir da build 28000, use o instalador separado após instalar o Windows.");
        yield return F("NetFx4-AdvSrvs", "Serviços avançados do .NET Framework 4",
            "Reúne componentes opcionais como serviços web e recursos de comunicação do .NET Framework 4.",
            "Ajuda a preparar o sistema para aplicações empresariais e sites que dependem desses serviços.",
            "Desativar o grupo afeta componentes filhos de ASP.NET e WCF. É independente dos runtimes .NET modernos.", Risk.Advanced);
        yield return F("Microsoft-Hyper-V-All", "Hyper-V",
            "Agrupa hipervisor, serviços e ferramentas para executar e administrar máquinas virtuais.",
            "Habilitar permite criar ambientes isolados de desenvolvimento e testes nas edições compatíveis.",
            "Exige edição compatível, como Pro ou Enterprise, e virtualização habilitada no firmware. A edição Home não oferece o conjunto completo. Emuladores de terceiros podem mudar de comportamento.", Risk.Advanced);
        yield return F("Microsoft-Windows-Subsystem-Linux", "Subsistema do Windows para Linux",
            "Ativa o componente opcional do Subsistema do Windows para Linux (WSL), necessário ao WSL 1 e a instalações que usam o subsistema integrado ao Windows.",
            "Ajuda a usar ferramentas de desenvolvimento de Linux sem trocar de sistema operacional.",
            "Instale as distribuições separadamente. O WSL 2 precisa da Plataforma de Máquina Virtual, e o pacote WSL distribuído pela Store tem atualização própria.");
        yield return F("VirtualMachinePlatform", "Plataforma de Máquina Virtual",
            "Ativa componentes de virtualização usados pelo WSL 2 e por ambientes leves de execução isolada.",
            "Permite preparar a estação para distribuições Linux e ferramentas de contêineres.",
            "Remover pode interromper o WSL 2 e o Docker Desktop. Habilitar exige suporte de virtualização no computador.", Risk.Advanced);
        yield return F("HypervisorPlatform", "Plataforma do Hipervisor do Windows",
            "Fornece APIs para que emuladores e virtualizadores usem o hipervisor do Windows.",
            "Ajuda a executar ferramentas de terceiros que suportam essa interface.",
            "O comportamento e a aceleração de emuladores dependem do processador, do firmware e do programa usado.", Risk.Advanced);
        yield return F("Containers-DisposableClientVM", "Área Restrita do Windows (Windows Sandbox)",
            "Disponibiliza um ambiente virtual temporário cujo estado é descartado quando a janela é fechada.",
            "Facilita testar instaladores e configurações sem criar manualmente uma máquina virtual completa.",
            "Exige virtualização e edição compatível, como Pro, Enterprise ou Education. Arquivos que ficarem apenas no ambiente temporário serão perdidos ao fechá-lo.");
        yield return F("IIS-WebServerRole", "Servidor web IIS",
            "Grupo de componentes que hospeda sites e aplicativos web diretamente no Windows.",
            "Permite montar ambientes locais de desenvolvimento compatíveis com aplicações hospedadas no IIS.",
            "Pode iniciar serviços de rede e ocupar portas usadas por outros programas. Verifique as ligações, permissões e componentes filhos.", Risk.Advanced);
        yield return F("SMB1Protocol", "Compartilhamento antigo SMB 1.0",
            "Suporte à primeira geração do protocolo de compartilhamento de arquivos e impressoras em rede.",
            "Manter desativado é a escolha indicada em redes com dispositivos capazes de usar gerações modernas do protocolo.",
            "Habilitar reintroduz riscos de segurança de um protocolo obsoleto. Servidores e equipamentos de rede antigos podem exigir atualização para funcionar sem ele.", Risk.Advanced);
        yield return F("LegacyComponents", "Componentes herdados",
            "Grupo de funcionalidades de compatibilidade com programas antigos, incluindo o DirectPlay.",
            "Pode ser necessário para executar jogos de gerações anteriores em máquinas de preservação.",
            "Desativar o grupo pode desligar recursos filhos exigidos por outros aplicativos já disponíveis.");
        yield return F("DirectPlay", "DirectPlay",
            "Biblioteca de rede do DirectX usada por jogos antigos para localizar e coordenar partidas.",
            "Habilitar pode resolver o erro de componente ausente ao iniciar um título antigo.",
            "Os recursos dependem de componentes legados e não melhoram o desempenho de jogos atuais.");
        yield return F("WorkFolders-Client", "Cliente de Pastas de Trabalho",
            "Sincroniza documentos com servidores corporativos que oferecem Pastas de Trabalho.",
            "Pode ser dispensado em uma organização que já migrou seus arquivos para outro serviço.",
            "A sincronização de documentos corporativos poderá falhar fora da rede da empresa. Verifique a política de acesso remoto.");
    }

    private static IEnumerable<PackageDefinition> Capabilities()
    {
        static PackageDefinition C(string id, string title, string what, string why, string risk, Risk level = Risk.Moderate)
            => new("Capability", id, title, what, why, risk, level);

        yield return C("Edge.Webview2.Platform", "Microsoft Edge WebView2 • Plataforma do Windows",
            "Fornece a plataforma integrada ao Windows para exibir conteúdo web em superfícies do sistema. O navegador Microsoft Edge e o runtime Evergreen usado por aplicativos têm manutenção própria.",
            "Preservar este componente evita perder telas incorporadas ao Windows quando o navegador padrão é alterado. Sua presença não obriga o uso do Edge para navegar.",
            "Crítico. A remoção do WebView2 do sistema pode deixar em branco o painel de resultados da Pesquisa e prejudicar a interface. Para tratar o navegador, confira as políticas do Edge Update.", Risk.Advanced);
        yield return C("App.StepsRecorder", "Gravador de Passos (Steps Recorder)",
            "O psr.exe registra ações com capturas de tela e descrições das etapas para documentar uma falha. A Microsoft descontinuou o desenvolvimento deste utilitário.",
            "Retirar o gravador em ambientes que adotaram outra ferramenta de suporte evita o uso acidental de um relatório que contém imagens da tela.",
            "Guias de suporte que dependem do relatório do PSR deixam de funcionar. Os relatórios já gerados continuam no disco e podem expor dados pessoais.");
        yield return C("MathRecognizer", "Reconhecedor de expressões matemáticas",
            "Converte fórmulas escritas à mão em expressões estruturadas que aplicativos compatíveis podem inserir em um documento. O antigo Painel de Entrada de Matemática só acompanha certas versões.",
            "Em computadores sem entrada de equações à mão, remover os modelos dispensa arquivos de reconhecimento pouco utilizados.",
            "Aplicativos educacionais e editores que usam a API de escrita matemática podem perder a conversão de fórmulas. A digitação de números pelo teclado continua disponível.");
        yield return C("Hello.Face.20134", "Reconhecimento facial do Windows Hello",
            "Adiciona os componentes que reconhecem o rosto para entrar no Windows Hello. A câmera precisa oferecer suporte ao Windows Hello, normalmente com sensor infravermelho.",
            "Manter o recurso permite entrar sem digitar o PIN a cada desbloqueio. Em dispositivos sem sensor, retirar o componente dispensa os arquivos de reconhecimento facial.",
            "A entrada facial depende do serviço WbioSrvc, de drivers e da política biométrica. Confirme o PIN ou outra forma de entrada antes de remover. A identidade da capacidade varia por compilação.", Risk.Advanced);
        yield return C("XPS.Viewer", "Visualizador XPS",
            "Abre arquivos XPS e OXPS preservando o layout de página definido pelo autor.",
            "Só é necessário se houver documentos publicados ou arquivados nesses formatos.",
            "Sem outro leitor compatível, o usuário perde a abertura desses arquivos. A impressora XPS é independente.", Risk.Safe);
        yield return C("Media.WindowsMediaPlayer", "Windows Media Player legado sob demanda",
            "Instala ou remove o pacote do reprodutor clássico de músicas e vídeos. O aplicativo Reprodutor Multimídia distribuído pela Store tem um pacote próprio.",
            "Adicionar o pacote restaura funções usadas por programas que incorporam o reprodutor antigo. Removê-lo pode liberar espaço quando esse suporte é dispensável.",
            "A reprodução em programas legados pode falhar mesmo com o reprodutor moderno instalado. Em edições N, confirme também o Media Feature Pack.");
        yield return C("Media.MediaFeaturePack", "Pacote de recursos de mídia",
            "Restaura tecnologias multimídia ausentes por padrão nas edições N do Windows.",
            "Pode recuperar a compatibilidade de chamadas, codecs e aplicações que usam o Media Foundation.",
            "A edição deve ser compatível. Remover pode afetar câmera, reprodução de vídeos, áudio e jogos.", Risk.Advanced);
        yield return C("Browser.InternetExplorer", "Modo Internet Explorer no Microsoft Edge",
            "Fornece componentes do Internet Explorer usados para renderizar páginas legadas pelo mecanismo MSHTML no Edge. No Windows 11, a capacidade dá suporte ao modo IE, sem restaurar o navegador autônomo.",
            "Manter o componente preserva o acesso a portais antigos que a empresa encaminha ao modo IE por meio de uma lista de sites.",
            "Remover pode impedir acesso a controles ActiveX e páginas corporativas. O modo IE depende do navegador Edge e de configuração própria. O WebView2 não substitui o mecanismo MSHTML.", Risk.Advanced);
        yield return C("Print.Fax.Scan", "Fax e Scanner do Windows",
            "Instala a interface clássica de fax e digitalização como conteúdo sob demanda. No Windows 11 posterior à versão 22H2, o cliente pode vir ausente.",
            "Dispensa instalar outro cliente quando a empresa depende dessa interface para captura.",
            "Remover a interface pode interromper o fluxo com scanners antigos e filas de fax.");
        yield return C("Print.Management.Console", "Console de gerenciamento de impressão",
            "Adiciona o console administrativo de servidores, impressoras, drivers e filas.",
            "Ajuda a equipe de suporte a administrar vários dispositivos de impressão em um único local.",
            "Sem o console, procedimentos que usam printmanagement.msc precisam de outra ferramenta. O serviço Spooler é separado.");
        yield return C("Microsoft.Windows.Notepad.System", "Bloco de Notas do sistema",
            "Fornece o editor clássico de texto como recurso do sistema em versões com separação entre editor e aplicativo moderno.",
            "Mantém um editor disponível para suporte e edição de arquivos simples.",
            "Remover pode deixar scripts e arquivos de texto sem o editor esperado se a versão da Store estiver ausente.");
        yield return C("Microsoft.Windows.Notepad", "Bloco de Notas clássico",
            "Fornece o editor de texto simples usado por atalhos e scripts no Windows 10.",
            "Permite editar arquivos locais mesmo em uma instalação sem acesso à Microsoft Store.",
            "Aplicações que chamam notepad.exe poderão falhar e arquivos de texto podem ficar sem associação.");
        yield return C("Microsoft.Windows.WordPad", "WordPad legado",
            "Editor básico de documentos com formatação, disponível como recurso opcional em versões do Windows 10 e Windows 11 até a 23H2.",
            "Ajuda a ler documentos RTF em máquinas sem suíte de escritório.",
            "A remoção pode deixar arquivos RTF sem editor. A Microsoft retirou o WordPad a partir do Windows 11 24H2, inclusive no 25H2. Use outro editor nessas imagens.", Risk.Safe);
        yield return C("Microsoft.Windows.MSPaint", "Paint clássico",
            "Editor de imagens distribuído como componente opcional nas versões que antecedem o aplicativo moderno.",
            "Oferece edição simples de capturas em imagens sem Store.",
            "Atalhos e scripts que chamam o editor clássico podem ficar sem destino.", Risk.Safe);
        yield return C("Microsoft.Windows.PowerShell.ISE", "Editor PowerShell ISE",
            "Ambiente clássico de edição e depuração de scripts do Windows PowerShell.",
            "Mantém um editor conhecido por administradores que trabalham com scripts do Windows PowerShell 5.1.",
            "Atalhos e extensões do ISE podem parar de funcionar. O interpretador PowerShell é distribuído separadamente.");
        yield return C("OpenSSH.Client", "Cliente OpenSSH",
            "Inclui o cliente SSH e ferramentas associadas para sessões remotas e transferência de arquivos.",
            "Permite usar repositórios Git e servidores remotos por SSH com o cliente do sistema.",
            "Remover pode quebrar cópias e rotinas de administração que chamam ssh.exe, scp.exe ou sftp.exe.");
        yield return C("OpenSSH.Server", "Servidor OpenSSH",
            "Adiciona o serviço que pode receber conexões SSH para administração remota da estação.",
            "Útil somente em máquinas que serão administradas por esse protocolo.",
            "Exige avaliação de autenticação e acesso de rede. A remoção interrompe um canal de administração que pode ser indispensável.", Risk.Advanced);
        yield return C("NetFX3", ".NET Framework 3.5 sob demanda",
            "Disponibiliza bibliotecas usadas por aplicações das versões 2.0 a 3.5 do .NET Framework.",
            "Evita solicitar a instalação durante a primeira execução de programas antigos.",
            "Exige uma origem compatível. Se a imagem também exibir o recurso NetFx3, escolha uma única forma de manutenção. A partir da build 28000, o Windows deixou de oferecer esse recurso sob demanda.");
        yield return C("App.WirelessDisplay.Connect", "Vídeo sem fio",
            "Permite usar o computador como receptor de projeção sem fio em equipamentos compatíveis.",
            "Ajuda em salas de reunião que recebem a tela de outro dispositivo por Miracast.",
            "O recebimento de projeções pode ficar indisponível. O funcionamento depende também dos drivers de vídeo e Wi-Fi.");
        yield return C("App.Support.QuickAssist", "Assistência Rápida legada sob demanda",
            "Versão integrada do cliente de suporte remoto distribuída no Windows 10 e nas primeiras versões do Windows 11, antes da migração para a Store.",
            "Disponibiliza atendimento assistido em ambientes que usam a ferramenta integrada.",
            "A edição sob demanda saiu de distribuição a partir da compilação 22572. No Windows 11 24H2 e 25H2, confira o aplicativo correspondente da Microsoft Store.");
        yield return C("Tools.Graphics.DirectX", "Ferramentas gráficas do DirectX",
            "Inclui componentes de diagnóstico e depuração usados no desenvolvimento e análise de aplicativos gráficos.",
            "Útil ao investigar problemas de renderização e validar código gráfico.",
            "Sem o recurso, ferramentas de desenvolvimento podem perder diagnósticos. Bibliotecas de jogos antigos têm distribuição distinta.");
        yield return C("Tools.DeveloperMode.Core", "Ferramentas do Modo de Desenvolvedor",
            "Fornece componentes de apoio ao desenvolvimento e testes locais de aplicativos Windows.",
            "Pode atender a requisitos de ferramentas de implantação e desenvolvimento.",
            "Retirar pode impedir fluxos de teste. A instalação do componente por si só não define todas as permissões do Modo de Desenvolvedor.");
        yield return C("Language.Basic", "Componentes básicos de idioma",
            "Fornece recursos linguísticos como digitação, correção e sugestões para o idioma indicado na identidade.",
            "Preserva a experiência local de entrada de texto e dá suporte a outros recursos linguísticos.",
            "Reconhecimento de fala, escrita manual e outros recursos podem depender da base do idioma. Mantenha os idiomas de uso e instalação.", Risk.Advanced);
        yield return C("Language.OCR", "Reconhecimento de texto em imagens",
            "Inclui modelos de reconhecimento óptico de caracteres para o idioma indicado no nome técnico.",
            "Facilita extrair texto de documentos digitalizados sem enviar a imagem a outro serviço.",
            "A extração local de texto pode perder precisão ou falhar nesse idioma se o componente for removido.");
        yield return C("Language.Handwriting", "Reconhecimento de escrita manual",
            "Converte traços de uma caneta ou de uma tela sensível ao toque em texto no idioma selecionado.",
            "É útil em tablets, formulários e aplicações de anotações que aceitam escrita à mão.",
            "Remover pode afetar usuários de caneta digital e recursos de acessibilidade específicos do idioma.");
        yield return C("Language.Speech", "Reconhecimento de fala",
            "Fornece modelos linguísticos usados por recursos de entrada de voz no idioma da identidade.",
            "Mantém suporte local a programas de reconhecimento e comandos falados compatíveis.",
            "A entrada de voz nesse idioma pode ficar indisponível. Confirme dependências de acessibilidade antes de excluir.");
        yield return C("Language.TextToSpeech", "Voz para leitura de texto",
            "Adiciona recursos de síntese de fala para ler textos em voz alta no idioma informado.",
            "Preserva a leitura com pronúncia adequada e a compatibilidade de ferramentas de acessibilidade.",
            "O Narrador e leitores de tela podem perder a voz necessária para o usuário. Valide uma alternativa antes de remover.", Risk.Advanced);
        yield return C("Windows.Client.ShellComponents", "Componentes do shell do Windows",
            "Identifica o Windows Feature Experience Pack, que contém elementos essenciais da interface do Windows 10. A partir do Windows 11 essa modalidade de distribuição deixou de existir.",
            "Manter o componente preserva funções básicas da interface e compatibilidade entre telas do sistema.",
            "Crítico. A remoção pode comprometer a área de trabalho e fluxos de configuração. A Microsoft recomenda preservar este componente.", Risk.Advanced);
    }

    private static IEnumerable<PackageDefinition> SystemPackages()
    {
        static PackageDefinition P(string id, string title, string what, string why, string risk)
            => new("Package", id, title, what, why, risk, Risk.Advanced);

        yield return P("Package_for_RollupFix", "Atualização cumulativa do Windows",
            "Agrupa correções de qualidade e segurança para a compilação identificada no pacote.",
            "Manter conserva o nível de correções da mídia e a base esperada por outras atualizações.",
            "A remoção pode reintroduzir falhas corrigidas ou invalidar a sequência de manutenção. Alguns pacotes são permanentes.");
        yield return P("Package_for_ServicingStack", "Pilha de manutenção",
            "Atualiza os componentes que instalam, verificam e mantêm atualizações e recursos do próprio Windows.",
            "Conservar a pilha garante a disponibilidade dos pré-requisitos de manutenção da imagem.",
            "Excluir pode impedir futuras correções e a manutenção com o DISM. O Windows pode bloquear a remoção.");
        yield return P("Microsoft-Windows-Client-LanguagePack-Package", "Pacote de idioma da interface",
            "Contém recursos traduzidos dos elementos do sistema no idioma indicado pela identidade do pacote.",
            "Manter preserva a apresentação de menus e mensagens no idioma de destino.",
            "Retirar o idioma base ou uma dependência pode deixar telas incompletas ou impedir a configuração inicial.");
        yield return P("Microsoft-Windows-Foundation-Package", "Base do Windows",
            "Pacote fundamental que registra recursos e componentes do sistema operacional para manutenção.",
            "Preservá-lo mantém o catálogo e a infraestrutura de componentes usados por outras funcionalidades.",
            "A remoção pode inutilizar a imagem. Altere recursos individuais por meio do inventário de recursos opcionais.");
        yield return P("Microsoft-Windows-InternetExplorer-Optional-Package", "Pacote do Internet Explorer",
            "Contêiner de manutenção do componente legado de compatibilidade do Internet Explorer.",
            "Permite reconhecer a origem do recurso sob demanda ao planejar uma migração.",
            "Remover o pacote diretamente pode quebrar dependências. Verifique o recurso opcional e os portais que exigem modo IE.");
        yield return P("Microsoft-Windows-NetFx3-OnDemand-Package", "Pacote de manutenção do .NET Framework 3.5",
            "Contém arquivos usados para instalar e manter o .NET Framework 3.5 nessa versão do Windows.",
            "Permite reconhecer a dependência de aplicações mais antigas e manter sua fonte compatível.",
            "Remover diretamente o pacote pode afetar instalações e reparos. Prefira alterar o recurso NetFx3. A partir da build 28000, o .NET 3.5 não aceita manutenção offline.");
    }
}
