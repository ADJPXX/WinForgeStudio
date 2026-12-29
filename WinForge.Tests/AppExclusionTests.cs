using System.Text;
using System.Text.Json;
using WinForge.Core;
using WinForge.KnowledgeBase;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class AppExclusionTests
{
    private const string WhatsApp = "5319275A.WhatsAppDesktop_2.2521.1.0_neutral_~_cv1g1gvanyjgm";
    private const string Adobe = "AdobeSystemsIncorporated.AdobeCreativeCloudExpress_1.2.0.0_x64__ynb6jyjzte8ga";
    private const string LinkedIn = "7EE7776C.LinkedInforWindows_2.0.0.0_neutral_~_w1wdnht996qgy";

    [Theory]
    [InlineData("MicrosoftWindows.Client.CBS")]
    [InlineData("MicrosoftWindows.Client.Core")]
    public void ShellDependenciesCannotBecomeRemovalTargets(string name)
    {
        string fullName = name + "_1.0.0.0_x64__cw5n1h2txyewy";
        var item = Assert.Single(DismFormat.Components("Appx", "PackageName: " + fullName));
        Assert.True(DismCommands.Protected(item));
        Assert.Empty(AppExclusions.ObservedFamilies(new([item], []) { StagedApps = [fullName] }));
    }

    [Fact]
    public void CatalogNeverGrantsAuthorityToAnotherPublisher()
    {
        var other = WhatsApp.Replace("cv1g1gvanyjgm", "aaaaaaaaaaaaa");
        var inventory = DismFormat.Components("Appx", "PackageName: " + other).ToArray();
        var apps = AppExclusions.Resolve(["appx-whatsapp"]);
        Assert.Empty(AppExclusions.Plan([], apps, inventory));
        AppExclusions.VerifyRemoved([], apps, inventory);
        Assert.Contains("5319275A.WhatsAppDesktop_cv1g1gvanyjgm", AppExclusions.Script(apps));
        Assert.DoesNotContain("$_.Name -in $names", AppExclusions.Script(apps));
    }

    [Fact]
    public void IncompleteInventoryCannotProveAnAppIsGone()
    {
        var text = "DisplayName: 5319275A.WhatsAppDesktop\nPackageName: " + WhatsApp;
        Assert.NotNull(DismFormat.ProvisionedApps(text).Warning);
        Assert.Throws<InvalidDataException>(() => DismFormat.Components("Appx", text, requireComplete: true).ToArray());
        Assert.Throws<InvalidDataException>(() => DismFormat.Components("Appx",
            "The operation completed successfully.\n" + text, requireComplete: true).ToArray());
        Assert.Null(DismFormat.ProvisionedApps(text + "\nThe operation completed successfully.\n").Warning);
    }

    [Theory]
    [InlineData(WhatsApp, "appx-whatsapp")]
    [InlineData(Adobe, "appx-adobe-express")]
    [InlineData(LinkedIn, "appx-linkedin")]
    public void ExactCatalogEntryWorksWithDismAndWithoutIt(string identity, string id)
    {
        var item = Assert.Single(DismFormat.Components("Appx", "PackageName : " + identity));
        Assert.Equal(id, Catalog.Package(item.Kind, item.Name, item.Technical).Id);
        var apps = AppExclusions.Resolve([id]);
        Assert.Empty(AppExclusions.Plan([], apps, []));
        var expected = new ComponentChange("Appx", identity, false);
        Assert.Equal(expected, Assert.Single(AppExclusions.Plan([], apps, [item])));
        Assert.Equal(expected, Assert.Single(AppExclusions.Plan([expected], apps, [item])));
        Assert.Throws<InvalidDataException>(() => AppExclusions.Plan([], apps, [item with { Locked = true }]));
    }

    [Fact]
    public void VerificationRejectsRemainingTargetsEvenIfAnExcludedAppChangedItsVersion()
    {
        var live = DismFormat.Components("Appx", $"PackageName: {WhatsApp}\nPackageName: {Adobe}").ToList();
        var requested = new[] { new ComponentChange("Appx", Adobe, false) };
        var optional = AppExclusions.Resolve(["appx-whatsapp"]);
        var plan = AppExclusions.Plan(requested, optional, live);
        var failure = Assert.Throws<InvalidDataException>(() => AppExclusions.VerifyRemoved(plan, optional, live));
        Assert.Contains(Adobe, failure.Message);
        Assert.Contains(WhatsApp, failure.Message);
        var updated = live[0] with { Name = WhatsApp.Replace("2.2521", "2.2522") };
        Assert.Throws<InvalidDataException>(() => AppExclusions.VerifyRemoved(plan, optional, [updated]));
        AppExclusions.VerifyRemoved(plan, optional, []);
        AppExclusions.VerifyRemoved(plan, optional, [live[0] with { Name = LinkedIn }]);
    }

    [Fact]
    public void SimilarNamesAndOtherTypesAreNeverTargets()
    {
        var apps = AppExclusions.Resolve(["appx-adobe-express", "appx-whatsapp"]);
        var others = DismFormat.Components("Appx",
            "PackageName : " + WhatsApp.Replace("Desktop", "DesktopBeta") + "\nPackageName : " +
            Adobe.Replace("AdobeCreativeCloudExpress", "AdobePhotoshopExpress")).ToList();
        others.Add(new Component("Feature", WhatsApp, "Enabled", false, ""));
        Assert.Empty(AppExclusions.Plan([], apps, others));
        Assert.DoesNotContain(AppExclusions.Options, app => DismCommands.IsEssential(app.Name));
        Assert.False(StudioSession.NeedsInstallMount(new StudioProfile(), 0));
        Assert.True(StudioSession.NeedsInstallMount(new StudioProfile { FirstSignInApps = ["appx-whatsapp"] }, 0));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[\"appx-whatsapp\",\"appx-whatsapp\"]")]
    [InlineData("[\"appx-whatsapp*\"]")]
    [InlineData("[\"Microsoft.WindowsStore\"]")]
    [InlineData("[\"appx-microsoft-store\"]")]
    [InlineData("[\"appx-whatsapp';echo test\"]")]
    [InlineData("[\"priv-remove-onedrive\"]")]
    public void ProfilesCannotSupplyCommandsProtectedOrUnknownPackages(string ids)
    {
        Assert.Throws<InvalidDataException>(() => StudioProfile.Load("{\"FirstSignInApps\":" + ids + "}"));
        Assert.Empty(StudioProfile.Load("""{"Version":1}""").FirstSignInApps);
        Assert.Empty(StudioProfile.Load("""{"Version":2}""").FirstSignInApps);
    }

    [Fact]
    public async Task StartLayoutIsWrittenWithoutCleanupWhenOnlyPinsAreSelected()
    {
        var temp = Directory.CreateTempSubdirectory("WFPins");
        try
        {
            var tweak = Catalog.FindTweak("ui-minimal-start-pins");
            var path = Assert.Single(tweak.Edits, e => e.Name == "ConfigureStartPinsJSON");
            Assert.Equal(RegistryType.ExpandString, path.DataType);
            Assert.Equal(Hive.Software, path.Hive);
            Assert.Equal(Catalog.StartLayoutPath, path.Value);
            Assert.Equal(@"Policies\Microsoft\Windows\Explorer", path.Key);
            Assert.Contains(tweak.Edits, e => e.Name == "ConfigureStartPins" && e.Value is 1);
            Assert.Contains(Catalog.StartLayout, tweak.Help.Technical);
            Assert.Equal(Catalog.StartLayout, tweak.TechnicalImplementation.WriteFiles![Catalog.StartLayoutPath]);
            await AppExclusions.WriteAsync(temp.FullName, tweak, [], default);
            var file = Assert.Single(temp.EnumerateFiles("*", SearchOption.AllDirectories));
            Assert.Equal("LayoutModification.json", file.Name);
            using var layout = JsonDocument.Parse(await File.ReadAllBytesAsync(file.FullName));
            Assert.True(layout.RootElement.GetProperty("applyOnce").GetBoolean());
            var pins = layout.RootElement.GetProperty("pinnedList");
            Assert.Equal(2, pins.GetArrayLength());
            Assert.Contains("immersivecontrolpanel", pins[0].GetProperty("packagedAppId").GetString());
            Assert.EndsWith(@"\File Explorer.lnk", pins[1].GetProperty("desktopAppLink").GetString());
            await File.WriteAllTextAsync(file.FullName, "layout anterior");
            await Assert.ThrowsAsync<IOException>(() => AppExclusions.WriteAsync(temp.FullName, tweak, [], default));
            Assert.Equal("layout anterior", await File.ReadAllTextAsync(file.FullName));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task FirstSignInIsPerAccountAndWritesOnlyTheSelectedNames()
    {
        var temp = Directory.CreateTempSubdirectory("WFAccount");
        try
        {
            var apps = AppExclusions.Resolve(["appx-whatsapp", "appx-adobe-express"]);
            await AppExclusions.WriteAsync(temp.FullName, null, [], default);
            Assert.Empty(temp.EnumerateFileSystemInfos());
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                AppExclusions.WriteAsync(temp.FullName, Catalog.FindTweak(Catalog.PinsId), apps, new CancellationToken(true)));
            Assert.Empty(temp.EnumerateFileSystemInfos());
            await AppExclusions.WriteAsync(temp.FullName, null, apps, default);
            var file = Assert.Single(temp.EnumerateFiles("*", SearchOption.AllDirectories));
            Assert.Equal("FirstSignInApps.ps1", file.Name);
            Assert.Equal(Hive.User, AppExclusions.RunOnce.Hive);
            Assert.EndsWith(@"\RunOnce", AppExclusions.RunOnce.Key);
            string command = Assert.IsType<string>(AppExclusions.RunOnce.Value);
            Assert.True(command.Length < 260);
            Assert.Contains(@"%SystemRoot%\WinForge\FirstSignInApps.ps1", command);
            Assert.True(File.ReadAllBytes(file.FullName).AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
            string script = await File.ReadAllTextAsync(file.FullName);
            Assert.Contains("'5319275A.WhatsAppDesktop_cv1g1gvanyjgm'", script);
            Assert.Contains("'AdobeSystemsIncorporated.AdobeCreativeCloudExpress_ynb6jyjzte8ga'", script);
            Assert.All(AppExclusions.Options, app =>
                Assert.Matches(@"^[A-Za-z0-9.-]+_[a-z0-9]{13}$", AppExclusions.CatalogFamily(app)));
            Assert.DoesNotContain("Spotify", script);
            Assert.DoesNotContain("-AllUsers", script);
            Assert.Contains("-not $_.NonRemovable", script);
            Assert.Contains("-not $_.IsFramework", script);
            Assert.Contains("Remove-AppxPackage -Package $app.PackageFullName", script);
            Assert.Contains("WinForge-Apps.log", script);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task CustomPinsUseExactlyTheReviewedFileAndNeverApplyToHome()
    {
        var temp = Directory.CreateTempSubdirectory("WFCustomPins");
        try
        {
            var custom = new StudioProfile
            {
                Tweaks = new() { [Catalog.PinsId] = 0 },
                StartPins = Catalog.PinOptions.Select(p => p.Id).ToArray()
            };
            var profile = StudioProfile.Load(custom.Save());
            Edition pro = new(4, "Windows 11 Pro", "10.0.26100.4770", "x64", 500);
            var pins = Assert.Single(profile.ResolveForEdition(pro, out var skipped));
            Assert.False(skipped);
            await AppExclusions.WriteAsync(temp.FullName, pins, [], default);
            var json = await File.ReadAllTextAsync(Assert.Single(temp.EnumerateFiles("*", SearchOption.AllDirectories)).FullName);
            Assert.Contains(json, pins.Help.Technical);
            Assert.Contains(json, StudioSession.AutomationPreview(profile, "x64"));
            using var layout = JsonDocument.Parse(json);
            Assert.True(layout.RootElement.GetProperty("applyOnce").GetBoolean());
            var list = layout.RootElement.GetProperty("pinnedList").EnumerateArray().ToArray();
            Assert.Equal(6, list.Length);
            Assert.Equal(new[] { "Microsoft.WindowsTerminal", "Microsoft.WindowsCalculator", "Microsoft.WindowsNotepad", "Microsoft.WindowsStore" },
                list.Skip(2).Select(p => p.GetProperty("packagedAppId").GetString()!.Split('_')[0]));
            foreach (var unsupported in new[] { pro with { EditionId = "Core" }, pro with { Version = "10.0.26100.4769" } })
            {
                var resolved = profile.ResolveForEdition(unsupported, out skipped);
                Assert.True(skipped);
                Assert.Empty(resolved);
                Assert.DoesNotContain(Catalog.StartLayoutPath, StudioSession.AutomationPreview(profile, "x64", resolved));
            }
            Assert.Equal(custom.Save(), profile.Save());
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void PinsCannotBringExternalShortcutsOrImplicitlyEnableThePolicy()
    {
        foreach (var pins in new string[][] { [], ["terminal", "terminal"], [@"C:\Atalho.lnk"], ["store", null!] })
            Assert.Throws<InvalidDataException>(() => new StudioProfile
                { Tweaks = new() { [Catalog.PinsId] = 0 }, StartPins = pins }.Save());
        Assert.Throws<InvalidDataException>(() => new StudioProfile { StartPins = ["store"] }.Save());
    }

    [Fact]
    public async Task BundledProfileIsPortableAndContainsOnlyTheAdvertisedActions()
    {
        var profile = await StudioProfile.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Win11-sem-promocoes.json"));
        Assert.Equal(new[] { "priv-reduce-promoted-apps", "ui-minimal-start-pins" }, profile.Resolve().Select(t => t.Id).Order());
        Assert.Equal(new[] { "appx-adobe-express", "appx-linkedin", "appx-spotify", "appx-whatsapp" }, profile.FirstSignInApps.Order());
        Assert.Null(profile.Image);
        Assert.Empty(profile.FirstSignInFamilies);
        Assert.Empty(profile.Components);
        Assert.Empty(profile.Apps);
        Assert.Empty(profile.Drivers);
        Assert.Empty(profile.Updates);
        Assert.False(profile.Setup.Partition);
    }

    [Fact]
    public async Task SixAppProfilePreservesPinsAndTargetsOnlyCatalogFamilies()
    {
        var bundled = await StudioProfile.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Win11-sem-promocoes-6-apps.json"));
        var profile = StudioProfile.Load(bundled.Save());
        Assert.Equal("priv-reduce-promoted-apps", Assert.Single(profile.Resolve()).Id);
        var apps = AppExclusions.Resolve(profile.FirstSignInApps);
        Assert.Equal(new[] { "appx-adobe-express", "appx-linkedin", "appx-netflix", "appx-spotify", "appx-tiktok", "appx-whatsapp" },
            apps.Select(a => a.Id).Order());
        var script = AppExclusions.Script(apps);
        foreach (var app in apps)
        {
            var family = Assert.IsType<string>(AppExclusions.CatalogFamily(app));
            Assert.Contains("'" + family + "'", script);
            Assert.True(AppExclusions.MatchesPackage(app, family.Replace("_", "_1.0.0.0_x64__")));
            Assert.False(AppExclusions.MatchesPackage(app, app.Name + "_1.0.0.0_x64__123456789abcd"));
        }
        Assert.Null(profile.Image);
        Assert.Empty(profile.Components);
        Assert.Empty(profile.FirstSignInFamilies);
        Assert.Empty(profile.Apps);
        Assert.False(profile.Setup.Partition);
    }

    [Fact]
    public void UnknownAppsRequireMatchingPublisherAndLiveImageEvidence()
    {
        const string app = "Contoso.Example_1.0.0.0_x64__123456789abcd";
        const string family = "Contoso.Example_123456789abcd";
        var requested = new StudioProfile { FirstSignInFamilies = [family] };
        var loaded = StudioProfile.Load(requested.Save());
        Assert.True(StudioSession.NeedsInstallMount(loaded, 0));
        var staged = new ImageAppInventory([], []) { StagedApps = [app] };
        var verified = AppExclusions.MatchFamilies(loaded.FirstSignInFamilies, staged);
        Assert.Equal(family, Assert.Single(verified));
        Assert.Contains("'" + family + "'", AppExclusions.Script([], verified));
        Assert.Throws<InvalidDataException>(() => AppExclusions.MatchFamilies(verified, new ImageAppInventory([], [])
            { SystemApps = [family] }));
        var live = DismFormat.Components("Appx", $"PackageName: {app}\nPackageName: {app.Replace("abcd", "dcba")}").ToArray();
        Assert.Equal(app, Assert.Single(AppExclusions.Plan([], [], live, verified)).Name);
        AppExclusions.VerifyRemoved([], [], [live[1]], verified);
        Assert.Throws<InvalidDataException>(() => AppExclusions.VerifyRemoved([], [], [live[0]], verified));
        Assert.Throws<InvalidDataException>(() => AppExclusions.MatchFamilies(verified, new([live[1]], [])));
    }

    [Theory]
    [InlineData("Microsoft.WindowsStore_8wekyb3d8bbwe")]
    [InlineData("Contoso.*_123456789abcd")]
    [InlineData("Contoso.App';echo_123456789abcd")]
    [InlineData("Contoso.App_1234")]
    [InlineData("Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy")]
    [InlineData("5319275A.WhatsAppDesktop_cv1g1gvanyjgm")]
    public void ProfilesCannotInventProtectedOrUnsafeFamilies(string name)
    {
        Assert.Throws<InvalidDataException>(() => new StudioProfile { FirstSignInFamilies = [name] }.Save());
        Assert.Throws<InvalidDataException>(() => AppExclusions.Script([], [name]));
    }

    [Fact]
    public void SeparateReadOnlyWindowsAndDesktopEvidenceFromDism()
    {
        var log = new ConsoleModel();
        var vm = new StudioViewModel(new StudioSession(log), new Dialogs(), log);
        vm.SetInventory(new EditionInventory(new ImageAppInventory([], [])
        {
            StagedApps = ["Vendor.Unlisted_1.2.3.4_x64__abcde12345678"],
            SystemApps = ["Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy"],
            DesktopApps = [new("Ferramenta OEM", "Teste", "1.0", @"SOFTWARE\Teste\Produto")]
        }));
        Assert.Contains(vm.ComponentList, c => c.Label == "WhatsApp");
        vm.KindIndex = 10;
        Assert.Equal(3, vm.ComponentList.Count());
        Assert.All(vm.ComponentList, row => Assert.False(row.Available));
        Assert.DoesNotContain(vm.ComponentList, row => row.Help.Description.Contains("O DISM identificou"));
        Assert.Contains(vm.ComponentList, row => row.Label == "Vendor.Unlisted");
        vm.KindIndex = 8;
        Assert.Contains(@"Windows\SystemApps", Assert.Single(vm.ComponentList).Help.Technical);
        vm.KindIndex = 9;
        Assert.Contains("Ferramenta OEM", Assert.Single(vm.ComponentList).Help.Title);
        Assert.Empty(vm.Review);
        Assert.Empty(vm.Components);
        vm.KindIndex = 6;
        var unknown = Assert.Single(vm.ComponentList, c => c.Group == "FirstSignInFamily");
        Assert.Equal("Vendor.Unlisted_abcde12345678", unknown.Item);
        unknown.Selected = true;
        Assert.Single(vm.Review);
        vm.SetInventory(new EditionInventory(new ImageAppInventory([], [])));
        Assert.Empty(vm.Review);
    }
}
