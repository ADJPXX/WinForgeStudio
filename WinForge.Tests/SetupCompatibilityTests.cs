using System.Text.Json;
using System.Xml.Linq;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.Tests;

public sealed class SetupCompatibilityTests
{
    private static readonly XNamespace U = "urn:schemas-microsoft-com:unattend";
    private static readonly Edition Pro = new(6, "Pro", "10.0.26100.3915", "x64", 123)
        { Languages = "en-US;pt-BR", EditionId = "Professional" };
    private static readonly Edition Setup = Pro with { Index = 3, Name = "Windows Setup", WimBootable = true };
    private static readonly Edition Pe = Setup with { Index = 1, Name = "Windows PE", WimBootable = false };
    private const string Detail = "Index: 3\nName: Setup\nSize: 123\nArchitecture: x64\nVersion: 10.0.26100\n";

    [Fact]
    public void PreviewDescribesActualExportOrderAndTheIndexConsumedByWindowsSetup()
    {
        var editions = new[] { Pro with { Index = 1, Name = "Home" }, Pro, Pro with { Index = 8, Name = "Education" } };
        var output = StudioSession.Order(editions, 6, [8, 1, 6, 8])
            .Select(i => editions.Single(e => e.Index == i)).ToArray();
        var scope = StudioSession.EditionScope(output, true, true);
        Assert.Contains("índice 1 • Pro (origem #6)", scope);
        Assert.Contains("#2 Education (origem #8), #3 Home (origem #1)", scope);
        foreach (string shared in new[] { "boot.wim", "autounattend.xml", "$OEM$" })
            Assert.Contains(shared, scope);
        var xml = XDocument.Parse(Provision.Xml(new SetupOptions
            { Partition = true, ConfirmErase = "APAGAR 1", DiskNumber = "1" }, "x64", false, preview: false));
        var image = Assert.Single(xml.Descendants(U + "InstallFrom").Elements(U + "MetaData"));
        string index = image.Element(U + "Value")!.Value;
        Assert.Equal("1", index);
        Assert.Contains($"{image.Element(U + "Key")!.Value} = {index}", scope);
        Assert.DoesNotContain("/IMAGE/INDEX", StudioSession.EditionScope(output, true, false));
        Assert.DoesNotContain("$OEM$", StudioSession.EditionScope(output, false, false));
        Assert.Empty(StudioSession.EditionScope([Pro], true, true));
    }

    [Fact]
    public void DetailNormalizesLanguagesWithoutInferringTheBootIndexFromDism()
    {
        var image = DismFormat.Detail(Detail + """
            Edition : WindowsPE
            WIM Bootable : Yes
            ServicePack Build : 3915
            Languages :
               pt-BR (Default)
               en-US
               PT-br

            The operation completed successfully.
            """);
        Assert.Equal("en-US;pt-BR", image.Languages);
        Assert.Equal("WindowsPE", image.EditionId);
        Assert.Equal("10.0.26100.3915", image.Version);
        Assert.Null(image.WimBootable);
        var install = DismFormat.Detail(Detail + "Languages: pt-BR (default)\nWIM Bootable: No");
        Assert.Null(install.WimBootable);
        Assert.Equal("pt-BR", install.Languages);
        var unknown = DismFormat.Detail(Detail + "WIM Bootable: unknown\nLanguages: en-US\ntruncated list...");
        Assert.Null(unknown.WimBootable);
        Assert.Empty(unknown.Languages);
    }

    [Theory]
    [InlineData("Languages: en-US\nLanguages: pt-BR")]
    [InlineData("WIM Bootable: No\nWIM Bootable: Yes")]
    [InlineData("Edition: Core\nEdition: Professional")]
    public void AmbiguousDetailCannotAuthorizeSetup(string fields) =>
        Assert.Throws<InvalidDataException>(() => DismFormat.Detail(Detail + fields));

    [Fact]
    public void ChecksOnlyDisplayLanguageAgainstPeAndEveryRetainedEdition()
    {
        var profile = new StudioProfile { Setup = new() { Language = "PT-br", Locale = "fr-FR", Keyboard = "0416:00010416" } };
        var home = Pro with { Index = 1, Name = "Home", Languages = "pt-PT" };
        Assert.Empty(SetupCompatibility.Validate(profile, [Pro], [Pe, Setup], 3, false));
        var installError = Assert.Throws<InvalidDataException>(() =>
            SetupCompatibility.Validate(profile, [Pro, home], [Setup], 3, false));
        Assert.Contains("Home", installError.Message);
        var peError = Assert.Throws<InvalidDataException>(() =>
            SetupCompatibility.Validate(profile, [Pro], [Setup with { Languages = "en-US" }], 3, false));
        Assert.Contains("Windows PE", peError.Message);
        var warnings = SetupCompatibility.Validate(profile, [Pro with { Languages = "" }], [], 0, false);
        Assert.Contains(warnings, w => w.Contains("Windows PE"));
        Assert.Contains(warnings, w => w.Contains("Windows instalado"));
    }

    [Fact]
    public void RealSetupWithTwoNegativeDismFlagsUsesTheContainerBootIndex()
    {
        var dism = Enumerable.Range(1, 2).Select(index => DismFormat.Detail(
            $"Index : {index}\nName : Microsoft Windows {(index == 1 ? "PE" : "Setup")} (amd64)\n" +
            "Size : 2,563,209,487 bytes\nWIM Bootable : No\nArchitecture : x64\nVersion : 10.0.26100\n" +
            "ServicePack Build : 9457\nEdition : WindowsPE\nLanguages :\n    pt-BR (Default)\n")).ToArray();
        string path = Path.GetTempFileName();
        try
        {
            var bytes = new byte[1024];
            "MSWIM\0\0\0"u8.CopyTo(bytes);
            bytes[8] = 208;
            bytes[40] = bytes[42] = 1;
            bytes[44] = 2;
            bytes[96] = 75;
            bytes[103] = 6;
            bytes[104] = 208;
            bytes[120] = 2;
            File.WriteAllBytes(path, bytes);
            var result = BootImage.Identify(path, dism);
            var plan = new StudioProfile { Setup = new() { BypassTPMCheck = true } };
            Assert.False(result[0].WimBootable);
            Assert.True(result[1].WimBootable);
            Assert.NotEmpty(SetupCompatibility.Validate(plan, [Pro], result, 2, false));
            Assert.Throws<InvalidDataException>(() => SetupCompatibility.Validate(plan, [Pro], result, 1, false));
            Assert.Throws<InvalidDataException>(() => BootImage.Identify(path, [dism[0], dism[0]]));
            BootImage.RequireIndex(path, 2, 2);
            bytes[120] = 1;
            File.WriteAllBytes(path, bytes);
            Assert.True(BootImage.Identify(path, dism)[0].WimBootable);
            Assert.Throws<InvalidDataException>(() => BootImage.RequireIndex(path, 2, 2));
            Assert.Throws<InvalidDataException>(() => BootImage.Parse(bytes, bytes.Length, 1));
            bytes[120] = 0;
            Assert.Throws<InvalidDataException>(() => BootImage.Parse(bytes, bytes.Length, 2));
            bytes[120] = 3;
            Assert.Throws<InvalidDataException>(() => BootImage.Parse(bytes, bytes.Length, 2));
            bytes[120] = 2;
            bytes[111] = 255;
            Assert.Throws<InvalidDataException>(() => BootImage.Parse(bytes, bytes.Length, 2));
            Assert.Throws<InvalidDataException>(() => BootImage.Parse(bytes[..100], bytes.Length, 2));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void BootWritesRequireTheSelectedIndexAndRespectTheBootMarker()
    {
        var driver = new StudioProfile { Drivers = [new(@"D:\INF", true, false)] };
        var lab = new StudioProfile { Setup = new() { BypassTPMCheck = true } };
        Assert.Throws<InvalidDataException>(() => SetupCompatibility.Validate(driver, [Pro], [], 0, false));
        Assert.Throws<InvalidDataException>(() => SetupCompatibility.Validate(lab, [Pro], [Setup], 2, false));
        Assert.Throws<InvalidDataException>(() => SetupCompatibility.Validate(lab, [Pro], [Pe, Setup], 1, false));
        Assert.Throws<InvalidDataException>(() => SetupCompatibility.Validate(driver, [Pro], [Pe], 1, false));
        Assert.Throws<InvalidDataException>(() =>
            SetupCompatibility.Validate(lab, [Pro], [Pe with { WimBootable = true }, Setup], 3, false));
        Assert.Empty(SetupCompatibility.Validate(driver, [Pro], [Pe, Setup], 3, false));
        Assert.Contains(SetupCompatibility.Validate(driver, [Pro], [Setup with { WimBootable = null }], 3, false),
            w => w.Contains("índice de inicialização"));
        Assert.Contains(SetupCompatibility.Validate(lab, [Pro], [Setup], 3, false), w => w.Contains("LabConfig"));
    }

    [Fact]
    public void SharedAnswerUsesNormalizedArchitectureAndDoesNotAssumeAnIndexNumber()
    {
        var eula = new StudioProfile { Setup = new() { AcceptEula = true } };
        var arm = Pro with { Index = 4, Architecture = "arm64" };
        Assert.Empty(SetupCompatibility.Validate(new(), [Pro, arm], [], 0, false));
        Assert.Empty(SetupCompatibility.Validate(eula, [Pro], [Setup with { Architecture = "9" }], 0, false));
        Assert.Throws<InvalidDataException>(() =>
            SetupCompatibility.Validate(eula, [Pro], [Setup with { Architecture = "arm64" }], 3, false));
        Assert.Throws<InvalidDataException>(() => SetupCompatibility.Validate(eula, [Pro, arm], [Setup], 3, false));
        Assert.Throws<InvalidDataException>(() => SetupCompatibility.Validate(new(), [Pro, arm], [], 0, true));
    }

    [Theory]
    [InlineData("10.0.26100.3915", "por revisão")]
    [InlineData("10.0.26200.5516", "restrições")]
    [InlineData("10.0.26300.9457", "builds anteriores")]
    [InlineData("desconhecida", "identificar a build")]
    public void OobeWarningsIdentifyBuildWithoutCredentials(string version, string guidance)
    {
        var profile = new StudioProfile { Setup = new() { UserName = "Teste", Password = "Segredo&1", BypassNRO = true } };
        var warning = Assert.Single(SetupCompatibility.Validate(profile, [Pro with { Version = version }], [], 0, false));
        Assert.Contains(version, warning);
        Assert.Contains("conta local e BypassNRO", warning);
        Assert.Contains("ignorar BypassNRO", warning);
        Assert.Contains("com e sem rede", warning);
        Assert.Contains(guidance, warning);
        Assert.DoesNotContain("Segredo", warning);
        string preview = StudioSession.AutomationPreview(profile, "x64");
        Assert.Contains("texto claro", preview);
        Assert.DoesNotContain("Segredo", preview);
    }

    [Theory]
    [InlineData("0000:00010416")]
    [InlineData("0416:FFFFFFFF")]
    [InlineData("FFFF:00010416")]
    [InlineData("0416:00010416;0409:00000409")]
    public void InvalidKeyboardIdentifiersCannotReachTheMedia(string keyboard)
    {
        var profile = new StudioProfile { Setup = new() { Keyboard = keyboard } };
        Assert.Throws<ArgumentException>(() => Provision.Xml(profile.Setup, "x64", false, preview: false));
        Assert.Throws<ArgumentException>(() => SetupCompatibility.Validate(profile, [Pro], [Setup], 3, false));
    }

    [Fact]
    public void IndependentKeyboardAndDisplayLanguagesArePreservedAcrossBothPasses()
    {
        var options = new SetupOptions { Keyboard = "0416:00010416", Language = "en-US", Locale = "pt-BR" };
        var root = Provision.BuildAnswer(options, "9", false, preview: false);
        Assert.Equal(2, root.Descendants(U + "InputLocale").Count(node => node.Value == options.Keyboard));
        Assert.All(root.Descendants(U + "component"), c => Assert.Equal("amd64", c.Attribute("processorArchitecture")?.Value));
        options.Locale = "regiao-imaginaria";
        Assert.Throws<ArgumentException>(() => Provision.Xml(options, "x64", false, preview: false));
    }

    [Fact]
    public void OmittingPasswordRequiresFreshConsentAndWarnsAboutAccess()
    {
        var setup = new SetupOptions { UserName = "Teste", OmitLocalPassword = true };
        var xml = XDocument.Parse(Provision.Xml(setup, "x64", false, preview: false));
        Assert.Single(xml.Descendants(U + "LocalAccount"));
        Assert.Empty(xml.Descendants(U + "Password"));
        Assert.Empty(xml.Descendants(U + "AutoLogon"));
        var warnings = SetupCompatibility.Validate(new() { Setup = setup }, [Pro], [], 0, false);
        Assert.Contains(warnings, w => w.Contains("acesso local") && w.Contains("política"));
        string saved = JsonSerializer.Serialize(setup);
        Assert.DoesNotContain(nameof(setup.OmitLocalPassword), saved);
        var loaded = JsonSerializer.Deserialize<SetupOptions>(saved)!;
        Assert.Throws<ArgumentException>(() => Provision.Xml(loaded, "x64", false, preview: false));
    }

    [Theory]
    [InlineData("", "", false)]
    [InlineData("Teste", "", true)]
    [InlineData("Teste", " ", false)]
    [InlineData("Teste", "credencial", false)]
    public void PasswordOmissionRejectsConflictingSettings(string name, string password, bool autoLogon)
    {
        var setup = new SetupOptions { UserName = name, Password = password, OmitLocalPassword = true, AutoLogon = autoLogon };
        Assert.Throws<ArgumentException>(() => Provision.Xml(setup, "x64", false, preview: false));
    }

    [Fact]
    public void CredentialsRemainTextAndLabConfigWritesOnlyTheRequestedFlag()
    {
        var setup = new SetupOptions { UserName = "Teste", Password = "</Value><Extra/>&]]>\"'ç", BypassRAMCheck = true };
        Assert.DoesNotContain("Extra", Provision.Xml(setup, "x64", false));
        var xml = XDocument.Parse(Provision.Xml(setup, "x64", false, preview: false));
        var value = Assert.Single(xml.Descendants(U + "Password")).Element(U + "Value")!;
        Assert.False(value.HasElements);
        Assert.Equal(setup.Password, value.Value);
        var edit = Assert.Single(Provision.BootEdits(setup));
        Assert.Equal(Hive.System, edit.Hive);
        Assert.Equal("BypassRAMCheck", edit.Name);
        Assert.Empty(Provision.InstallEdits(setup));
        Assert.Contains(edit.Name, Assert.Single(xml.Descendants(U + "Path")).Value);
    }
}
