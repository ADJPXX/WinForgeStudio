using System.Text.Json.Serialization;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

/// <summary>Opções vazias preservam o fluxo interativo original.</summary>
public sealed class SetupOptions
{
    public bool BypassTPMCheck { get; set; }
    public bool BypassSecureBootCheck { get; set; }
    public bool BypassRAMCheck { get; set; }
    public bool BypassCPUCheck { get; set; }
    public bool BypassNRO { get; set; }
    public bool HideOnlineAccount { get; set; }
    public bool HideNetwork { get; set; }
    public bool HidePrivacy { get; set; }
    public bool AcceptEula { get; set; }
    public string UserName { get; set; } = "";
    [JsonIgnore] public string Password { get; set; } = "";
    public bool AutoLogon { get; set; }
    public string ComputerName { get; set; } = "";
    public string Language { get; set; } = "";
    public string Locale { get; set; } = "";
    public string Keyboard { get; set; } = "";
    public string TimeZone { get; set; } = "";
    public bool Partition { get; set; }
    public string DiskNumber { get; set; } = "0";
    [JsonIgnore] public string ConfirmErase { get; set; } = "";
    public bool SetupComplete { get; set; }
    public bool ShowProgress { get; set; }
}

public static partial class Provision
{
    private const string Lab = @"Setup\LabConfig";
    private const string Nro = @"Microsoft\Windows\CurrentVersion\OOBE";
    private const string Privacy = @"Policies\Microsoft\Windows\OOBE";
    private const string Oobe = "Instalação · OOBE";
    private const string User = "Instalação · Identidade";
    private const string Region = "Instalação · Região";
    private const string Disk = "Instalação · Disco";
    private const string Apps = "Programas · Execução";

    private static Help Hardware(string id, string title, string description, string benefits, string risks) =>
        new(title, "Instalação · Windows 11", description, benefits,
            risks + " O instalador pode ignorar esta chave não documentada. Hardware incompatível fica sem garantia de suporte ou atualizações.",
            Risk.Advanced, $@"boot.wim → SYSTEM\{Lab}\{id} = DWORD 1" + "\nwindowsPE → " + CheckCommand(id));

    public static IReadOnlyDictionary<string, Help> Options { get; } = new Dictionary<string, Help>
    {
        [nameof(SetupOptions.BypassTPMCheck)] = Hardware("BypassTPMCheck", "Tentar ignorar a verificação do TPM",
            "O TPM protege chaves criptográficas. Este sinal pede ao instalador do Windows 11 que prossiga em equipamentos sem TPM compatível.",
            "Pode viabilizar uma avaliação em uma máquina virtual de laboratório sem TPM virtual.",
            "O BitLocker e o Windows Hello podem perder a proteção do hardware. Esta opção não adiciona um TPM."),
        [nameof(SetupOptions.BypassSecureBootCheck)] = Hardware("BypassSecureBootCheck", "Tentar ignorar a verificação de Secure Boot",
            "Solicita que o instalador dispense a verificação da capacidade de inicialização segura. O firmware permanece inalterado.",
            "Permite testar o instalador em ambientes virtuais antigos.",
            "Com o Secure Boot desativado, o firmware pode iniciar carregadores sem assinatura confiável."),
        [nameof(SetupOptions.BypassRAMCheck)] = Hardware("BypassRAMCheck", "Tentar ignorar a memória mínima",
            "Pede ao instalador que aceite uma máquina com menos memória física que o mínimo exigido pelo Windows 11.",
            "Ajuda a testar imagens em VMs experimentais com memória limitada.",
            "A instalação pode parar e a paginação intensa pode tornar o sistema inutilizável."),
        [nameof(SetupOptions.BypassCPUCheck)] = Hardware("BypassCPUCheck", "Tentar ignorar a verificação da CPU",
            "Grava uma preferência experimental de compatibilidade para o processador durante o Windows Setup.",
            "Permite avaliar em laboratório se a compilação aceita um modelo fora da lista oficial.",
            "A chave pode não ter efeito. Instruções de CPU ausentes continuam impedindo o boot mesmo após a cópia dos arquivos."),
        [nameof(SetupOptions.BypassNRO)] = new("Tentar instalação sem internet", Oobe,
            "Grava BypassNRO no Windows de destino para tentar disponibilizar o caminho offline na configuração inicial.",
            "Pode permitir configurar a conta local antes de instalar o driver de rede.",
            "A Microsoft vem retirando esse caminho em algumas builds. A rede e uma conta online ainda podem ser exigidas.",
            Risk.Advanced, $@"install.wim → SOFTWARE\{Nro}\BypassNRO = DWORD 1" + "\nspecialize → " + NroCommand),
        [nameof(SetupOptions.HideOnlineAccount)] = new("Ocultar a tela da conta Microsoft", Oobe,
            "Solicita que a configuração inicial ignore o convite para entrar com uma conta online.",
            "Evita associar o computador a um perfil pessoal durante a preparação.",
            "Algumas edições ainda exigem credenciais. Configure uma conta local para reduzir as etapas manuais.",
            Risk.Moderate, "<HideOnlineAccountScreens>true</HideOnlineAccountScreens>"),
        [nameof(SetupOptions.HideNetwork)] = new("Ocultar a seleção de rede Wi-Fi", Oobe,
            "O Windows pula a etapa que apresenta redes sem fio na primeira configuração.",
            "Economiza uma etapa em máquinas com Ethernet ou com a rede configurada depois.",
            "A conexão pode continuar obrigatória e faltar para ativação, atualizações ou ingresso em domínio.",
            Risk.Moderate, "<HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE>"),
        [nameof(SetupOptions.HidePrivacy)] = new("Pular perguntas de privacidade", Oobe,
            "Dispensa as configurações expressas e tenta ocultar a tela de privacidade dos novos usuários. A coleta necessária do Windows pode continuar.",
            "Reduz a interação inicial e permite configurar o diagnóstico separadamente no catálogo de privacidade.",
            "Serviços baseados em localização e personalização podem precisar de autorização manual. As políticas variam entre edições.",
            Risk.Moderate, "<ProtectYourPC>3</ProtectYourPC>\n" + $@"SOFTWARE\{Privacy}\DisablePrivacyExperience = DWORD 1"),
        [nameof(SetupOptions.AcceptEula)] = new("Aceitar os termos e ocultar a licença", Oobe,
            "Instrui o Windows Setup a considerar aceitos os termos da edição instalada e a pular a página de licença.",
            "Evita a confirmação repetida em testes previamente autorizados.",
            "Leia os termos antes de habilitar. A opção não concede uma licença. Há restrições para OEMs e integradores.",
            Risk.Advanced, "<AcceptEula>true</AcceptEula>\n<HideEULAPage>true</HideEULAPage>"),
        [nameof(SetupOptions.UserName)] = new("Administrador local", User,
            "Cria uma conta local no grupo Administrators durante a configuração inicial. Em branco, o Windows conduz a criação da conta.",
            "Permite entrar e executar a fila de instalação sem depender de um perfil online, quando aceito pela edição.",
            "A conta terá controle total da máquina. Use até 20 caracteres, com espaços apenas no meio do nome, e uma senha exclusiva.",
            Risk.Advanced, "<LocalAccount wcm:action=\"add\"><Name>…</Name><Group>Administrators</Group></LocalAccount>"),
        [nameof(SetupOptions.Password)] = new("Senha temporária da conta", User,
            "Define a senha do administrador criado na instalação. A prévia oculta o valor e perfis JSON não o armazenam.",
            "Permite definir uma credencial diferente a cada compilação da mídia.",
            "A senha fica em texto claro no autounattend.xml da ISO e da pasta de trabalho. Proteja ambas e troque a senha após instalar.",
            Risk.Advanced, "<Password><Value>••••••</Value><PlainText>true</PlainText></Password>"),
        [nameof(SetupOptions.AutoLogon)] = new("Entrar automaticamente uma vez", User,
            "O Windows abre a sessão do administrador local após a configuração. O primeiro comando zera o contador de logons.",
            "Inicia o provisionamento sem exigir a presença de um operador.",
            "Quem tiver acesso ao computador poderá usar uma sessão elevada. Uma falha no primeiro comando pode permitir outro logon automático.",
            Risk.Advanced, "<AutoLogon><Enabled>true</Enabled><LogonCount>1</LogonCount>…</AutoLogon>\n" + ResetLogon),
        [nameof(SetupOptions.ComputerName)] = new("Nome do computador", User,
            "Identifica a máquina na rede. Aceita até 15 letras ASCII, números e hífens. Deixe em branco para manter a escolha do Windows.",
            "Ajuda a reconhecer o computador no inventário ou em um compartilhamento.",
            "O mesmo nome em várias instalações pode causar conflitos de rede e de domínio.",
            Risk.Moderate, "specialize → Microsoft-Windows-Shell-Setup → ComputerName"),
        [nameof(SetupOptions.Language)] = new("Idioma de exibição", Region,
            "Seleciona o idioma da instalação e das janelas do Windows. Informe uma etiqueta como pt-BR presente na mídia.",
            "Preenche a escolha de idioma no Windows PE e na primeira sessão.",
            "A configuração não adiciona pacotes de idioma. Mídias de idioma único podem rejeitar outra opção.",
            Risk.Safe, "windowsPE → SetupUILanguage/UILanguage e UILanguage\noobeSystem → UILanguage"),
        [nameof(SetupOptions.Locale)] = new("Formato regional", Region,
            "Ajusta moeda, datas, números e localidade usada por programas antigos. Exemplo para o Brasil, pt-BR.",
            "Mantém relatórios, planilhas e aplicativos alinhados ao padrão esperado.",
            "Separadores decimais diferentes afetam importações e a localidade afeta programas sem suporte a Unicode.",
            Risk.Safe, "windowsPE + oobeSystem → SystemLocale e UserLocale"),
        [nameof(SetupOptions.Keyboard)] = new("Layout do teclado", Region,
            "Indica ao Windows a disposição das teclas. Use pt-BR ou o identificador 0416:00010416 para ABNT2.",
            "Ajuda a digitar acentos e símbolos desde a instalação.",
            "Um mapeamento incorreto dificulta a digitação da senha, especialmente com teclados físicos diferentes.",
            Risk.Safe, "windowsPE + oobeSystem → InputLocale"),
        [nameof(SetupOptions.TimeZone)] = new("Fuso horário do Windows", Region,
            "Aplica o identificador do fuso, como E. South America Standard Time para Brasília. Consulte a lista local com tzutil /l.",
            "Ajusta o relógio e os horários de tarefas desde a configuração inicial.",
            "Escolher outra região desloca horários locais. O identificador deve existir na versão de destino.",
            Risk.Safe, "specialize → Microsoft-Windows-Shell-Setup → TimeZone"),
        [nameof(SetupOptions.Partition)] = new("Apagar disco e instalar em UEFI/GPT", Disk,
            "O instalador apaga todas as partições do disco indicado, cria EFI de 300 MB, MSR de 16 MB e usa o restante para o Windows.",
            "Automatiza uma instalação limpa do primeiro índice exportado em uma máquina dedicada com boot UEFI.",
            "PERDA TOTAL DOS DADOS DO DISCO ao iniciar a instalação com esta mídia. Confira a ordem dos discos no instalador. O layout não reserva uma partição WinRE separada.",
            Risk.Advanced, "windowsPE → DiskConfiguration/Disk/WillWipeDisk = true\nImageInstall/OSImage → índice 1, partição 3"),
        [nameof(SetupOptions.DiskNumber)] = new("Número do disco de destino", Disk,
            "Índice físico de 0 a 255 visto pelo Windows PE no equipamento de destino. Só tem efeito com particionamento ativo.",
            "Direciona a instalação a um disco específico em máquinas com várias unidades.",
            "A numeração do equipamento de destino pode mudar com controladores ou dispositivos USB. Um índice incorreto apaga o disco errado.",
            Risk.Advanced, "DiskConfiguration/Disk/DiskID e ImageInstall/OSImage/InstallTo/DiskID"),
        [nameof(SetupOptions.ConfirmErase)] = new("Confirmar com APAGAR 0 ou outro índice", Disk,
            "Digite APAGAR seguido de espaço e do número do disco. Esta confirmação local é obrigatória para gerar uma mídia que apaga dados.",
            "Exige conferir novamente o destino sempre que um perfil é carregado ou o número do disco muda.",
            "Após gravar a ISO não haverá outra confirmação do WinForge no equipamento de destino. Tenha um backup verificado.",
            Risk.Advanced, "Confirmação local da geração. O texto não é gravado no XML nem no JSON."),
        [nameof(SetupOptions.SetupComplete)] = new("Executar por SetupComplete.cmd", Apps,
            "Inicia a fila como SYSTEM no final da instalação. Desligado, usa FirstLogonCommands na primeira entrada de um administrador.",
            "Pode preparar programas de máquina antes que o usuário comece a trabalhar.",
            "Chaves OEM podem impedir a execução em edições cliente. Não combine com MSIX, janelas interativas ou instaladores que reiniciam o PC.",
            Risk.Advanced, @"sources\$OEM$\$$\Setup\Scripts\SetupComplete.cmd → WinForge.ps1"),
        [nameof(SetupOptions.ShowProgress)] = new("Exibir progresso no primeiro logon", Apps,
            "Apresenta uma janela de console com a posição e o nome do item em execução na fila.",
            "Ajuda a distinguir um instalador demorado de uma tarefa interrompida.",
            "Fechar a janela pode interromper a sequência. A opção exige FirstLogonCommands e um primeiro usuário administrador.",
            Risk.Safe, @"FirstLogonCommands → RequiresUserInput = true → WinForge.ps1 → Write-Progress")
    };
}
