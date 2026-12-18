using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.Tests;

public sealed class ProvisionTests
{
    private static readonly XNamespace U = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    [Fact]
    public void EmptyProjectKeepsInteractiveSetup()
    {
        Assert.Empty(Provision.Xml(new(), "x64", false, false));
        Assert.Empty(Provision.BootEdits(new()));
        Assert.Empty(Provision.InstallEdits(new()));
    }

    [Theory]
    [InlineData("x64", "amd64")]
    [InlineData("AMD64", "amd64")]
    [InlineData("arm64", "arm64")]
    [InlineData("x86", "x86")]
    public void AnswerFileContainsOnlyRequestedSettings(string arch, string expected)
    {
        var options = new SetupOptions { Language = "pt-BR", Locale = "pt-BR", Keyboard = "0416:00010416",
            TimeZone = "E. South America Standard Time", HidePrivacy = true, ComputerName = "OFICINA-1" };
        var xml = XDocument.Parse(Provision.Xml(options, arch, false, false));
        Assert.Equal(U + "unattend", xml.Root!.Name);
        Assert.Equal(new[] { "windowsPE", "specialize", "oobeSystem" }, xml.Descendants(U + "settings").Select(e => (string?)e.Attribute("pass")));
        Assert.All(xml.Descendants(U + "component"), c =>
        {
            Assert.Equal(expected, c.Attribute("processorArchitecture")!.Value);
            Assert.True(c.HasElements);
        });
        Assert.Equal("pt-BR", xml.Descendants(U + "SetupUILanguage").Single().Element(U + "UILanguage")!.Value);
        Assert.Equal(2, xml.Descendants(U + "InputLocale").Count(e => e.Value == options.Keyboard));
        Assert.Equal("OFICINA-1", xml.Descendants(U + "ComputerName").Single().Value);
        Assert.Equal("3", xml.Descendants(U + "ProtectYourPC").Single().Value);
        Assert.Empty(xml.Descendants(U + "AcceptEula"));
        Assert.Empty(xml.Descendants(U + "WillWipeDisk"));
        Assert.Empty(xml.Descendants(U + "UserAccounts"));
        Assert.Empty(xml.Descendants(U + "FirstLogonCommands"));
        Assert.Equal("DisablePrivacyExperience", Assert.Single(Provision.InstallEdits(options)).Name);
    }

    [Fact]
    public void PreviewAndProfilesNeverRevealThePasswordOrRetainDiskConsent()
    {
        var settings = new SetupOptions { UserName = "Maria", Password = "Chave><&\"9", AutoLogon = true, ConfirmErase = "APAGAR 2" };
        string profile = JsonSerializer.Serialize(settings);
        Assert.DoesNotContain("Chave", profile);
        Assert.DoesNotContain("APAGAR", profile);
        var restored = JsonSerializer.Deserialize<SetupOptions>(profile)!;
        Assert.Empty(restored.Password);
        Assert.Empty(restored.ConfirmErase);
        Assert.Throws<ArgumentException>(() => Provision.Xml(restored, "x64", true, false));
        string preview = Provision.Xml(settings, "x64", true);
        Assert.DoesNotContain("Chave", preview);
        var document = XDocument.Parse(Provision.Xml(settings, "x64", true, false));
        Assert.Equal(2, document.Descendants(U + "Password").Count());
        Assert.All(document.Descendants(U + "Password"), el => Assert.Equal(settings.Password, el.Element(U + "Value")!.Value));
        Assert.Equal("Administrators", document.Descendants(U + "Group").Single().Value);
        Assert.Equal("1", document.Descendants(U + "LogonCount").Single().Value);
        Assert.Contains(document.Descendants(U + "CommandLine"), c => c.Value.Contains("AutoLogonCount"));
        Assert.Contains(document.Descendants(U + "CommandLine"), c => c.Value.Contains("WinForge.ps1"));
    }

    [Theory]
    [InlineData("0", "")]
    [InlineData("0", "APAGAR 1")]
    [InlineData("00", "APAGAR 00")]
    [InlineData("-1", "APAGAR -1")]
    [InlineData("256", "APAGAR 256")]
    public void DiskRequiresExplicitMatchingConfirmation(string id, string confirmation)
    {
        var settings = new SetupOptions { Partition = true, DiskNumber = id, ConfirmErase = confirmation };
        Assert.DoesNotContain("WillWipeDisk", Provision.Xml(settings, "x64", false));
        Assert.Throws<ArgumentException>(() => Provision.Xml(settings, "x64", false, false));
    }

    [Fact]
    public void ConfirmedUefiTargetsOnlyOneDiskAndTheFirstExportedIndex()
    {
        var settings = new SetupOptions { Partition = true, DiskNumber = "2", ConfirmErase = "APAGAR 2" };
        var document = XDocument.Parse(Provision.Xml(settings, "x64", false, false));
        Assert.Equal("true", document.Descendants(U + "WillWipeDisk").Single().Value);
        Assert.Equal(new[] { "2", "2" }, document.Descendants(U + "DiskID").Select(e => e.Value));
        Assert.Equal(new[] { "EFI", "MSR", "Primary" }, document.Descendants(U + "Type").Select(e => e.Value));
        Assert.Equal(new[] { "300", "16" }, document.Descendants(U + "Size").Select(e => e.Value));
        Assert.Equal("3", document.Descendants(U + "InstallTo").Single().Element(U + "PartitionID")!.Value);
        Assert.Equal("1", document.Descendants(U + "MetaData").Single().Element(U + "Value")!.Value);
        Assert.All(document.Descendants(U + "CreatePartition"), c => Assert.Equal("add", c.Attribute(Wcm + "action")!.Value));
    }

    [Fact]
    public void HardwareFlagsMirrorBootEditsAndKeepOobeSeparate()
    {
        var settings = new SetupOptions { BypassTPMCheck = true, BypassCPUCheck = true, BypassRAMCheck = true,
            BypassSecureBootCheck = true, BypassNRO = true, HideOnlineAccount = true, HideNetwork = true, AcceptEula = true };
        var boot = Provision.BootEdits(settings);
        Assert.Equal(4, boot.Length);
        var xml = XDocument.Parse(Provision.Xml(settings, "x64", false, false));
        var pe = xml.Descendants(U + "settings").Single(e => e.Attribute("pass")!.Value == "windowsPE");
        Assert.All(boot, e =>
        {
            Assert.Equal(Hive.System, e.Hive);
            Assert.Equal(@"Setup\LabConfig", e.Key);
            Assert.Equal(1, e.Value);
            Assert.Contains(pe.Descendants(U + "Path"), path => path.Value.Contains("/v " + e.Name + " /t REG_DWORD /d 1 /f"));
        });
        Assert.Equal("BypassNRO", Assert.Single(Provision.InstallEdits(settings)).Name);
        Assert.DoesNotContain("BypassNRO", pe.ToString());
        foreach (string name in new[] { "HideOnlineAccountScreens", "HideWirelessSetupInOOBE", "AcceptEula", "HideEULAPage" })
            Assert.Equal("true", xml.Descendants(U + name).Single().Value);
    }

    [Fact]
    public void EveryOptionAndCatalogItemHasHelpAndTrustedOrigin()
    {
        var options = typeof(SetupOptions).GetProperties().Select(p => p.Name).Order();
        Assert.Equal(options, Provision.Options.Keys.Order());
        Assert.All(Provision.Options.Values.Concat(Provision.Catalog.Select(c => c.Help)), help =>
        {
            foreach (var value in new[] { help.Title, help.Category, help.Risks, help.Benefits, help.Description, help.Technical })
                Assert.False(string.IsNullOrWhiteSpace(value));
        });
        Assert.True(Provision.Catalog.Count >= 9);
        Assert.All(Provision.Catalog, app =>
        {
            Provision.Validate(new(), [app], []);
            if (app.Source.StartsWith("https://", StringComparison.Ordinal)) Assert.Matches("^[A-F0-9]{64}$", app.Sha256);
            else Assert.StartsWith("winget:", app.Source);
        });
    }

    [Theory]
    [InlineData("/S & echo 1")]
    [InlineData("/silent\npause")]
    [InlineData("/S > arquivo")]
    [InlineData("%X%")]
    [InlineData("/log \"abc")]
    public void ShellOperatorsAreNotInstallerFlags(string bad)
    {
        var app = Provision.Catalog[0] with { Arguments = bad };
        Assert.Throws<ArgumentException>(() => Provision.Validate(new(), [app], []));
    }

    [Fact]
    public void RejectsUnknownDownloadsAndCommands()
    {
        var unknown = Provision.Catalog[0] with { Source = "https://example.invalid/falso.exe" };
        Assert.Throws<ArgumentException>(() => Provision.Validate(new(), [unknown], []));
        Assert.Throws<ArgumentException>(() => Provision.Validate(new(), [], ["powercfg.exe /?"]));
        Assert.Throws<ArgumentException>(() => Provision.Validate(new() { ShowProgress = true, SetupComplete = true }, [], []));
        Assert.Throws<ArgumentException>(() => Provision.Validate(new() { UserName = "CON", Password = "test" }, [], []));
        Assert.Throws<ArgumentException>(() => Provision.Validate(new() { ComputerName = "ABC/XYZ" }, [], []));
        Assert.Throws<ArgumentException>(() => Provision.Validate(new() { Language = "<test>" }, [], []));
        Assert.Throws<ArgumentException>(() => Provision.Xml(new(), "qualquer", true));
    }

    [Theory]
    [InlineData("Pacote.msi", "", "/qn")]
    [InlineData("Setup.exe", "Nullsoft", "/S")]
    [InlineData("Setup.exe", "Inno Setup", "/VERYSILENT")]
    [InlineData("Setup.exe", ".wixburn", "/install /quiet")]
    [InlineData("Setup.exe", "?", "")]
    public void DetectsSilentFlagsWithoutStartingAnything(string name, string header, string prefix)
    {
        var flags = Provision.Suggest(name, Encoding.ASCII.GetBytes(header));
        if (prefix.Length == 0) Assert.Empty(flags);
        else Assert.StartsWith(prefix, flags);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LocalQueueIsStagedInOrderWithNoExecution(bool complete)
    {
        using var temp = new MediaTree();
        var first = await temp.Create("Um & Dois.msi");
        var second = await temp.Create("Instalar.ps1");
        var settings = new SetupOptions { SetupComplete = complete, ShowProgress = !complete };
        await Provision.WriteAsync(temp.Root, settings, "x64", [first, second], [Catalog.PerformanceCommand], new Progress<string>(), default);
        Assert.True(File.Exists(Path.Combine(temp.Root, @"sources\$OEM$\$1\Setup\Apps\001.msi")));
        Assert.True(File.Exists(Path.Combine(temp.Root, @"sources\$OEM$\$1\Setup\Apps\002.ps1")));
        string scripts = Path.Combine(temp.Root, @"sources\$OEM$\$$\Setup\Scripts");
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(scripts, "WinForge.json")));
        var jobs = json.RootElement.GetProperty("Jobs");
        Assert.Equal(4, jobs.GetArrayLength());
        Assert.Equal("power", jobs[0].GetProperty("Kind").GetString());
        Assert.Equal("power", jobs[1].GetProperty("Kind").GetString());
        Assert.Equal(first.Name, jobs[2].GetProperty("Name").GetString());
        Assert.Equal(second.Sha256, jobs[3].GetProperty("Sha256").GetString());
        var script = await File.ReadAllTextAsync(Path.Combine(scripts, "WinForge.ps1"));
        Assert.DoesNotContain(first.Name, script);
        Assert.Contains("Get-FileHash", script);
        Assert.Equal(complete, File.Exists(Path.Combine(scripts, "SetupComplete.cmd")));
        Assert.Equal(!complete, File.Exists(Path.Combine(temp.Root, "autounattend.xml")));
    }

    [Fact]
    public async Task LocalNamesAndQuotedInstallerPathsRetainSpaces()
    {
        using var temp = new MediaTree();
        const string args = @"/qn INSTALLDIR=""C:\Program Files (x86)\Meu Programa""";
        var app = await temp.Create("setup.msi");
        var batch = await temp.Create("setup.bat");
        var settings = new SetupOptions { UserName = "João Silva", Password = "P@ssword!" };
        Provision.Validate(settings, [app with { Arguments = args }], []);
        Assert.Throws<ArgumentException>(() => Provision.Validate(settings, [batch with { Arguments = args }], []));
        var file = XDocument.Parse(Provision.Xml(settings, "x64", true, false));
        Assert.Equal("João Silva", file.Descendants(U + "LocalAccount").Single().Element(U + "Name")!.Value);
    }

    [Fact]
    public async Task MsixNeedsFirstLogonAndExternalChangesAreDetected()
    {
        using var temp = new MediaTree();
        var msix = await temp.Create("Local.msix");
        Assert.Throws<ArgumentException>(() => Provision.Validate(new() { SetupComplete = true }, [msix], []));
        await File.AppendAllTextAsync(msix.Source, "mudou");
        await Assert.ThrowsAsync<InvalidDataException>(() => Provision.WriteAsync(temp.Root, new(), "x64", [msix], [], new Progress<string>(), default));
        Assert.False(File.Exists(Path.Combine(temp.Root, "autounattend.xml")));
    }

    [Fact]
    public async Task DoesNotOverwriteAnswerFilesOrUseNetworkWhenCancelled()
    {
        using var temp = new MediaTree();
        var answer = Path.Combine(temp.Root, "autounattend.xml");
        await File.WriteAllTextAsync(answer, "original");
        await Assert.ThrowsAsync<IOException>(() => Provision.WriteAsync(temp.Root, new(), "x64", [], [], new Progress<string>(), default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Provision.WriteAsync(temp.Root, new(), "x64", Provision.Catalog, [],
            new Progress<string>(), new CancellationToken(true)));
        Assert.Equal("original", await File.ReadAllTextAsync(answer));
    }

    private sealed class MediaTree : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("WinForgeTests-").FullName;
        public MediaTree() => Directory.CreateDirectory(Path.Combine(Root, "sources"));
        public async Task<Software> Create(string name)
        {
            string path = Path.Combine(Root, name);
            await File.WriteAllTextAsync(path, "arquivo inerte para teste");
            return await Provision.LocalAsync(path, default);
        }
        public void Dispose() => Directory.Delete(Root, true);
    }
}
