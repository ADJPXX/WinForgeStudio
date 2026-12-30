using System.Text.Json;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class ProfileReuseTests
{
    [Fact]
    public void SavedWriterUsesTypedOptionsAndRejectsPathsAndUnknownValues()
    {
        var legacy = StudioProfile.Load("""{"Version":1}""");
        Assert.Equal(new IsoOptions(), legacy.Iso);
        var configured = new StudioProfile { Iso = new(IsoWriter.Oscdimg, "PRO_24H2") };
        Assert.Equal(configured.Iso, StudioProfile.Load(configured.Save()).Iso);
        Assert.ThrowsAny<ArgumentException>(() => StudioProfile.Load("""{"Iso":{"Writer":13}}"""));
        Assert.ThrowsAny<ArgumentException>(() => StudioProfile.Load("""{"Iso":{"Label":"..\\tool"}}"""));
        Assert.Throws<InvalidDataException>(() => StudioProfile.Load("""{"Iso":null}"""));
    }

    [Fact]
    public void MasteringAcceptsOneInstallContainerOrAnUnbrokenSequenceOfSegments()
    {
        var media = Directory.CreateTempSubdirectory("WFSegments");
        try
        {
            string dir = media.CreateSubdirectory("sources").FullName;
            File.WriteAllText(Path.Combine(dir, "install.swm"), "part1");
            File.WriteAllText(Path.Combine(dir, "install3.swm"), "part3");
            Assert.Throws<InvalidDataException>(() => MediaEngine.InstallFiles(media.FullName));
            File.WriteAllText(Path.Combine(dir, "install2.swm"), "part2");
            var files = MediaEngine.InstallFiles(media.FullName);
            Assert.Equal(["part1", "part2", "part3"], files.Select(File.ReadAllText));
            File.WriteAllText(Path.Combine(dir, "install.esd"), "different");
            Assert.Throws<InvalidDataException>(() => MediaEngine.InstallFiles(media.FullName));
        }
        finally { media.Delete(true); }
    }

    private static readonly Edition Pro = new(6, "Windows 11 Pro", "10.0.26100.1", "x64", 7500);
    private static readonly Edition Home = new(1, "Windows 11 Home", Pro.Version, "x64", 7400);
    private static readonly Edition Setup = new(2, "Windows Setup", Pro.Version, "x64", 450);
    private const string Copilot = "Microsoft.Copilot_1.0.0.0_neutral_~_8wekyb3d8bbwe";
    private const string Updated = "Microsoft.Copilot_2.0.0.0_neutral_~_8wekyb3d8bbwe";
    [Fact]
    public void ComponentActionMustBeExplicitInBothProfileVersions()
    {
        foreach (int version in new[] { 1, 2 })
        {
            string partial = $$"""{"Version":{{version}},"Components":[{"Kind":"Feature","Name":"NetFx3"}]}""";
            var error = Assert.Throws<InvalidDataException>(() => StudioProfile.Load(partial));
            Assert.Contains("Enable", error.Message);
            foreach (bool enable in new[] { false, true })
            {
                var valid = new StudioProfile { Version = version, Components = [new("Feature", "NetFx3", enable)] };
                Assert.Equal(enable, Assert.Single(StudioProfile.Load(valid.Save()).Components).Enable);
            }
        }
    }

    private static Component App(string name) => new("Appx", name, "Provisioned", false, "");

    [Theory]
    [InlineData("Appx", Copilot, false, true)]
    [InlineData("Appx", Copilot, true, false)]
    [InlineData("Appx", "Microsoft.WindowsStore_1.0.0.0_x64__8wekyb3d8bbwe", false, false)]
    [InlineData("Appx", "invalid", false, false)]
    [InlineData("Feature", "NetFx3", false, false)]
    [InlineData("Capability", "Test~~~~1.0.0.0", false, false)]
    [InlineData("Package", "Test~abc", false, false)]
    public void OnlyUnprotectedAppxRemovalsForTheExactEditionCanBePreviewed(
        string kind, string name, bool enable, bool expected)
    {
        var image = ProfileImage.Capture(Pro, [Pro], Setup)!;
        var profile = new StudioProfile { Image = image, Components = [new(kind, name, enable)] };
        var exact = image.Match([Pro], [Setup]);
        Assert.Equal(expected, profile.CanDeferAppxInspection(exact));
        Assert.False(profile.CanDeferAppxInspection(null));
        Assert.False(profile.CanDeferAppxInspection(image.Match([Home], [Setup])));
        Assert.False(profile.CanDeferAppxInspection(image.Match([Pro with { Version = "10.0.26100.2" }], [Setup])));
        Assert.False(profile.CanDeferAppxInspection(image.Match([Pro, Pro with { Index = 3 }], [Setup])));
        profile.FirstSignInFamilies.Add("Vendor.Unknown_abcde12345678");
        Assert.False(profile.CanDeferAppxInspection(exact));
    }

    [Fact]
    public void EntireBatchMustMatchBeforeAnyRemovalEvenForTheSameEditionAndFamily()
    {
        const string clip = "Clipchamp.Clipchamp_1.0.0.0_x64__yxz26nhyzhsrt";
        ComponentChange[] requests = [new("Appx", clip, false), new("Appx", Copilot, false)];
        var first = App(clip);
        var second = App(Copilot);
        var valid = StudioSession.ValidateBatch(requests, [first, second], false);
        Assert.Equal(requests, valid.Select(item => item.Change));
        Assert.Throws<InvalidDataException>(() => StudioSession.ValidateBatch(requests, [first], false));
        Assert.Throws<InvalidDataException>(() => StudioSession.ValidateBatch(requests, [first, second, second], false));
        foreach (var incompatible in new[] { App(Updated), second with { Locked = true },
            second with { State = "Staged" }, App(Copilot.Replace("8wekyb3d8bbwe", "abcde12345678")) })
        {
            var error = Assert.Throws<InvalidDataException>(() => StudioSession.ValidateBatch(requests, [first, incompatible], false));
            Assert.Contains(Copilot, error.Message);
        }
    }

    [Fact]
    public async Task JsonRoundTripRestoresSettingsAndReferencesWithoutCredentialsOrAuthority()
    {
        var dir = Directory.CreateTempSubdirectory("WinForgeProfile-");
        try
        {
            var profile = new StudioProfile
            {
                Image = ProfileImage.Capture(Pro, [Home, Pro], Setup),
                Setup = new()
                {
                    UserName = "Técnico", Password = "NAO_GRAVAR", AutoLogon = true,
                    Partition = true, DiskNumber = "0", ConfirmErase = "APAGAR 0"
                },
                Tweaks = { ["priv-remove-onedrive"] = 0, ["service-spooler"] = 3 },
                Components = [new("Appx", Copilot, false), new("Feature", "NetFx3", true)],
                Apps = [new(@"D:\Instaladores\app.msi", new string('B', 64), "/qn")],
                Drivers = [new(@"D:\Drivers", true, true)],
                Updates = [@"D:\Atualizações\Windows.msu"],
                FeatureSource = @"D:\sources\sxs", Esd = true
            };
            string path = Path.Combine(dir.FullName, "meu padrão.JSON");
            await File.WriteAllTextAsync(path, "perfil anterior");
            await profile.SaveAsync(path);
            var json = await File.ReadAllTextAsync(path);
            Assert.Equal(profile.Save(), json);
            Assert.Single(dir.GetFiles());
            foreach (string forbidden in new[] { "Password", "NAO_GRAVAR", "ConfirmErase", "APAGAR", "AllowPackages", "Index" })
                Assert.DoesNotContain(forbidden, json);
            var restored = await StudioProfile.LoadAsync(path);
            Assert.Equal(2, restored.Version);
            Assert.Equal(json, restored.Save());
            Assert.Empty(restored.Setup.Password);
            Assert.Empty(restored.Setup.ConfirmErase);
            Assert.Throws<JsonException>(() => StudioProfile.Load("""{"Version":2,"AllowPackages":true}"""));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task LegacyProfileWithBomKeepsOldSelectionsAndNoDiskAuthorization()
    {
        var dir = Directory.CreateTempSubdirectory("WinForgeLegacy-");
        try
        {
            string path = Path.Combine(dir.FullName, "v1.json");
            await File.WriteAllTextAsync(path, """
                {"Version":1,"Tweaks":{"diagnostics":0,"onedrive":0},
                "Components":[{"Kind":"Appx","Name":"Microsoft.Copilot_1.0.0.0_neutral_~_8wekyb3d8bbwe","Enable":false}],
                "Setup":{"Password":"forged","ConfirmErase":"APAGAR 0","Partition":true}}
                """, System.Text.Encoding.UTF8);
            var old = await StudioProfile.LoadAsync(path);
            Assert.Null(old.Image);
            Assert.True(old.MigratedDiagnostics);
            Assert.Contains("priv-remove-onedrive", old.Tweaks.Keys);
            Assert.Equal(Copilot, Assert.Single(old.Components).Name);
            Assert.Empty(old.Setup.Password);
            Assert.Empty(old.Setup.ConfirmErase);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task CancellationInvalidOrFailedReplacementKeepsPreviousFileAndCleansTemp()
    {
        var dir = Directory.CreateTempSubdirectory("WinForgeAtomic-");
        try
        {
            string path = Path.Combine(dir.FullName, "perfil.json");
            await File.WriteAllTextAsync(path, "{}");
            var profile = new StudioProfile();
            var canceled = new CancellationToken(true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => profile.SaveAsync(path, canceled));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StudioProfile.LoadAsync(path, canceled));
            await Assert.ThrowsAsync<InvalidDataException>(() => profile.SaveAsync(path + ".iso"));
            await Assert.ThrowsAsync<InvalidDataException>(() => new StudioProfile { Version = 99 }.SaveAsync(path));
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var error = await Record.ExceptionAsync(() => profile.SaveAsync(path));
                Assert.True(error is IOException or UnauthorizedAccessException);
            }
            Assert.Equal("{}", await File.ReadAllTextAsync(path));
            Assert.Single(dir.GetFiles());
            await File.WriteAllTextAsync(path, new string(' ', 4_000_001));
            await Assert.ThrowsAsync<InvalidDataException>(() => StudioProfile.LoadAsync(path));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void MatchByNameAndArchitectureIgnoresReorderedIndicesAndReportsBuildDrift()
    {
        var image = ProfileImage.Capture(Pro, [Home], Setup)!;
        var newer = Pro with { Index = 1, Version = "10.0.26200.1" };
        var home = Home with { Index = 6 };
        var setup = Setup with { Index = 1 };
        var result = image.Match([home, newer], [setup]);
        Assert.Same(newer, result.Primary);
        Assert.Equal(new[] { newer, home }, result.Retained);
        Assert.Same(setup, result.Boot);
        Assert.Contains(newer.Version, Assert.Single(result.Warnings));
    }

    [Fact]
    public void MissingOrAmbiguousEditionNeverFallsBackToOriginalIndexOrAnotherArchitecture()
    {
        Assert.Null(ProfileImage.Capture(null, [], null));
        var image = ProfileImage.Capture(Pro, [Home], Setup)!;
        var result = image.Match([Pro with { Architecture = "arm64" }, Home, Home with { Index = 3 }], []);
        Assert.Null(result.Primary);
        Assert.Null(result.Boot);
        Assert.Empty(result.Retained);
        Assert.Equal(3, result.Warnings.Length);
        var duplicates = image.Match([Pro, Pro with { Index = 2 }], [Setup]);
        Assert.Null(duplicates.Primary);
        Assert.Contains(duplicates.Warnings, s => s.Contains("ambígua"));
    }

    [Theory]
    [InlineData("""{"Image":{"Primary":null,"Retained":[]}}""")]
    [InlineData("""{"Image":{"Primary":{"Name":"Pro","Architecture":"x64","Version":"10"},"Retained":[]}}""")]
    [InlineData("""{"Components":[{"Kind":"Appx","Name":"App","Enable":false},{"Kind":"Appx","Name":"app","Enable":false}]}""")]
    public void InconsistentSelectionsAreRejectedAtImport(string json) =>
        Assert.Throws<InvalidDataException>(() => StudioProfile.Load(json));

    [Theory]
    [InlineData(Copilot, Updated)]
    [InlineData("Clipchamp.Clipchamp_1.0.0.0_x64__yxz26nhyzhsrt", "Clipchamp.Clipchamp_2.0.0.0_x64__yxz26nhyzhsrt")]
    public void UniqueAppxVersionChangeOffersOnlyCurrentIdentityAndStillRequiresExactBuildMatch(string old, string current)
    {
        var profile = new StudioProfile { Components = [new("Appx", old, false)] };
        var live = App(current);
        var plan = profile.MatchComponents([live], false);
        Assert.Same(live, Assert.Single(plan.Selected));
        string warning = Assert.Single(plan.Warnings);
        Assert.Contains(old, warning);
        Assert.Contains(current, warning);
        Assert.Throws<InvalidDataException>(() => StudioSession.Match(profile.Components.Single(), [live], false));
        Assert.Same(live, StudioSession.Match(new("Appx", current, false), [live], false));
    }

    [Theory]
    [InlineData("Microsoft.Copilot_2.0.0.0_neutral_~_abcde12345678")]
    [InlineData("Microsoft.CopilotPlus_2.0.0.0_neutral_~_8wekyb3d8bbwe")]
    [InlineData("Microsoft.Copilot_2.0.0.0_x64_~_8wekyb3d8bbwe")]
    [InlineData("Microsoft.Copilot_2.0.0.0_neutral_en_8wekyb3d8bbwe")]
    [InlineData("Microsoft.Copilot_bad_neutral_~_8wekyb3d8bbwe")]
    public void NoVersionFallbackForDifferentIdentityOrMalformedPackage(string current)
    {
        var profile = new StudioProfile { Components = [new("Appx", Copilot, false)] };
        var plan = profile.MatchComponents([App(current)], true);
        Assert.Empty(plan.Selected);
        Assert.Contains(Copilot, Assert.Single(plan.Warnings));
    }

    [Fact]
    public void MultipleVersionsRequireAnExactIdentity()
    {
        var profile = new StudioProfile { Components = [new("Appx", Copilot, false)] };
        var ambiguous = profile.MatchComponents([App(Updated), App(Updated.Replace("2.0", "3.0"))], false);
        Assert.Empty(ambiguous.Selected);
        Assert.Single(ambiguous.Warnings);
        var original = App(Copilot);
        var exact = profile.MatchComponents([App(Updated), original], false);
        Assert.Same(original, Assert.Single(exact.Selected));
        Assert.Empty(exact.Warnings);
    }

    [Fact]
    public void ImportCannotGrantPermissionsOrOverrideProtectedAndPendingComponents()
    {
        var store = App("Microsoft.WindowsStore_2.0.0.0_neutral_~_8wekyb3d8bbwe");
        var package = new Component("Package", "Example~abc", "Installed", false, "");
        var feature = new Component("Feature", "NetFx3", "Disabled", false, "");
        var profile = new StudioProfile
        {
            Components =
            [
                new("Appx", Copilot, false), new("Package", package.Name, false), new("Appx", store.Name, false),
                new("Capability", "Ready", true), new("Feature", "Pending", false),
                new("Feature", "Missing", true), new("Feature", feature.Name, true)
            ]
        };
        Component[] inventory =
        [
            App(Updated) with { Locked = true }, package, store, new("Capability", "Ready", "Installed", false, ""),
            new("Feature", "Pending", "Disable Pending", false, ""), feature
        ];
        var result = profile.MatchComponents(inventory, false);
        Assert.Same(feature, Assert.Single(result.Selected));
        Assert.Equal(6, result.Warnings.Length);
        Assert.Equal(new[] { package, feature }, profile.MatchComponents(inventory, true).Selected);
    }

    [Fact]
    public async Task ImportCanSkipMissingOrChangedLocalInstallersButBuildRemainsStrict()
    {
        var dir = Directory.CreateTempSubdirectory("WinForgeQueue-");
        try
        {
            string valid = Path.Combine(dir.FullName, "local.msi");
            string empty = Path.Combine(dir.FullName, "vazio.exe");
            string missing = Path.Combine(dir.FullName, "ausente.exe");
            string changed = Path.Combine(dir.FullName, "alterado.exe");
            await File.WriteAllTextAsync(valid, "Arquivo inerte.");
            await File.WriteAllTextAsync(empty, "");
            await File.WriteAllTextAsync(changed, "Outro conteúdo.");
            var local = await Provision.LocalAsync(valid, default);
            var remote = Provision.Catalog.First();
            var profile = new StudioProfile
            {
                Apps =
                [
                    new(remote.Source, remote.Sha256, remote.Arguments),
                    new(changed, local.Sha256, ""), new(missing, local.Sha256, ""),
                    new(empty, local.Sha256, ""), new(valid, local.Sha256, "/qn")
                ]
            };
            var plan = await profile.MatchAppsAsync(default);
            Assert.Equal(new[] { remote.Source, valid }, plan.Apps.Select(a => a.Source));
            Assert.Equal("/qn", plan.Apps.Last().Arguments);
            Assert.Equal(3, plan.Warnings.Length);
            foreach (var path in new[] { changed, empty, missing })
                Assert.Contains(plan.Warnings, warning => warning.Contains(path));
            await Assert.ThrowsAsync<InvalidDataException>(() => profile.ResolveAppsAsync(default));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => profile.MatchAppsAsync(new(true)));
            var invalid = new StudioProfile { Apps = [new("https://example.invalid/tool.exe", "", "")] };
            await Assert.ThrowsAsync<InvalidDataException>(() => invalid.MatchAppsAsync(default));
        }
        finally { dir.Delete(true); }
    }
}
