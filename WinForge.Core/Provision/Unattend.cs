using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

public static partial class Provision
{
    private static readonly XNamespace U = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";
    private static readonly Lazy<HashSet<string>> RegionCodes = new(() =>
        CultureInfo.GetCultures(CultureTypes.SpecificCultures)
            .Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
    private const string ResetLogon = """reg.exe add "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon" /v AutoLogonCount /t REG_DWORD /d 0 /f""";
    private const string NroCommand = @"reg.exe add HKLM\SOFTWARE\" + Nro + " /v BypassNRO /t REG_DWORD /d 1 /f";
    private const string Runner = @"""%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"" -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned";
    private const string ScriptArg = @" -File ""%SystemRoot%\Setup\Scripts\WinForge.ps1""";
    private static string CheckCommand(string name) => $@"reg.exe add HKLM\SYSTEM\{Lab} /v {name} /t REG_DWORD /d 1 /f";

    public static Edit[] BootEdits(SetupOptions o) => new[]
    {
        (o.BypassTPMCheck, nameof(o.BypassTPMCheck)),
        (o.BypassSecureBootCheck, nameof(o.BypassSecureBootCheck)),
        (o.BypassRAMCheck, nameof(o.BypassRAMCheck)),
        (o.BypassCPUCheck, nameof(o.BypassCPUCheck))
    }.Where(x => x.Item1).Select(x => new Edit(Hive.System, Lab, x.Item2, 1)).ToArray();

    public static Edit[] InstallEdits(SetupOptions o)
    {
        List<Edit> edits = [];
        if (o.BypassNRO) edits.Add(new Edit(Hive.Software, Nro, "BypassNRO", 1));
        if (o.HidePrivacy) edits.Add(new Edit(Hive.Software, Privacy, "DisablePrivacyExperience", 1));
        return edits.ToArray();
    }

    internal static bool Confirmed(SetupOptions o) =>
        Regex.IsMatch(o.DiskNumber, @"\A(0|[1-9][0-9]{0,2})\z") &&
        byte.TryParse(o.DiskNumber, NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
        o.ConfirmErase == "APAGAR " + o.DiskNumber;

    private static void ValidateSetup(SetupOptions o)
    {
        if (typeof(SetupOptions).GetProperties().Any(p => p.GetValue(o) is null))
            throw new ArgumentException("Perfil de instalação incompleto. Remova os valores nulos.");
        if (o.Partition && !Confirmed(o))
            throw new ArgumentException("O particionamento apaga o disco. Informe um índice de 0 a 255 e confirme com APAGAR seguido de espaço e do número do disco.");
        if (o.OmitLocalPassword && (o.UserName.Length == 0 || o.Password.Length != 0 || o.AutoLogon))
            throw new ArgumentException("Para omitir a senha, informe o nome da conta local, deixe a senha vazia e desative o logon automático.");
        if (o.UserName.Length > 0)
        {
            if (!Regex.IsMatch(o.UserName, @"\A[\p{L}0-9_-][\p{L}\p{M}0-9 ._-]{0,19}\z") ||
                o.UserName.EndsWith('.') || o.UserName.EndsWith(' ') ||
                Regex.IsMatch(o.UserName, @"\A(Administrator|Administrador|Guest|Convidado|DefaultAccount|Default|Public|WDAGUtilityAccount|CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new ArgumentException("Escolha outro nome de conta local. Use até 20 caracteres e evite contas reservadas e espaços nas extremidades.");
            if (!o.OmitLocalPassword &&
                (string.IsNullOrWhiteSpace(o.Password) || o.Password.Length > 127 || o.Password.Any(char.IsControl)))
                throw new ArgumentException("Informe a senha temporária da conta local, com até 127 caracteres e sem quebras de linha.");
            try { XmlConvert.VerifyXmlChars(o.Password); }
            catch (XmlException) { throw new ArgumentException("A senha contém caracteres inválidos para o XML."); }
        }
        else if (o.AutoLogon || o.Password.Length > 0)
            throw new ArgumentException("A senha e o logon automático exigem um nome de conta local.");
        if (o.ComputerName.Length > 0 &&
            (!Regex.IsMatch(o.ComputerName, @"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,13}[A-Za-z0-9])?\z") || o.ComputerName.All(char.IsDigit)))
            throw new ArgumentException("O nome do computador aceita até 15 letras ASCII, números e hífens internos. Não use somente números.");
        if (o.ComputerName.Length > 0 && o.UserName.Equals(o.ComputerName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use nomes diferentes para o computador e para o usuário.");
        ValidateRegion(o);
        if (o.TimeZone.Length > 0 && !TimeZoneInfo.GetSystemTimeZones().Any(z => z.Id.Equals(o.TimeZone, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Fuso desconhecido. Informe o identificador do Windows listado por tzutil /l.");
        if (o.SetupComplete && o.ShowProgress)
            throw new ArgumentException("Para exibir o progresso no primeiro logon, desative SetupComplete.cmd.");
    }

    internal static void ValidateRegion(SetupOptions o)
    {
        foreach (var code in new[] { o.Language, o.Locale })
            if (code.Length > 0 && !RegionCodes.Value.Contains(code))
                throw new ArgumentException("Confira idioma e formato regional. Use uma etiqueta de região como pt-BR.");
        if (o.Keyboard.Length == 0 || RegionCodes.Value.Contains(o.Keyboard)) return;
        if (!Regex.IsMatch(o.Keyboard, @"\A[0-9a-fA-F]{4}:[0-9a-fA-F]{8}\z") ||
            !int.TryParse(o.Keyboard.AsSpan(0, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int language) ||
            language is 0 or 0x1000 || !CultureInfo.GetCultures(CultureTypes.SpecificCultures).Any(c => c.LCID == language))
            throw new ArgumentException("Idioma de entrada inválido. Use pt-BR ou 0416:00010416 para ABNT2.");
        // Catálogo de layouts disponíveis no Windows de preparação, somente leitura.
        // O idioma do teclado pode diferir do idioma de exibição. Não constranger o par ao sufixo do KLID.
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var layout = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts\" + o.Keyboard[5..], writable: false);
        if (layout == null)
            throw new ArgumentException("O identificador de teclado não consta no Windows de preparação. Confira o layout ou use uma região como pt-BR.");
    }

    internal static string Architecture(string arch) => arch.Trim().ToLowerInvariant() switch
    {
        "x64" or "amd64" or "9" => "amd64",
        "x86" or "i386" or "0" => "x86",
        "arm64" or "12" => "arm64",
        _ => throw new ArgumentException("A arquitetura do Windows deve ser x64, x86 ou arm64.")
    };

    private static XElement E(string name, params object?[] contents) => new(U + name, contents);
    private static XAttribute Add() => new(Wcm + "action", "add");

    private static void AddDisk(XElement setup, string disk)
    {
        // O DiskPart do WinPE é o único responsável pela criação das partições.
        setup.Add(E("ImageInstall", E("OSImage",
            E("InstallFrom", E("MetaData", Add(), E("Key", "/IMAGE/INDEX"), E("Value", "1"))),
            E("InstallTo", E("DiskID", disk), E("PartitionID", WindowsPartitionNumber)), E("WillShowUI", "OnError"))));
    }

    /// <summary>A visualização sempre mascara credenciais e retém a seção destrutiva até a confirmação.</summary>
    public static string Xml(SetupOptions o, string arch, bool hasQueue, bool preview = true)
    {
        var root = BuildAnswer(o, arch, hasQueue, preview);
        return root.HasElements ? "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" + root : "";
    }

    internal static XElement BuildAnswer(SetupOptions o, string arch, bool hasQueue, bool preview)
    {
        if (!preview) ValidateSetup(o);
        string platform = Architecture(arch);
        XElement Component(string name) => E("component",
            new XAttribute("name", "Microsoft-Windows-" + name), new XAttribute("processorArchitecture", platform),
            new XAttribute("publicKeyToken", "31bf3856ad364e35"), new XAttribute("language", "neutral"),
            new XAttribute("versionScope", "nonSxS"));

        XElement root = E("unattend", new XAttribute(XNamespace.Xmlns + "wcm", Wcm.NamespaceName));
        void Pass(string name, params XElement[] components)
        {
            var content = components.Where(c => c.Nodes().Any()).ToArray();
            if (content.Length != 0) root.Add(E("settings", new XAttribute("pass", name), content));
        }

        XElement RegionSettings(bool pe)
        {
            var intl = Component("International-Core" + (pe ? "-WinPE" : ""));
            if (!string.IsNullOrEmpty(o.Language))
            {
                if (pe) intl.Add(E("SetupUILanguage", E("UILanguage", o.Language)));
                intl.Add(E("UILanguage", o.Language));
            }
            if (!string.IsNullOrEmpty(o.Keyboard)) intl.Add(E("InputLocale", o.Keyboard));
            if (!string.IsNullOrEmpty(o.Locale)) intl.Add(E("SystemLocale", o.Locale), E("UserLocale", o.Locale));
            return intl;
        }

        XElement setup = Component("Setup");
        if (o.Partition)
        {
            if (Confirmed(o)) AddDisk(setup, o.DiskNumber);
            else setup.Add(new XComment(" Aguardando confirmação para apagar o disco e instalar em GPT. "));
        }
        if (o.AcceptEula) setup.Add(E("UserData", E("AcceptEula", true)));
        Edit[] boot = BootEdits(o);
        var commands = boot.Select(edit => CheckCommand(edit.Name)).ToList();
        if (CanPartition(o))
            commands.Add($@"X:\Windows\System32\cmd.exe /d /c X:\Windows\System32\WinForge-Partition.cmd {o.DiskNumber}");
        if (commands.Count != 0)
            setup.Add(E("RunSynchronous", commands.Select((command, i) =>
                E("RunSynchronousCommand", Add(), E("Order", i + 1), E("Path", command)))));
        Pass("windowsPE", RegionSettings(true), setup);

        XElement specialize = Component("Shell-Setup"), deploy = Component("Deployment");
        if (!string.IsNullOrEmpty(o.ComputerName)) specialize.Add(E("ComputerName", o.ComputerName));
        if (!string.IsNullOrEmpty(o.TimeZone)) specialize.Add(E("TimeZone", o.TimeZone));
        if (o.BypassNRO)
            deploy.Add(E("RunSynchronous", E("RunSynchronousCommand", Add(), E("Order", 1), E("Path", NroCommand))));
        Pass("specialize", specialize, deploy);

        XElement shell = Component("Shell-Setup"), oobe = E("OOBE");
        if (o.AcceptEula) oobe.Add(E("HideEULAPage", true));
        if (o.HidePrivacy) oobe.Add(E("ProtectYourPC", 3));
        if (o.HideNetwork) oobe.Add(E("HideWirelessSetupInOOBE", true));
        if (o.HideOnlineAccount) oobe.Add(E("HideOnlineAccountScreens", true));
        if (oobe.HasElements) shell.Add(oobe);
        XElement Password() => E("Password", E("Value", preview ? "••••••" : o.Password), E("PlainText", true));
        if (!string.IsNullOrEmpty(o.UserName))
        {
            shell.Add(E("UserAccounts", E("LocalAccounts",
                E("LocalAccount", Add(), E("Name", o.UserName), E("Group", "Administrators"),
                    o.OmitLocalPassword ? null : Password()))));
            if (o.AutoLogon)
                shell.Add(E("AutoLogon", E("Username", o.UserName), E("Enabled", true), E("LogonCount", 1), Password()));
        }

        var first = E("FirstLogonCommands");
        void First(string title, string command, bool visible = false) =>
            first.Add(E("SynchronousCommand", Add(), E("Order", first.Elements().Count() + 1),
                E("Description", title), E("CommandLine", command), E("RequiresUserInput", visible)));
        if (o.AutoLogon && !string.IsNullOrEmpty(o.UserName)) First("Encerrar logon automático", ResetLogon);
        if (hasQueue && !o.SetupComplete)
            First("WinForge Studio", Runner + (o.ShowProgress ? "" : " -WindowStyle Minimized") + ScriptArg, o.ShowProgress);
        if (first.HasElements) shell.Add(first);
        Pass("oobeSystem", RegionSettings(false), shell);
        ValidateAnswer(root, arch, o, hasQueue, preview);
        return root;
    }
}
