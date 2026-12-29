using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace WinForge.Core;

public static partial class Provision
{
    // Gramática fechada do subconjunto produzido pelo WinForge. Os nomes nos diagnósticos
    // vêm das regras abaixo. Não incluir valores, elementos recebidos ou credenciais.
    private sealed class AnswerReader(XElement element, string field)
    {
        private XNode? next = element.FirstNode;

        private static InvalidDataException Invalid(string expected) =>
            new($"O autounattend.xml diverge do plano em {expected}. Confira a seção de instalação.");

        private XNode? Next()
        {
            while (next is XText { NodeType: XmlNodeType.Text } text && string.IsNullOrWhiteSpace(text.Value))
                next = next.NextNode;
            return next;
        }

        public void End()
        {
            if (Next() != null) throw Invalid(field);
        }

        public void PendingDisk()
        {
            if (Next() is not XComment { Value: " Aguardando confirmação para apagar o disco e instalar em GPT. " } comment)
                throw Invalid("confirmação do disco");
            next = comment.NextNode;
        }

        private XElement Take(string name, (XName Key, string Value)[] attributes)
        {
            if (Next() is not XElement child || child.Name != U + name ||
                child.Attributes().Count() != attributes.Length ||
                attributes.Any(a => child.Attribute(a.Key)?.Value != a.Value))
                throw Invalid(name);
            next = child.NextNode;
            return child;
        }

        public void Group(string name, Action<AnswerReader> check, params (XName Key, string Value)[] attributes)
        {
            var reader = new AnswerReader(Take(name, attributes), name);
            check(reader);
            reader.End();
        }

        public void Value(string name, string expected)
        {
            var child = Take(name, []);
            if (child.FirstNode is not XText { NodeType: XmlNodeType.Text, NextNode: null } text ||
                text.Value != expected) throw Invalid(name);
            try { XmlConvert.VerifyXmlChars(text.Value); }
            catch (XmlException) { throw Invalid(name); }
        }
    }

    /// <summary>Valida a árvore em uma passagem, antes da serialização. Não cria uma segunda
    /// cópia da resposta com a senha nem aceita comandos vindos do perfil.</summary>
    internal static void ValidateAnswer(XElement root, string arch, SetupOptions options, bool hasQueue, bool preview)
    {
        var o = options;
        string platform = Architecture(arch);
        var xmlns = root.Attribute("xmlns"); // A serialização de XElement acrescenta o namespace padrão.
        if (root.Name != U + "unattend" || (xmlns != null && xmlns.Value != U.NamespaceName) ||
            root.Attribute(XNamespace.Xmlns + "wcm")?.Value != Wcm.NamespaceName ||
            root.Attributes().Count() != (xmlns == null ? 1 : 2))
            throw new InvalidDataException("Raiz ou namespace inesperado no autounattend.xml.");
        if (!preview && o.Partition && !Confirmed(o))
            throw new InvalidDataException("A resposta de instalação exige a confirmação do disco.");

        var document = new AnswerReader(root, "unattend");
        var add = (Wcm + "action", "add");
        void Component(AnswerReader pass, string name, Action<AnswerReader> check) =>
            pass.Group("component", check, ("name", "Microsoft-Windows-" + name),
                ("processorArchitecture", platform), ("publicKeyToken", "31bf3856ad364e35"),
                ("language", "neutral"), ("versionScope", "nonSxS"));

        bool regional = !string.IsNullOrEmpty(o.Language) || !string.IsNullOrEmpty(o.Keyboard) || !string.IsNullOrEmpty(o.Locale);
        void Region(AnswerReader pass, bool pe)
        {
            if (!regional) return;
            Component(pass, pe ? "International-Core-WinPE" : "International-Core", region =>
            {
                if (!string.IsNullOrEmpty(o.Language))
                {
                    if (pe) region.Group("SetupUILanguage", ui => ui.Value("UILanguage", o.Language));
                    region.Value("UILanguage", o.Language);
                }
                if (!string.IsNullOrEmpty(o.Keyboard)) region.Value("InputLocale", o.Keyboard);
                if (string.IsNullOrEmpty(o.Locale)) return;
                region.Value("SystemLocale", o.Locale);
                region.Value("UserLocale", o.Locale);
            });
        }

        void Commands(AnswerReader component, IReadOnlyList<string> paths)
        {
            if (paths.Count == 0) return;
            component.Group("RunSynchronous", commands =>
            {
                int order = 0;
                foreach (string path in paths)
                    commands.Group("RunSynchronousCommand", command =>
                    {
                        command.Value("Order", (++order).ToString(CultureInfo.InvariantCulture));
                        command.Value("Path", path);
                    }, add);
            });
        }

        var peCommands = new List<string>(5);
        if (o.BypassTPMCheck) peCommands.Add(CheckCommand(nameof(o.BypassTPMCheck)));
        if (o.BypassSecureBootCheck) peCommands.Add(CheckCommand(nameof(o.BypassSecureBootCheck)));
        if (o.BypassRAMCheck) peCommands.Add(CheckCommand(nameof(o.BypassRAMCheck)));
        if (o.BypassCPUCheck) peCommands.Add(CheckCommand(nameof(o.BypassCPUCheck)));
        if (CanPartition(o))
            peCommands.Add($@"X:\Windows\System32\cmd.exe /d /c X:\Windows\System32\WinForge-Partition.cmd {o.DiskNumber}");

        bool windowsSetup = o.Partition || o.AcceptEula || peCommands.Count != 0;
        if (regional || windowsSetup)
            document.Group("settings", pass =>
            {
                Region(pass, true);
                if (!windowsSetup) return;
                Component(pass, "Setup", setup =>
                {
                    if (CanPartition(o))
                        setup.Group("ImageInstall", image => image.Group("OSImage", os =>
                        {
                            os.Group("InstallFrom", source => source.Group("MetaData", metadata =>
                            {
                                metadata.Value("Key", "/IMAGE/INDEX");
                                metadata.Value("Value", "1");
                            }, add));
                            os.Group("InstallTo", target =>
                            {
                                target.Value("DiskID", o.DiskNumber);
                                target.Value("PartitionID", WindowsPartitionNumber.ToString(CultureInfo.InvariantCulture));
                            });
                            os.Value("WillShowUI", "OnError");
                        }));
                    else if (o.Partition) setup.PendingDisk();
                    if (o.AcceptEula) setup.Group("UserData", data => data.Value("AcceptEula", "true"));
                    Commands(setup, peCommands);
                });
            }, ("pass", "windowsPE"));

        bool identity = !string.IsNullOrEmpty(o.ComputerName) || !string.IsNullOrEmpty(o.TimeZone);
        if (identity || o.BypassNRO)
            document.Group("settings", pass =>
            {
                if (identity)
                    Component(pass, "Shell-Setup", shell =>
                    {
                        if (!string.IsNullOrEmpty(o.ComputerName)) shell.Value("ComputerName", o.ComputerName);
                        if (!string.IsNullOrEmpty(o.TimeZone)) shell.Value("TimeZone", o.TimeZone);
                    });
                if (o.BypassNRO) Component(pass, "Deployment", deploy => Commands(deploy, [NroCommand]));
            }, ("pass", "specialize"));

        bool screens = o.AcceptEula || o.HidePrivacy || o.HideNetwork || o.HideOnlineAccount;
        bool account = !string.IsNullOrEmpty(o.UserName);
        bool reset = account && o.AutoLogon;
        bool queue = hasQueue && !o.SetupComplete;
        void Password(AnswerReader password)
        {
            password.Value("Value", preview ? "••••••" : o.Password);
            password.Value("PlainText", "true");
        }

        void CheckShell(AnswerReader shell)
        {
            if (screens) shell.Group("OOBE", oobe =>
            {
                if (o.AcceptEula) oobe.Value("HideEULAPage", "true");
                if (o.HidePrivacy) oobe.Value("ProtectYourPC", "3");
                if (o.HideNetwork) oobe.Value("HideWirelessSetupInOOBE", "true");
                if (o.HideOnlineAccount) oobe.Value("HideOnlineAccountScreens", "true");
            });
            if (account)
                shell.Group("UserAccounts", users => users.Group("LocalAccounts", accounts =>
                    accounts.Group("LocalAccount", user =>
                    {
                        user.Value("Name", o.UserName);
                        user.Value("Group", "Administrators");
                        if (!o.OmitLocalPassword) user.Group("Password", Password);
                    }, add)));
            if (reset)
                shell.Group("AutoLogon", auto =>
                {
                    auto.Value("Username", o.UserName);
                    auto.Value("Enabled", "true");
                    auto.Value("LogonCount", "1");
                    auto.Group("Password", Password);
                });
            if (!reset && !queue) return;
            shell.Group("FirstLogonCommands", commands =>
            {
                if (reset)
                    commands.Group("SynchronousCommand", command =>
                    {
                        command.Value("Order", "1");
                        command.Value("Description", "Encerrar logon automático");
                        command.Value("CommandLine", ResetLogon);
                        command.Value("RequiresUserInput", "false");
                    }, add);
                if (queue)
                    commands.Group("SynchronousCommand", command =>
                    {
                        command.Value("Order", reset ? "2" : "1");
                        command.Value("Description", "WinForge Studio");
                        command.Value("CommandLine", Runner + (o.ShowProgress ? "" : " -WindowStyle Minimized") + ScriptArg);
                        command.Value("RequiresUserInput", o.ShowProgress ? "true" : "false");
                    }, add);
            });
        }

        bool shellSetup = screens || account || queue;
        if (regional || shellSetup)
            document.Group("settings", pass =>
            {
                Region(pass, false);
                if (shellSetup) Component(pass, "Shell-Setup", CheckShell);
            }, ("pass", "oobeSystem"));
        document.End();
    }
}
