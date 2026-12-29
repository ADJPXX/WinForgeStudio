using WinForge.KnowledgeBase;

namespace WinForge.UI;

internal static class Guide
{
    // Comando fixo de leitura. Nunca interpole nomes de pastas ou texto vindo do inventário.
    internal const string ResidueDiagnostic = "& \"$env:SystemRoot\\System32\\dism.exe\" /English /Get-MountedImageInfo";

    public static readonly Help Diagnostic = new("Exportar diagnóstico", "Suporte",
        "Cria um ZIP local com registros da sessão, erros recentes, o trecho final do log do DISM e resumos das montagens, dos resíduos e do perfil atual.",
        "Ajuda a identificar a etapa de uma falha pelos horários, indicadores e códigos disponíveis. A coleta não executa o DISM nem limpa montagens.",
        "O ZIP omite mensagens livres, caminhos, senhas e argumentos, mas pode revelar opções selecionadas. Fontes inacessíveis podem ficar de fora. Confira o conteúdo antes de compartilhar. O JSON de diagnóstico não serve para restaurar o perfil.",
        Risk.Moderate, "Leitura de %LOCALAPPDATA%\\WinForge\\Logs, %SystemRoot%\\Logs\\DISM\\dism.log e active_mounts.json quando acessíveis.\nGrava um ZIP novo no local escolhido. Nenhum envio automático.");

    public static readonly Help Residues = new("Resíduos isolados", "Recuperação",
        "Mede as pastas isoladas após liberar as montagens. Cada volume mostra a soma dos tamanhos lógicos verificados. Compressão e arquivos sem medição podem alterar o espaço efetivamente recuperado.",
        "Atualizar repete a leitura sem excluir nada. Copiar comando permite consultar as montagens no PowerShell como administrador. A recuperação automática preserva as pastas isoladas.",
        "A exclusão é permanente. Uma pasta antiga sem comprovante, com links, em uso ou com identidade diferente fica protegida.",
        Risk.Advanced, "Jobs\\residuos-<GUID> • comprovante de origem e identidade de 128 bits em NTFS ou ReFS\nDiários e hives → duas consultas DISM → exclusão confirmada\n\nPowerShell • consulta de montagens\n" + ResidueDiagnostic);

    public static readonly Help AutoRecovery = new("Recuperação automática", "Preferências do WinForge",
        "Ao ativar, repete uma verificação que tenha ficado pendente. Também procura montagens órfãs e hives pendentes antes da edição e após falhas. O texto abaixo do controle indica o resultado da última verificação.",
        "Permite retomar uma inspeção após bloqueio temporário sem perder o plano. A preferência fica neste computador, separada da ISO e do perfil JSON.",
        "A limpeza descarta alterações da cópia temporária interrompida. A geração e o commit nunca são repetidos automaticamente. O botão Limpar agora funciona mesmo com a preferência desativada.",
        Risk.Moderate, "Uma passagem adicional de recuperação por falha • somente áreas verificadas\nreg unload → inventário DISM → remontagem e descarte direcionado quando necessário\nInspeção transitória • uma repetição\nPerfis e exportação de log • até duas repetições por bloqueio, após 250 e 500 ms\n%LOCALAPPDATA%\\WinForge\\preferences.json");

    public static readonly Help Workspace = new("Pasta de trabalho", "Preferências do WinForge",
        "Escolha uma pasta local NTFS para as cópias da ISO, montagens e arquivos temporários. O WinForge prepara uma subpasta protegida e passa a usá-la quando você reabrir o aplicativo.",
        "Permite usar outro SSD. O espaço livre é medido ao abrir o programa ou salvar a preferência e conferido de novo nas operações de mídia.",
        "Evite pastas sincronizadas, a Área de Trabalho e as pastas da origem e da saída. A troca não move arquivos. Use Limpar agora para recuperar sessões nas pastas anteriores e Resíduos para revisar cópias isoladas.",
        Risk.Moderate, "%LOCALAPPDATA%\\WinForge\\preferences.json • Workspace.Selected e Workspace.Known\nPadrão • %ProgramFiles%\\WinForge Studio\\Jobs\nPasta escolhida\\WinForge-Jobs-<GUID> • proprietário, permissões, identidade física e .winforge-root");

    public static readonly Help Recovery = new("Limpar Montagens Órfãs", "Recuperação",
        "Limpar agora verifica as sessões do WinForge, libera as hives e confere a identidade de cada montagem com o DISM. Se restarem arquivos em uma pasta com diário válido, uma nova consulta precisa confirmar que toda a sessão está livre antes do isolamento.",
        "Permite repetir a recuperação sem reiniciar o computador. A origem e as seleções do projeto aberto são mantidas.",
        "O descarte perde mudanças não salvas da cópia interrompida. As pastas isoladas continuam ocupando espaço e o log informa o caminho. Sem confirmação segura, a pasta permanece no local e a verificação fica pendente.",
        Risk.Moderate, "Jobs\\<GUID>\\active_mounts.json\nreg unload HKLM\\WinForge_<id>\ndism /Get-MountedImageInfo\n/Remount-Image se necessário\n/Unmount-Image /Discard\n/Cleanup-Mountpoints ou /Cleanup-Wim apenas para uma montagem inválida isolada.\nPasta não vazia (0x80070091) → nova consulta do DISM e validação do diário → Jobs\\residuos-<GUID>, sem exclusão recursiva.");

    public static readonly Help Source = new("Mídia de origem", "Imagem do Windows",
        "A ISO traz os arquivos de instalação e de inicialização. Um WIM ou ESD avulso contém as edições do Windows, sem o restante da mídia.",
        "Trabalhe em uma cópia e mantenha a mídia original intacta. Abra uma ISO para criar outra ISO inicializável.",
        "Use uma fonte oficial e confiável. Modificações invalidam a correspondência com o hash publicado pela Microsoft. Confira o espaço livre em Pasta de trabalho.",
        Risk.Safe, "ISO → cópia temporária em NTFS\nsources\\install.wim ou install.esd\ndism /English /Get-ImageInfo /ImageFile:<arquivo>");

    public static readonly Help Editions = new("Escolha das edições", "Imagem do Windows",
        "A edição principal vira o índice 1 e recebe a personalização offline. Marque outras edições para incluí-las sem alterações internas.",
        "Omitir índices que você não usa pode reduzir o tamanho final e evita instalar uma edição diferente por engano.",
        "O XML e a pasta $OEM$ são comuns a toda a ISO. O particionamento automático instala o primeiro índice. Trocar de edição limpa o inventário.",
        Risk.Moderate, "dism /Export-Image /SourceIndex:<índice> /DestinationImageFile:<cópia.wim>\n/Compress:max • WIM\n/Compress:recovery • ESD");

    public static readonly Help Boot = new("Ambiente de instalação", "Windows PE",
        "Este índice do boot.wim inicia a instalação. Em mídias oficiais, geralmente é o índice 2, identificado como Windows Setup.",
        "Permite que o instalador encontre o disco ou a placa de rede antes de carregar o Windows.",
        "Escolher o índice errado deixa o Setup sem o driver ou sem as chaves de compatibilidade. Confira o nome do índice.",
        Risk.Moderate, @"sources\boot.wim → /Mount-Image /Index:<índice> → /Commit");

    public static readonly Help Promotions = new("Iniciar e promoções", "Apps da ISO",
        "Um atalho no Iniciar pode oferecer um download da Store. Os controles de fixação alteram o menu e os de remoção procuram pacotes reais na edição e na primeira entrada de cada nova conta.",
        "Selecione os aplicativos individualmente ou use o atalho de seleção para WhatsApp, Adobe Express, LinkedIn e Spotify. Salve as escolhas em JSON para reutilizá-las em outras imagens.",
        "O layout substitui os fixados iniciais nos sistemas compatíveis. Aplicativos restaurados de backup, programas Win32, aplicativos web ou downloads posteriores podem reaparecer. Confira também o log da nova conta.",
        Risk.Moderate, "ConfigureStartPins • LayoutModification.json\nNTUSER • ContentDeliveryManager\nDISM • /Remove-ProvisionedAppxPackage\nNTUSER • RunOnce\\WinForgeApps\n%LOCALAPPDATA%\\WinForge-Apps.log");

    public static readonly Help Inventory = new("Aplicativos da edição", "Apps da ISO",
        "Todos os aplicativos reúne a leitura da edição e as opções do catálogo. WhatsApp, Adobe Express, LinkedIn e Spotify aparecem no topo mesmo quando o DISM não confirma a instalação.",
        "Use Só na imagem para filtrar o inventário offline ou Atalhos e fixados para inspecionar o Iniciar. Marcar uma opção inclui a remoção no plano. Salve as escolhas em JSON para reutilizá-las.",
        "Um atalho, manifesto ou registro de programa pode existir sem um aplicativo funcional. Itens do catálogo são possibilidades. Para conferir uma instalação real, use Windows instalado.",
        Risk.Safe, "dism /Image:<montagem> /Get-ProvisionedAppxPackages\nWindows\\System32 e SysWOW64\\OneDriveSetup.exe\nProgram Files\\WindowsApps e Windows\\SystemApps • AppxManifest.xml\nSOFTWARE e Users\\Default\\NTUSER.DAT • Uninstall (64 e 32 bits)\nMenu Iniciar • atalhos e layouts JSON/XML\n/Get-Features • /Get-Capabilities • /Get-Packages");

    public static readonly Help InstalledApps = new("Windows instalado", "Relatório externo",
        "Salve o script em uma pasta nova e leve-o ao Windows que deseja conferir. Execute-o no Windows PowerShell dessa conta. Abra aqui o arquivo WinForge.apps.json gerado na pasta do script.",
        "Veja os pacotes registrados, programas Win32 e entradas do Iniciar após a instalação, inclusive itens que chegaram pela Store. Uma execução como administrador também permite consultar os pacotes provisionados.",
        "O relatório pode revelar os programas usados nessa conta. Revise-o antes de compartilhar. Cada origem tem sua própria linha. O arquivo permanece separado das escolhas do perfil e da ISO.",
        Risk.Safe, "Windows PowerShell\n.\\Export-WinForgeApps.ps1\nGet-AppxPackage • Get-AppxProvisionedPackage -Online • Get-StartApps\nUninstall • máquina e usuário\nJSON • WinForge.Apps.v1");

    public static readonly Help Payload = new("Origem dos arquivos de recursos", "Componentes",
        "Uma pasta FoD ou SxS fornece arquivos ausentes para habilitar recursos opcionais e sob demanda. Clique novamente para voltar à seleção automática.",
        "O DISM procura o conteúdo localmente, sem solicitar arquivos ao Windows Update.",
        "A pasta deve corresponder à versão, ao idioma e à arquitetura da edição. Uma origem incompatível pode interromper a geração.",
        Risk.Moderate, "dism /Image:<montagem> /Enable-Feature ou /Add-Capability\n/Source:<pasta> /LimitAccess");

    public static readonly Help Packages = new("Liberar pacotes do sistema", "Proteção do projeto",
        "Libera a seleção de pacotes CBS não bloqueados nesta sessão. Componentes essenciais identificados permanecem protegidos.",
        "Permite retirar um pacote específico de uma imagem de laboratório após testar as dependências.",
        "Pode impedir o boot, quebrar atualizações ou exigir reinstalação. A lista de proteção não conhece todas as dependências. Teste em VM.",
        Risk.Advanced, "dism /Image:<montagem> /Remove-Package /PackageName:<identidade>\nA autorização não é gravada no JSON.");

    public static readonly Help Tweaks = new("Ajustes offline", "Personalização",
        "As opções gravam políticas da máquina ou preferências do perfil padrão. Quando necessário, um comando é agendado para o Windows instalado.",
        "Os novos perfis herdam a configuração sem alterar o Windows deste computador.",
        "Uma política de domínio ou uma atualização pode substituir o ajuste. Alguns valores dependem da edição e da versão do Windows.",
        Risk.Moderate, @"reg load HKLM\WinForge_<id> <hive offline>" + "\nEscrita com tipo explícito\n" + @"reg unload HKLM\WinForge_<id>");

    public static readonly Help Services = new("Inicialização de serviços", "Serviços do Windows",
        "Ative uma linha para aplicar o modo indicado. Automático inicia com o sistema. Manual permite iniciar sob demanda. Desativado bloqueia a inicialização.",
        "Defina o comportamento de cada serviço sem remover seus arquivos. Linhas desmarcadas preservam a configuração da imagem.",
        "Um serviço desativado também pode bloquear outros que dependam dele. Um serviço ausente interrompe a gravação.",
        Risk.Moderate, @"SYSTEM\ControlSet00N\Services\<serviço>\Start" + "\n2 • Automático\n3 • Manual\n4 • Desativado");

    public static readonly Help Apps = new("Fila de programas", "Aplicativos",
        "A fila confere o SHA-256 e executa um item por vez. Se ocorrer uma falha, verifique o log antes de executar WinForge.ps1 novamente.",
        "Arraste bibliotecas para antes dos programas que as utilizam. Ao retomar o mesmo plano, a fila pula as etapas já concluídas.",
        "Os argumentos ficam em texto claro. Não inclua senhas. O WinGet não fixa versão e usa --skip-dependencies. Inclua os pré-requisitos antes do programa. Visual C++ AIO é uma coletânea de terceiros (abbodi1406/vcredist). Confira a origem e a licença antes de executar com privilégios elevados.",
        Risk.Advanced, @"sources\$OEM$\$1\Setup\Apps\" + "\nSetupComplete.cmd ou FirstLogonCommands\n" +
            @"%SystemRoot%\Temp\WinForge_Setup.log" + "\n" + @"%SystemRoot%\Setup\Scripts\WinForge.ps1");

    public static readonly Help Setup = new("Respostas de instalação", "Automação",
        "O arquivo autounattend.xml fornece respostas para etapas do Windows Setup. Campos em branco mantêm o comportamento interativo.",
        "A prévia exibe as seções geradas à medida que você configura a instalação. A senha fica mascarada na prévia.",
        "A mídia pode conter a senha em texto legível. Use credenciais temporárias e mantenha a ISO protegida. Valide no Windows SIM e em VM.",
        Risk.Advanced, "autounattend.xml na raiz da ISO\nwindowsPE → specialize → oobeSystem");

    public static readonly Help Drivers = new("Adicionar drivers INF", "Integrações",
        "O DISM pesquisa recursivamente arquivos INF na pasta. Escolha Setup para o ambiente de instalação ou Windows para a edição principal.",
        "Drivers de armazenamento permitem que o Setup encontre o SSD. Drivers de rede podem disponibilizar a conexão durante o primeiro uso.",
        "Use pacotes assinados e compatíveis com a arquitetura. Um driver inadequado pode impedir a inicialização. Evite incluir coleções inteiras no boot.wim.",
        Risk.Moderate, "dism /Image:<montagem> /Add-Driver /Driver:<pasta> /Recurse");

    public static readonly Help Updates = new("Integrar atualização", "Integrações",
        "O DISM integra os pacotes MSU e CAB à edição principal na ordem da lista, antes dos drivers e ajustes. Use Subir e Descer para posicionar os pré-requisitos.",
        "Reduz o volume de atualizações a baixar depois da instalação e pode atender pré-requisitos de componentes.",
        "Confira versão, idioma, arquitetura e atualizações de pré-requisito. Não misture pacotes de versões diferentes. Reinicializações pendentes podem limitar o DISM.",
        Risk.Moderate, "dism /Image:<montagem> /Add-Package /PackagePath:<arquivo>");

    public static readonly Help Presets = new("Perfis de personalização", "Perfis",
        "Um preset substitui ajustes e serviços. Salvar JSON guarda também as edições, remoções de aplicativos, fila, opções de instalação, componentes, drivers, atualizações e opções de saída.",
        "Quando a edição e a versão coincidem, remoções Appx compatíveis podem ser revisadas sem montar a imagem. Use Conferir apps para antecipar a verificação ou deixe o WinForge validar os pacotes na geração.",
        "Um perfil pode referenciar executáveis e scripts. Carregue apenas JSON confiável. Caminhos e argumentos são salvos em texto claro.",
        Risk.Moderate, "JSON • versão 2, com leitura da versão 1\nEdições por nome e arquitetura. Identidades Appx conferidas na imagem atual.\nOs arquivos locais ficam fora do JSON. Escolha a mídia e o destino a cada sessão.");

    public static readonly Help IsoWriterOptions = new("Gravador e rótulo da ISO", "Construção",
        "O modo automático usa o IMAPI2 do Windows. Quando o gravador é incompatível, pode usar o Oscdimg instalado pelo ADK. O rótulo identifica o volume no Explorador.",
        "Permite escolher o mesmo gravador em várias mídias e identificar a edição pelo rótulo.",
        "Oscdimg exige o ADK. A verificação do conteúdo não garante que todos os firmwares iniciarão a imagem. Use até 15 letras sem acentos, números, ponto ou sublinhado.",
        Risk.Safe, "UDF 1.02 • BIOS e UEFI\nIMAPI2FS.VolumeName ou Oscdimg -l<rótulo>\nConferência dos arquivos na ISO antes de publicar.");

    public static readonly Help Split = new("Dividir WIM para FAT32", "Construção",
        "Divide o install.wim acima de 4.294.967.295 bytes em install.swm, install2.swm e partes seguintes na pasta sources.",
        "Permite extrair o conteúdo da ISO para um pendrive FAT32. Mantenha todos os segmentos juntos.",
        "A ISO completa pode exceder 4 GB. Desmarque ESD. O WinForge abre WIM e ESD como entrada e não edita diretamente SWM. Um arquivo indivisível grande demais interrompe a geração.",
        Risk.Moderate, @"DISM /Split-Image /ImageFile:<cópia.wim> /SWMFile:sources\install.swm /FileSize:3800 /CheckIntegrity");

    public static readonly Help Esd = new("Compressão ESD", "Construção",
        "Converte o WIM editado para install.esd com compressão de recuperação ao preparar a ISO.",
        "Em geral produz uma mídia menor. A opção desmarcada mantém install.wim e facilita a manutenção posterior.",
        "Exige mais CPU e espaço temporário. Para editar novamente será necessário exportar para WIM. O tamanho final pode ultrapassar o limite do FAT32.",
        Risk.Safe, @"dism /Export-Image /DestinationImageFile:sources\install.esd /Compress:recovery");

    public static readonly Help NoPrompt = new("UEFI sem confirmação", "Construção",
        "Seleciona a imagem EFI que inicia o instalador sem pedir para pressionar uma tecla. A entrada de BIOS continua presente.",
        "Permite iniciar automaticamente uma instalação controlada em máquinas UEFI ou ambientes de teste.",
        "Pode reiniciar a instalação em loop se a mídia continuar em primeiro lugar. Não combine com apagamento automático do disco.",
        Risk.Advanced, @"efi\microsoft\boot\efisys_noprompt.bin" + "\nBIOS → boot\\etfsboot.com");

    public static readonly Help Build = new("Gerar mídia de instalação", "Construção",
        "O WinForge aplica as alterações na cópia de trabalho e cria uma ISO com entradas BIOS e UEFI usando o gravador do Windows. O ADK é opcional.",
        "O SHA-256 ajuda a conferir a integridade da cópia gerada. Para guardar só as edições, exporte um WIM ou ESD avulso.",
        "A mídia perde a identidade da ISO oficial. Teste primeiro em uma VM descartável. O hash identifica o arquivo, sem atestar compatibilidade.",
        Risk.Moderate, "IMAPI2FS • UDF 1.02 • catálogo El Torito BIOS + EFI\nSHA-256 da ISO final. Oscdimg opcional em caso de falha do IMAPI2.");

    public static readonly Help[] Sections = [Source, Inventory, Tweaks, Services, Apps, Setup, Drivers, Presets, Build];
}
