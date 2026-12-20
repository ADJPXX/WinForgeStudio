using System.Text.Json;
using WinForge.Core;
using WinForge.KnowledgeBase;
using Xunit;

namespace WinForge.Tests;

public sealed class CatalogTests
{
    public static IEnumerable<object[]> TweakIds() => Catalog.Tweaks.Select(x => new object[] { x.Id });
    public static IEnumerable<object[]> PackageIds() => Catalog.Packages.Select(x => new object[] { x.Kind, x.Name });
    public static IEnumerable<object[]> PresetNames() => Catalog.Presets.Select(x => new object[] { x.Name });

    private static void ValidateHelp(Help help)
    {
        Assert.False(string.IsNullOrWhiteSpace(help.Title));
        Assert.False(string.IsNullOrWhiteSpace(help.Category));
        Assert.True(help.Description.Trim().Length >= 30, help.Description);
        Assert.True(help.Benefits.Trim().Length >= 30, help.Benefits);
        Assert.True(help.Risks.Trim().Length >= 30, help.Risks);
        Assert.NotEqual(help.Description, help.Benefits);
        Assert.NotEqual(help.Description, help.Risks);
        Assert.NotEqual(help.Benefits, help.Risks);
        Assert.True(Enum.IsDefined(help.Risk));
        Assert.False(string.IsNullOrWhiteSpace(help.Technical));
    }

    [Fact]
    public void CoversAllHivesAndAtLeastSixtyStandaloneRegistryTweaks()
    {
        Assert.True(Catalog.Tweaks.Count(t => t.Service is null && t.Edits.Length > 0) >= 60);
        Assert.True(Catalog.Tweaks.Count(t => t.Service is not null) >= 20);
        Assert.Equal(Catalog.Tweaks.Count, Catalog.Tweaks.Select(t => t.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var edits = Catalog.Tweaks.SelectMany(t => t.Edits).ToList();
        foreach (var hive in Enum.GetValues<Hive>())
            Assert.Contains(edits, e => e.Hive == hive);
        // Não deixar duas opções independentes sobrescreverem o mesmo valor.
        var addresses = edits.Select(e => $"{e.Hive}\\{e.Key}::{e.Name}");
        Assert.Equal(edits.Count, addresses.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [MemberData(nameof(TweakIds))]
    public void EveryTweakHasCompleteHelpAndAnExactDiff(string id)
    {
        var t = Catalog.Tweaks.Single(t => t.Id == id);
        ValidateHelp(t.Help);
        Assert.Matches("^[a-z][a-z0-9-]*$", id);
        if (t.Command is not null)
        {
            Assert.Empty(t.Edits);
            Assert.Null(t.Service);
            Assert.Contains(t.Command, new[] { Catalog.PerformanceCommand, Catalog.HibernateCommand });
            Assert.Contains(t.Command, t.Help.Technical);
            return;
        }
        Assert.NotEmpty(t.Edits);
        foreach (var e in t.Edits)
        {
            Assert.True(e.Value is int or string);
            var key = OfflineRegistry.ResolveKey(e, 7);
            Assert.False(Path.IsPathRooted(key));
            if (e.Hive == Hive.System) Assert.StartsWith(@"ControlSet007\", key);
            Assert.Contains(e.Describe(), t.Help.Technical);
            Assert.Contains(e.Key, t.Help.Technical);
            Assert.Contains(e.DataType switch
            {
                RegistryType.DWORD => "REG_DWORD",
                RegistryType.ExpandString => "REG_EXPAND_SZ",
                _ => "REG_SZ"
            }, t.Help.Technical);
        }
        if (t.Service is null) return;
        Assert.Equal(4, t.Edits.Single().Value);
        foreach (var mode in new[] { 2, 3, 4 })
        {
            var changed = Catalog.SetServiceMode(t, mode);
            var edit = Assert.Single(changed.Edits);
            Assert.Equal(@"CurrentControlSet\Services\" + t.Service, edit.Key);
            Assert.Equal("Start", edit.Name);
            Assert.Equal(mode, edit.Value);
            Assert.Equal(edit.Describe(), changed.Help.Technical);
            Assert.Equal(4, t.Edits.Single().Value);
        }
    }

    [Fact]
    public void RejectsBootAndDriverStartTypesForServices()
    {
        var service = Catalog.Tweaks.First(t => t.Service is not null);
        foreach (var mode in new[] { -1, 0, 1, 5 })
            Assert.Throws<ArgumentOutOfRangeException>(() => Catalog.SetServiceMode(service, mode));
        Assert.Throws<ArgumentException>(() => Catalog.SetServiceMode(Catalog.Tweaks.First(t => t.Service is null), 2));
    }

    [Fact]
    public void OneDriveDistinguishesFirstLoginFromMachineSyncPolicy()
    {
        var t = Catalog.Tweaks.Single(t => t.Id == "priv-remove-onedrive");
        Assert.Contains(t.Edits, e => e.Hive == Hive.User && e.Name == "OneDriveSetup" && e.Value is "");
        Assert.Contains(t.Edits, e => e.Hive == Hive.Software && e.Name == "DisableFileSyncNGSC" && e.Value is 1);
        Assert.Contains(@"Windows\System32\OneDriveSetup.exe", t.Help.Technical);
        Assert.Contains(@"Windows\SysWOW64\OneDriveSetup.exe", t.Help.Technical);
        Assert.Equal(Risk.Advanced, t.Help.Risk);
    }

    [Theory]
    [MemberData(nameof(PackageIds))]
    public void PackageLookupIgnoresVersionButPreservesTheActualCommand(string kind, string id)
    {
        var source = Catalog.Packages.Single(x => x.Kind == kind && x.Name == id);
        string identity = id.ToUpperInvariant() + (kind switch
        {
            "Appx" => "_1.0.1.2_x64__8wekyb3d8bbwe",
            "Capability" when id.StartsWith("Language.", StringComparison.Ordinal) => "~~~pt-BR~0.0.1.0",
            "Capability" => "~~~~0.0.1.0",
            "Package" => "~31bf3856ad364e35~amd64~~10.0.1.2",
            _ => ""
        });
        var help = Catalog.Package(kind, identity, identity);
        ValidateHelp(help);
        Assert.Equal(source.Title, help.Title);
        Assert.StartsWith(source.Description, help.Description);
        Assert.Equal(source.Benefits, help.Benefits);
        Assert.Equal(source.Risks, help.Risks);
        Assert.Equal(source.Risk, help.Risk);
        Assert.Equal(identity, help.Technical);
        if (kind == "Package") Assert.Equal(Risk.Advanced, help.Risk);
    }

    [Fact]
    public void FeaturePreviewDistinguishesEnablingFromDisabling()
    {
        var add = Catalog.Package("Feature", "NetFx3", "dism.exe /Enable-Feature /FeatureName:NetFx3 /All");
        var remove = Catalog.Package("Feature", "NetFx3", "dism.exe /Disable-Feature /FeatureName:NetFx3");
        Assert.NotEqual(add.Description, remove.Description);
        Assert.Contains("/Enable-Feature", add.Technical);
        Assert.Contains("/Disable-Feature", remove.Technical);
    }

    [Theory]
    [InlineData("Appx", "Microsoft.XboxIdentityProviderExtra_3_x64")]
    [InlineData("Feature", "FutureFeature")]
    [InlineData("Capability", "Language.Unknown~~~en-US~0.0.1.0")]
    [InlineData("Package", "Vendor.Component~123456~amd64~~1.2")]
    public void UnknownComponentsDoNotInheritTrustFromSimilarNames(string kind, string name)
    {
        var help = Catalog.Package(kind, name, name);
        ValidateHelp(help);
        Assert.Equal(Risk.Advanced, help.Risk);
        Assert.Contains("não foi revisada", help.Description);
        Assert.Equal(name, help.Title);
    }

    [Theory]
    [MemberData(nameof(PresetNames))]
    public void PresetsResolveToRealTweaksAndRoundTripAsJson(string name)
    {
        Assert.Equal(4, Catalog.Presets.Count);
        var preset = Catalog.Presets.Single(p => p.Name == name);
        Assert.True(preset.Summary.Length > 60);
        Assert.NotEmpty(preset.Ids);
        Assert.Equal(preset.Ids.Length, preset.Ids.Distinct().Count());
        var copy = JsonSerializer.Deserialize<Preset>(JsonSerializer.Serialize(preset));
        Assert.NotNull(copy);
        Assert.Equal(preset.Name, copy.Name);
        Assert.Equal(preset.Ids, copy.Ids);
        var profile = new StudioProfile();
        foreach (var id in preset.Ids)
        {
            var t = Catalog.Tweaks.Single(x => x.Id == id);
            profile.Tweaks.Add(id, t.Service is null ? 0 : 4);
        }
        var resolved = StudioProfile.Load(profile.Save()).Resolve();
        Assert.Equal(preset.Ids.Order(), resolved.Select(t => t.Id).Order());
    }
}
