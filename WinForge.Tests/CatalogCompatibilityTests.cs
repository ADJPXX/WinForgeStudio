using System.Text.Json;
using WinForge.KnowledgeBase;

namespace WinForge.Tests;

public sealed class CatalogCompatibilityTests
{
    [Theory]
    [InlineData("ui-minimal-start-pins", 26100, 4770)]
    [InlineData("priv-disable-recall-snapshots", 26100, 3915)]
    [InlineData("priv-hide-start-sites", 22621, 1928)]
    public void RequiredRevisionIsSpecificToTheBaseBuild(string id, int build, int revision)
    {
        var help = Catalog.FindTweak(id).Help;
        Assert.True(Catalog.SupportsBuild(help, build));
        Assert.False(Catalog.SupportsBuild(help, new Version(10, 0, build), "Professional"));
        Assert.False(Catalog.SupportsBuild(help, build, revision - 1, "Professional"));
        Assert.True(Catalog.SupportsBuild(help, new Version(10, 0, build, revision), "Professional"));
        Assert.True(Catalog.SupportsBuild(help, 26200, 1, "Windows 11 Pro"));
        Assert.False(Catalog.SupportsBuild(help, 22000, 9999, "Windows 11 Pro"));
        Assert.Contains($"{build}.{revision}", help.Platforms);
        Assert.Contains("Pro", help.Platforms);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("Windows 11 Home", false)]
    [InlineData("CoreSingleLanguage", false)]
    [InlineData("Windows 11 Projeto", false)]
    [InlineData("Windows 11 Pro modificado", false)]
    [InlineData("ProfessionalWorkstation", true)]
    [InlineData("EDUCATIONN", true)]
    [InlineData("EnterpriseS", true)]
    [InlineData("IoTEnterpriseS", true)]
    [InlineData("windows 11 pro n", true)]
    public void ManagedPoliciesRecognizeOnlyKnownEditions(string? edition, bool expected)
    {
        foreach (var id in new[] { "ui-minimal-start-pins", "priv-disable-recall-snapshots" })
            Assert.Equal(expected, Catalog.SupportsBuild(Catalog.FindTweak(id).Help, 26100, 4770, edition));
    }

    [Theory]
    [InlineData("priv-hide-search-highlights", 19044, 1619, "Professional", false)]
    [InlineData("priv-hide-search-highlights", 19044, 1620, "Professional", true)]
    [InlineData("priv-hide-search-highlights", 22000, 1760, "Education", false)]
    [InlineData("priv-hide-search-highlights", 22000, 1761, "Education", true)]
    [InlineData("priv-disable-consumer-experiences", 26100, 4770, "ProfessionalEducation", false)]
    [InlineData("priv-disable-consumer-experiences", 26100, 4770, "Education", true)]
    [InlineData("priv-hide-windows-tips", 26100, 4770, "Professional", false)]
    [InlineData("priv-disable-bing-search", 19045, 1, "Enterprise", true)]
    [InlineData("priv-managed-edge-uninstall", 19045, 1, "ServerRdsh", true)]
    [InlineData("priv-managed-edge-uninstall", 22621, 9999, "Enterprise", false)]
    [InlineData("priv-managed-edge-uninstall", 22631, 1, "IoTEnterprise", false)]
    [InlineData("ui-show-file-extensions", 19045, -1, null, true)]
    public void EditionAndVersionRequirementsRemainLocalToEachTweak(
        string id, int build, int revision, string? edition, bool expected) =>
        Assert.Equal(expected, Catalog.SupportsBuild(Catalog.FindTweak(id).Help, build, revision, edition));

    [Theory]
    [InlineData("feature-netfx3")]
    [InlineData("capability-netfx3-payload")]
    [InlineData("cbs-netfx3-on-demand")]
    public void AllOfflineNetFx3IdentitiesStopBeforeBuild28000(string id)
    {
        var entry = Catalog.Packages.Single(p => p.Id == id);
        Assert.Equal(27999, entry.LastBuild);
        Assert.True(Catalog.SupportsBuild(entry.ReferenceHelp, 27999, 1, "Core"));
        Assert.False(Catalog.SupportsBuild(entry.ReferenceHelp, 28000, 1, "Professional"));
    }

    [Fact]
    public void FirstSignInKeepsTheSameCutoffAsTheProvisionedApp()
    {
        var app = Catalog.Packages.Single(p => p.Id == "appx-mixed-reality-portal");
        var help = app.ReferenceHelp with { Id = "first-sign-in-" + app.Id };
        Assert.Equal(22631, Catalog.LastBuildFor(help.Id));
        Assert.Equal(app.ReferenceHelp.Platforms, help.Platforms);
        Assert.True(Catalog.SupportsBuild(help, 22631));
        Assert.False(Catalog.SupportsBuild(help, 26100));
        Assert.Null(Catalog.LastBuildFor(help.Id + "-other"));
    }

    [Fact]
    public void ExportSeparatesRecallPolicyRequirementsFromTheOptionalFeature()
    {
        using var json = JsonDocument.Parse(Catalog.ExportJson());
        JsonElement Entry(string id) => json.RootElement.EnumerateArray().Single(e => e.GetProperty("Id").GetString() == id);
        var policy = Entry("priv-disable-recall-snapshots").GetProperty("PolicyRequirements");
        var version = Assert.Single(policy.GetProperty("Versions").EnumerateArray());
        Assert.Equal(26100, version.GetProperty("Build").GetInt32());
        Assert.Equal(3915, version.GetProperty("Revision").GetInt32());
        Assert.Contains(policy.GetProperty("Editions").EnumerateArray(), e => e.GetString() == "Pro");
        Assert.False(Entry("feature-recall").TryGetProperty("PolicyRequirements", out _));
    }
}
