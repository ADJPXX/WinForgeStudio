using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WinForge.KnowledgeBase;
using Definitions = WinForge.KnowledgeBase.Catalog;

namespace WinForge.Core;

public sealed record Software(string Name, string Source, string Arguments, string Sha256, Help Help);

public static partial class Provision
{
    private const string VcUrl = "https://github.com/abbodi1406/vcredist/releases/download/v0.107.0/VisualCppRedist_AIO_x86_x64.exe";
    private const string DxUrl = "https://download.microsoft.com/download/8/4/A/84A35BF1-DAFE-4AE8-82AF-AD2AE20B6B14/directx_Jun2010_redist.exe";
    private const string MsiArgs = "/qn /norestart";
    private const string WingetPrefix = "winget:";

    private static Software Remote(string title, string source, string args, string description, string benefit,
        string risks, string hash = "")
    {
        bool managed = source.StartsWith(WingetPrefix, StringComparison.Ordinal);
        string command = managed
            ? "winget " + string.Join(' ', DownloadArgs(source, "<temporário>")) +
              "\nSem versão fixada. O WinGet seleciona a versão disponível e verifica o hash do manifesto. O limite da pasta é 1 GiB. " +
              "A opção --skip-dependencies ignora dependências e recursos do Windows. Se entregar MSI, o padrão muda para msiexec /i <arquivo> " + MsiArgs + "."
            : source + "\nSHA-256 " + hash;
        command += source == DxUrl
            ? "\nExtração /Q /T:<pasta temporária> → DXSETUP.exe " + args
            : "\nArgumentos padrão do EXE → " + args;
        if (managed)
            risks += " O WinGet pode escolher uma versão diferente a cada geração. Inclua os pré-requisitos antes deste item na fila. Para fixar a versão, importe um instalador local.";
        return new(title, source, args, hash, new(title, "Programas · Catálogo x64", description, benefit,
            risks + " Inclua apenas se puder redistribuir o programa. O download ocorre na geração da mídia.",
            source == VcUrl ? Risk.Advanced : Risk.Moderate, command));
    }

    public static IReadOnlyList<Software> Catalog { get; } = Array.AsReadOnly<Software>(
    [
        Remote("7-Zip", "winget:7zip.7zip", "/S",
            "Compactador de arquivos com suporte a 7z, ZIP e extração de vários formatos, inclusive imagens WIM.",
            "Facilita extrair ferramentas e transportar coleções de arquivos após instalar o Windows.",
            "Adiciona integração ao Explorer. Mantenha o leitor atualizado antes de abrir arquivos de terceiros."),
        Remote("VLC", "winget:VideoLAN.VLC", "/S",
            "Reprodutor de áudio e vídeo que acompanha seus próprios decodificadores.",
            "Permite reproduzir vários formatos sem instalar pacotes de codecs no sistema.",
            "Em edições N, programas que dependem das APIs de mídia do Windows ainda precisam do Media Feature Pack."),
        Remote("Brave", "winget:Brave.Brave", "--do-not-launch-chrome --system-level",
            "Navegador baseado em Chromium com bloqueio integrado de rastreadores e atualização própria.",
            "Disponibiliza um navegador adicional para todos os usuários.",
            "Bloqueios podem interferir em logins e sites. O instalador pode registrar serviços e tarefas de atualização."),
        Remote("Firefox", "winget:Mozilla.Firefox", "-ms",
            "Navegador da Mozilla baseado no mecanismo Gecko.",
            "Ajuda a testar páginas em um mecanismo diferente do Chromium e oferece opções de privacidade.",
            "Pode instalar um serviço de manutenção. O idioma da versão entregue depende do catálogo e do computador de origem."),
        Remote("Notepad++", "winget:Notepad++.Notepad++", "/S",
            "Editor de texto para código, logs e arquivos de configuração, com realce de sintaxe.",
            "Oferece busca em vários arquivos e edição avançada já na primeira sessão.",
            "Plugins são executados pelo editor e devem ser avaliados à parte. A instalação pode alterar o menu do Explorer."),
        Remote("Everything", "winget:voidtools.Everything", "/S",
            "Indexa nomes de arquivos nos volumes locais, com suporte a consulta rápida da tabela NTFS.",
            "Localiza caminhos por nome sem aguardar a indexação do conteúdo dos arquivos.",
            "Pode instalar um serviço privilegiado e revelar nomes de arquivos de outros usuários. Revise quais volumes serão indexados."),
        Remote("Visual C++ AIO", VcUrl, "/ai /gm2",
            "Coletânea de terceiros do projeto abbodi1406/vcredist, versão 0.107.0, com redistribuíveis x86 e x64.",
            "Pode resolver a falta de bibliotecas MSVCP e VCRUNTIME em aplicações de diferentes gerações.",
            "O repacotamento pode remover versões prévias e instalar componentes legados. Para ambientes restritos prefira redistribuíveis oficiais locais.",
            "1990EBB978D80B7A2ABDD76FA6562F5969E39B775DC4A846CA9398A354D27B6B"),
        Remote(".NET Desktop Runtime 8", "winget:Microsoft.DotNet.DesktopRuntime.8", "/install /quiet /norestart",
            "Inclui as bibliotecas para aplicativos WPF e Windows Forms x64 destinados ao .NET 8.",
            "Permite iniciar aplicativos dependentes dessa versão sem baixar o SDK de desenvolvimento.",
            "Confira o ciclo de suporte da versão 8. Aplicativos x86 e .NET Framework exigem outros componentes."),
        Remote(".NET Desktop Runtime 10", "winget:Microsoft.DotNet.DesktopRuntime.10", "/install /quiet /norestart",
            "Adiciona o runtime gráfico e o runtime base do .NET 10 para processos x64.",
            "Atende aplicações de desktop modernas sem carregar o pacote completo de desenvolvimento.",
            "O Windows de destino deve ser compatível. Aplicações que fixam outra versão principal podem precisar de outro runtime."),
        Remote("DirectX • Junho de 2010", DxUrl, "/silent",
            "Pacote offline da Microsoft com componentes legados como D3DX e XAudio, instalados em paralelo ao DirectX do sistema.",
            "Atende jogos antigos que procuram DLLs específicas, inclusive sem acesso à internet no primeiro logon.",
            "Requer espaço temporário para extrair os instaladores. Não atualiza o driver gráfico nem os recursos da GPU.",
            "053F76DCBB28802E23341B6A787E3B0791C0FA5C8D4D011B1044172DBF89C73B")
    ]);

    private static bool Supported(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".exe" or ".msi" or ".msix" or ".bat" or ".ps1";

    internal static string RequireLocal(string source, bool importing = false)
    {
        if (!Path.IsPathFullyQualified(source) || source[1] != ':' || source.AsSpan(2).Contains(':') ||
            !Supported(source) || new DriveInfo(source[..2]).DriveType == DriveType.Network)
            throw new ArgumentException("Escolha um arquivo local .exe, .msi, .msix, .ps1 ou .bat.");
        source = Path.GetFullPath(source);
        StudioSession.RequireExternalPath(source);
        // Verificar do volume à folha evita atravessar uma junção para uma montagem
        // temporária ou para um caminho de rede antes de rejeitar a origem.
        for (int i = 3; i < source.Length; i++)
            if (source[i] == Path.DirectorySeparatorChar &&
                File.GetAttributes(source[..i]).HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("A pasta do instalador não pode conter links ou junções.");
        // Na importação, diferenciar um arquivo ausente de um caminho inseguro.
        // GetAttributes propaga FileNotFoundException só depois de validar as pastas.
        if ((!importing && !File.Exists(source)) ||
            (File.GetAttributes(source) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new ArgumentException("Escolha um instalador existente sem links.");
        return MediaEngine.ValidateMediaPath(source);
    }

    // Examina a assinatura textual do empacotador. Nunca inicia o instalador no computador de preparação.
    internal static string Suggest(string name, byte[] header)
    {
        if (Path.GetExtension(name).Equals(".msi", StringComparison.OrdinalIgnoreCase)) return MsiArgs;
        if (!Path.GetExtension(name).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return "";
        string data = Encoding.ASCII.GetString(header).Replace("\0", "");
        bool Has(string token) => data.Contains(token, StringComparison.OrdinalIgnoreCase);
        if (Has("Inno Setup")) return "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-";
        if (Has("Nullsoft") || Has("NSIS") || Regex.IsMatch(name, @"^(?:7z\d|vlc-|npp\.|Everything-)", RegexOptions.IgnoreCase))
            return "/S";
        if (Has("WixBundle") || Has(".wixburn") || Regex.IsMatch(name, @"^(vc_redist|windowsdesktop-runtime|dotnet-runtime)", RegexOptions.IgnoreCase))
            return "/install /quiet /norestart";
        if (name.StartsWith("Firefox Setup", StringComparison.OrdinalIgnoreCase)) return "-ms";
        return "";
    }

    public static async Task<Software> LocalAsync(string path, CancellationToken ct) =>
        await ReadLocalAsync(path, importing: false, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("Arquivo de instalação vazio.");

    internal static async Task<Software?> ReadLocalAsync(string path, bool importing, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        path = RequireLocal(path, importing);
        string name = Path.GetFileName(path);
        using var parent = MediaPathLease.Parent(path);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        MediaPathLease.VerifyHandle(file.SafeFileHandle, path);
        if (file.Length == 0) return null;
        byte[] header = [];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            header = new byte[(int)Math.Min(file.Length, 512 * 1024)];
            await file.ReadExactlyAsync(header, ct).ConfigureAwait(false);
            file.Position = 0;
        }
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
        string args = Suggest(name, header);
        var (action, command, warning) = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".msi" => ("Instala um pacote do Windows Installer.", "msiexec.exe /i", "Verifique os pré-requisitos e arquivos CAB externos."),
            ".msix" => ("Registra um pacote MSIX para o primeiro usuário.", "Add-AppxPackage -Path", "Exige assinatura confiável, dependências e execução no primeiro logon. Não aceita argumentos adicionais."),
            ".bat" => ("Executa um script de lote no interpretador de comandos.", "cmd.exe /d /c", "Leia todo o script, incluindo os programas que ele chama. Confira se retorna um código de saída."),
            ".ps1" => ("Executa um script em Windows PowerShell 5.1.", "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File", "Revise o script. Políticas de assinatura ou módulos ausentes podem impedir sua execução."),
            _ => ("Inicia o executável local com os argumentos da fila.", "", args.Length == 0
                ? "Instalador desconhecido. Obtenha os argumentos silenciosos do fornecedor para evitar bloqueio durante a instalação."
                : "Os argumentos são uma estimativa pelo nome ou conteúdo. Confirme-os com o fornecedor.")
        };
        return new(name, path, args, hash, new(name, "Programas · Arquivo local",
            action + " O WinForge copia somente o arquivo escolhido, com um nome numérico, sem executá-lo na preparação.",
            "Permite preparar um ambiente offline e manter a versão selecionada. O hash será conferido novamente antes da instalação.",
            warning + " O arquivo pode alterar todo o sistema. Verifique a origem e mantenha segredos fora dos argumentos.",
            Risk.Advanced, $"{path}\nSHA-256 {hash}\n{command} <arquivo> {args}".Trim()));
    }

    // Somente para reconhecer opções isoladas. Os argumentos originais vão intactos para a fila.
    private static string[] InstallerTokens(string name, string args, bool batch)
    {
        var tokens = new List<string>();
        var token = new StringBuilder();
        bool quoted = false;
        int backslashes = 0;
        foreach (char c in args)
        {
            // As barras não escapam aspas em lotes. Para executáveis uma aspa
            // após um número ímpar de barras é literal, não encerra o valor.
            if (c == '"' && (batch || backslashes % 2 == 0)) quoted = !quoted;
            else if (!quoted && c == ' ')
            {
                if (token.Length != 0) tokens.Add(token.ToString());
                token.Clear();
            }
            else token.Append(c);
            backslashes = c == '\\' ? backslashes + 1 : 0;
        }
        if (quoted) throw new ArgumentException($"Argumentos inválidos em {name}. Confira as aspas sem par.");
        if (token.Length != 0) tokens.Add(token.ToString());
        return tokens.ToArray();
    }

    private static int TimeoutMinutes(SetupOptions options)
    {
        string value = options.InstallerTimeoutMinutes;
        if (value.Length == 0) return 60;
        if (value.Length <= 3 && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
            && minutes is >= 1 and <= 360) return minutes;
        throw new ArgumentException("O prazo de cada item deve ficar entre 1 e 360 minutos. Deixe em branco para usar 60.");
    }

    private static void ValidateInstallerFlags(string name, string[] tokens, bool msi, bool setupComplete)
    {
        bool ContainsSwitch(string pattern) => tokens.Any(token => Regex.IsMatch(token, pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        if (ContainsSwitch(@"\A(?:/|--?)(?:help|h|\?|forcerestart|promptrestart)\z") ||
            setupComplete && (tokens.Length == 0 ||
                ContainsSwitch(@"\A(?:/|--?)(?:interactive|passive|qb[!+\-]*|qr|qf\+?|showui|ui)\z")))
            throw new ArgumentException($"Revise os argumentos de {name}. A fila exige instalação sem ajuda ou reinício e o SetupComplete exige modo silencioso.");
        if (msi && (ContainsSwitch(@"\A[/-](?:i|x|a|j[mu]?|package|uninstall|update|repair)\z") ||
            setupComplete && !ContainsSwitch(@"\A[/-](?:q|qn|quiet)\z")))
            throw new ArgumentException($"Use apenas opções adicionais para {name}. O WinForge já fornece o MSI e o SetupComplete exige /qn ou /quiet.");
    }

    public static void Validate(SetupOptions o, IReadOnlyList<Software> apps, IReadOnlyList<string> commands)
    {
        ValidateSetup(o);
        _ = TimeoutMinutes(o);
        if (commands.Any(c => c is not (Definitions.HibernateCommand or Definitions.PerformanceCommand)))
            throw new ArgumentException("A fila contém um comando de energia fora do catálogo.");
        foreach (var app in apps)
        {
            if (app is null || app.Arguments is null || app.Sha256 is null || string.IsNullOrWhiteSpace(app.Source) ||
                string.IsNullOrWhiteSpace(app.Name) || app.Name.Any(char.IsControl))
                throw new ArgumentException("A fila contém um programa sem origem ou nome válido.");
            var known = Catalog.SingleOrDefault(c => c.Source == app.Source);
            if (known is null)
            {
                RequireLocal(app.Source);
                if (!Regex.IsMatch(app.Sha256, @"\A[0-9A-Fa-f]{64}\z"))
                    throw new ArgumentException($"Hash ausente ou inválido para {app.Name}.");
            }
            else if (known.Sha256 != app.Sha256 || known.Name != app.Name)
                throw new ArgumentException("Referência de download diferente do catálogo integrado.");

            bool batch = app.Source.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
            if (!Regex.IsMatch(app.Arguments, @"\A[\p{L}\p{N} _=+.:,()/\\""@\-]{0,2048}\z") ||
                (batch && app.Arguments.IndexOfAny(['(', ')']) >= 0))
                throw new ArgumentException($"Argumentos inválidos em {app.Name}. Remova operadores de shell, variáveis, quebras de linha e aspas sem par.");
            if (app.Source.EndsWith(".msix", StringComparison.OrdinalIgnoreCase) && (o.SetupComplete || app.Arguments.Length > 0))
                throw new ArgumentException("Use o primeiro logon e deixe os argumentos vazios para MSIX.");
            var tokens = InstallerTokens(app.Name, app.Arguments, batch);
            bool msi = app.Source.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
            if (known != null || msi || app.Source.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                ValidateInstallerFlags(app.Name, tokens, msi, o.SetupComplete);
        }
    }
}
