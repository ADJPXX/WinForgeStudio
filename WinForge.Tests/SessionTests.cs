using System.Text.Json;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.Tests;

public sealed class SessionTests
{
    [Theory]
    [InlineData(Hive.Software, @"Windows\System32\config\SOFTWARE")]
    [InlineData(Hive.System, @"Windows\System32\config\SYSTEM")]
    [InlineData(Hive.Default, @"Windows\System32\config\DEFAULT")]
    [InlineData(Hive.User, @"Users\Default\NTUSER.DAT")]
    public void LoadAndUnloadOnlyUseTheSamePrivateHive(Hive hive, string expected)
    {
        const string id = "f25e417ee47d4315953a4186ca37814d";
        const string root = @"HKLM\WinForge_" + id;
        string path = Path.Combine(@"C:\Ambiente de teste & ISO", expected);
        Assert.Equal(expected, OfflineRegistry.HiveFile(hive));
        Assert.Equal(new[] { "load", root, path }, OfflineRegistry.LoadArgs(id, path));
        Assert.Equal(new[] { "unload", root }, OfflineRegistry.UnloadArgs(id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("HKLM\\SOFTWARE")]
    [InlineData("f25e417ee47d4315953a4186ca37814d /f")]
    [InlineData("f25e417ee47d4315953a4186ca37814d\n")]
    [InlineData("z25e417ee47d4315953a4186ca37814d")]
    public void InvalidHiveIdentifierIsNeverForwardedToRegExe(string token)
    {
        Assert.Throws<ArgumentException>(() => OfflineRegistry.LoadArgs(token, @"D:\file"));
        Assert.Throws<ArgumentException>(() => OfflineRegistry.UnloadArgs(token));
    }

    [Fact]
    public void AllCatalogAndSetupEditsResolveToRelativeKeysOfOfflineHives()
    {
        var settings = new SetupOptions
        {
            BypassTPMCheck = true, BypassRAMCheck = true, BypassSecureBootCheck = true,
            BypassCPUCheck = true, BypassNRO = true, HidePrivacy = true
        };
        var edits = Catalog.Tweaks.SelectMany(t => t.Edits)
            .Concat(Provision.BootEdits(settings)).Concat(Provision.InstallEdits(settings)).ToArray();
        Assert.NotEmpty(edits);
        foreach (var edit in edits)
        {
            string key = OfflineRegistry.ResolveKey(edit, 7);
            Assert.False(Path.IsPathRooted(key));
            Assert.False(Path.IsPathRooted(OfflineRegistry.HiveFile(edit.Hive)));
            Assert.DoesNotContain("HKEY_", key);
            Assert.DoesNotContain("CurrentControlSet", key);
            Assert.True(edit.Value is int or string);
            if (edit.Hive == Hive.System && edit.Key.StartsWith(@"CurrentControlSet\", StringComparison.OrdinalIgnoreCase))
                Assert.Equal(@"ControlSet007\" + edit.Key[@"CurrentControlSet\".Length..], key);
            else Assert.Equal(edit.Key, key);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1000)]
    public void MissingControlSetNeverSilentlyDefaultsTo001(int set)
    {
        var edit = new Edit(Hive.System, @"currentcontrolset\Services\Spooler", "Start", 2);
        Assert.Throws<InvalidDataException>(() => OfflineRegistry.ResolveKey(edit, set));
        Assert.Equal(@"ControlSet012\Services\Spooler", OfflineRegistry.ResolveKey(edit, 12));
        Assert.Equal(@"Setup\LabConfig", OfflineRegistry.ResolveKey(edit with { Key = @"Setup\LabConfig" }, set));
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"..\Windows")]
    [InlineData(@"Path\..\Other")]
    [InlineData(@"C:\Path")]
    [InlineData(@"A\\B")]
    [InlineData(@"A/B")]
    [InlineData("Child\nOther")]
    public void MalformedRegistryKeysAreRejected(string key)
    {
        Assert.Throws<InvalidDataException>(() => OfflineRegistry.ResolveKey(new(Hive.User, key, "Value", 1), 1));
    }

    [Fact]
    public void UnsupportedRegistryDataAndNamesAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => OfflineRegistry.ResolveKey(new(Hive.Software, "Demo", "A", 12L), 1));
        Assert.Throws<InvalidDataException>(() => OfflineRegistry.ResolveKey(new(Hive.User, "Demo", "A\0B", "text"), 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => OfflineRegistry.HiveFile((Hive)999));
        Assert.Throws<InvalidDataException>(() => OfflineRegistry.VerifiedPath(@"D:\Offline", "..\\target"));
    }

    [Fact]
    public void PresetsCanRoundTripThroughUserProfilesWithoutMutatingCatalog()
    {
        foreach (var preset in Catalog.Presets)
        {
            var expected = preset.Ids.Select(id => Catalog.Tweaks.Single(item => item.Id == id)).ToArray();
            var profile = new StudioProfile
            {
                Tweaks = expected.ToDictionary(item => item.Id, item => item.Service is null ? 0 : 4)
            };
            var restored = StudioProfile.Load(profile.Save());
            Assert.Equal(preset.Ids, restored.Resolve().Select(item => item.Id));
            Assert.Equal(profile.Save(), restored.Save());
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void UserProfileOverwritesOnlySelectedServiceMode(int mode)
    {
        var service = Catalog.Tweaks.First(t => t.Service is not null);
        var original = Assert.Single(service.Edits);
        var profile = new StudioProfile { Tweaks = { [service.Id] = mode } };
        var restored = Assert.Single(StudioProfile.Load(profile.Save()).Resolve());
        Assert.Equal(original with { Value = mode }, Assert.Single(restored.Edits));
        Assert.Contains($"REG_DWORD {mode}", restored.Help.Technical);
        Assert.Same(original, Assert.Single(service.Edits));
    }

    [Fact]
    public async Task CompleteProfileKeepsQueueOrderAndSettingsButForgetsSecretsAndConsent()
    {
        var profile = new StudioProfile
        {
            Setup = new()
            {
                Partition = true, DiskNumber = "3", ConfirmErase = "APAGAR 3", UserName = "Operador",
                Password = "NUNCA_EXPORTAR_412", AutoLogon = true, Language = "pt-BR"
            },
            Components = [new("Feature", "NetFx3", true)],
            Drivers = [new(@"D:\Wi-Fi", true, true), new(@"D:\Vídeo", false, true)],
            Updates = [@"D:\Atualização.msu", @"D:\Pacote.cab"],
            FeatureSource = @"D:\sources\sxs", NoPrompt = true, Esd = true,
            Apps = Provision.Catalog.Take(3).Reverse().Select(a => new AppReference(a.Source, a.Sha256, a.Arguments)).ToList()
        };
        string json = profile.Save();
        Assert.DoesNotContain("Password", json);
        Assert.DoesNotContain("NUNCA_EXPORTAR", json);
        Assert.DoesNotContain("ConfirmErase", json);
        Assert.DoesNotContain("APAGAR", json);
        var restored = StudioProfile.Load(json);
        Assert.Empty(restored.Setup.Password);
        Assert.Empty(restored.Setup.ConfirmErase);
        Assert.DoesNotContain("WinForge-Partition", Provision.Xml(restored.Setup, "x64", true));
        Assert.Throws<ArgumentException>(() => Provision.DiskPlan(restored.Setup));
        Assert.Equal(json, restored.Save());
        Assert.Equal(profile.Apps.Select(a => a.Source), (await restored.ResolveAppsAsync(default)).Select(a => a.Source));
        Assert.Throws<ArgumentException>(() => Provision.Xml(restored.Setup, "x64", true, false));
        restored.Setup.ConfirmErase = "APAGAR 3";
        Assert.Throws<ArgumentException>(() => Provision.Xml(restored.Setup, "x64", true, false));
        restored.Setup.Password = "Novo-123";
        var answer = Provision.Xml(restored.Setup, "x64", true, false);
        Assert.Contains("WinForge-Partition.cmd", answer);
        Assert.Contains("<DiskID>3</DiskID>", answer);
        Assert.StartsWith("select disk 3", Provision.DiskPlan(restored.Setup));
    }

    [Fact]
    public void InjectingPrivateFieldsIntoJsonCannotAuthorizeDiskErasure()
    {
        const string json = """
            {"Setup":{"Password":"forged","Partition":true,"DiskNumber":"0","ConfirmErase":"APAGAR 0"}}
            """;
        var settings = StudioProfile.Load(json).Setup;
        Assert.Empty(settings.Password);
        Assert.Empty(settings.ConfirmErase);
        Assert.Throws<ArgumentException>(() => Provision.Xml(settings, "x64", false, false));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"Version":42}""")]
    [InlineData("""{"Setup":null}""")]
    [InlineData("""{"Setup":{"Locale":null}}""")]
    [InlineData("""{"Tweaks":{"unknown-setting":0}}""")]
    [InlineData("""{"Tweaks":{"onedrive":4}}""")]
    [InlineData("""{"Tweaks":{"service-spooler":1}}""")]
    [InlineData("""{"Components":[{"Kind":"Online","Name":"Fake","Enable":false}]}""")]
    [InlineData("""{"Components":[null]}""")]
    [InlineData("""{"Drivers":[{"Path":"C:\\test","Boot":false,"Install":false}]}""")]
    [InlineData("""{"Drivers":[{"Path":"\\\\server\\test","Boot":true,"Install":true}]}""")]
    [InlineData("""{"Updates":["C:\\test.exe"]}""")]
    [InlineData("""{"Updates":["relative.cab"]}""")]
    [InlineData("""{"Updates":["D:\\data:stream.cab"]}""")]
    [InlineData("""{"FeatureSource":"\\\\server\\sources"}""")]
    public void InvalidProfileShapesAndValuesAreRejected(string json) =>
        Assert.Throws<InvalidDataException>(() => StudioProfile.Load(json));

    [Fact]
    public void UnknownProfileMembersAndExcessiveInputsAreRejected()
    {
        Assert.Throws<JsonException>(() => StudioProfile.Load("""{"Command":"external.exe"}"""));
        Assert.Throws<InvalidDataException>(() => StudioProfile.Load(new string(' ', 4_000_001)));
        var oversized = new StudioProfile { Apps = Enumerable.Repeat(new AppReference("Demo", "", ""), 251).ToList() };
        Assert.Throws<InvalidDataException>(() => oversized.Save());
    }

    [Theory]
    [InlineData("https://example.invalid/app.exe")]
    [InlineData("winget:Unknown.Publisher")]
    [InlineData(@"\\server\share\app.exe")]
    [InlineData(@"..\script.ps1")]
    public async Task ImportedApplicationCannotSupplyAnArbitraryNetworkSource(string path)
    {
        var profile = new StudioProfile { Apps = [new(path, "", "")] };
        await Assert.ThrowsAsync<InvalidDataException>(() => profile.ResolveAppsAsync(default));
    }

    [Fact]
    public void PrimaryEditionBecomesIndexOneAndRemainingOrderIsStable()
    {
        Edition[] editions =
        [
            new(1, "A", "10", "x64", 100), new(2, "B", "10", "x64", 110),
            new(3, "C", "10", "x64", 120)
        ];
        Assert.Equal(new[] { 3, 2, 1 }, StudioSession.Order(editions, 3, [2, 1, 3, 2]));
        Assert.Equal(new[] { 2 }, StudioSession.Order(editions, 2, []));
        Assert.Throws<InvalidDataException>(() => StudioSession.Order(editions, 0, [1]));
        Assert.Throws<InvalidDataException>(() => StudioSession.Order(editions, 1, [4]));
    }

    [Fact]
    public void InventoryMatchingRequiresExactIdentityStateAndAuthorization()
    {
        var feature = new Component("Feature", "Example", "Disabled", false, "");
        var app = new Component("Appx", "Editor_1.0.0.0_x64__abcde12345678", "Provisioned", false, "");
        var package = new Component("Package", "Example~abc", "Installed", false, "");
        var locked = new Component("Package", "Core~abc", "Installed", true, "");
        Component[] inventory = [feature, app, package, locked];
        Assert.Same(feature, StudioSession.Match(new("Feature", feature.Name, true), inventory, false));
        Assert.Same(app, StudioSession.Match(new("Appx", app.Name, false), inventory, false));
        Assert.Same(package, StudioSession.Match(new("Package", package.Name, false), inventory, true));
        Assert.Throws<InvalidDataException>(() => StudioSession.Match(new("Package", package.Name, false), inventory, false));
        Assert.Throws<InvalidDataException>(() => StudioSession.Match(new("Package", locked.Name, false), inventory, true));
        Assert.Throws<InvalidDataException>(() => StudioSession.Match(new("Feature", feature.Name, false), inventory, true));
        Assert.Throws<InvalidDataException>(() => StudioSession.Match(new("Package", feature.Name, false), inventory, true));
        Assert.Throws<InvalidDataException>(() => StudioSession.Match(new("Appx", "Editor_2.0.0.0_x64__abcde12345678", false), inventory, true));
        Assert.Throws<InvalidDataException>(() => StudioSession.Match(new("Appx", app.Name, true), inventory, true));
    }
}
