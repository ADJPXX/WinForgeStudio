using System.Text.Json;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.Tests;

public sealed class BuildReportTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("WinForgeReport-");
    private readonly List<string> warnings = [];
    public void Dispose() => root.Delete(recursive: true);

    private Product Output(string extension)
    {
        string path = Path.Combine(root.FullName, "PrivadoSaida" + extension);
        File.WriteAllBytes(path, [1, 2, 3]);
        return new(path, new string('A', 64));
    }

    private Task<Product> Publish(Product output, BuildReport report, StudioProfile profile, params Software[] apps)
    {
        Edition[] selected =
        [
            new(6, "PrivadoEdicao", "10.0.26100.1", "x64", 300) { EditionId = "Professional" },
            new(2, "Windows 11 Home", "10.0.26100.1", "x64", 200) { EditionId = "Core" }
        ];
        var source = new ImageSource("PrivadoOrigem.iso", "install.wim", null, selected, []) { OriginalBytes = 500 };
        var tweaks = profile.Resolve();
        var exclusions = AppExclusions.Resolve(profile.FirstSignInApps);
        var edits = tweaks.SelectMany(t => t.Edits).Concat(Provision.InstallEdits(profile.Setup))
            .Concat(exclusions.Length > 0 ? new[] { AppExclusions.RunOnce } : []).ToArray();
        return report.PublishAsync(output, source, selected, new(profile, 6, [2], 1, false, output.Path),
            tweaks, edits, Provision.BootEdits(profile.Setup), apps, exclusions,
            output.Path.EndsWith(".iso") ? IsoWriter.Oscdimg : null, warnings.Add);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueuePreviewExplainsDependenciesAndHidesCustomArguments(bool cleanup)
    {
        var package = Provision.Catalog.First(a => a.Source.StartsWith("winget:"));
        var profile = new StudioProfile
        {
            Apps = [new(package.Source, "", "/token=privado")],
            Setup = new() { CleanupInstallers = cleanup }
        };
        var preview = StudioSession.AutomationPreview(profile, "x64");
        Assert.DoesNotContain("privado", preview);
        Assert.Contains("argumentos personalizados ocultos", preview);
        Assert.Contains("--skip-dependencies", preview);
        Assert.Contains("Limpeza após sucesso de toda a fila • " + (cleanup ? "sim" : "não"), preview);
        Assert.Equal("/token=privado", profile.Apps.Single().Arguments);
    }

    [Theory]
    [InlineData(".wim")]
    [InlineData(".esd")]
    public async Task DirectExportKeepsIndexOrderSizeDigestAndStageTimes(string extension)
    {
        var output = Output(extension);
        var report = new BuildReport();
        report.EndStage("Validation");
        report.EndStage("Export");
        var result = await Publish(output, report, new());
        Assert.Empty(warnings);
        Assert.Equal(output.Path + ".report.json", result.ReportPath);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(result.ReportPath!));
        var data = json.RootElement;
        Assert.Equal(500, data.GetProperty("Source").GetProperty("Bytes").GetInt64());
        var after = data.GetProperty("Output");
        Assert.Equal(3, after.GetProperty("Bytes").GetInt64());
        Assert.Equal(output.Hash, after.GetProperty("Sha256").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("Writer").ValueKind);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("IsoMastering").ValueKind);
        Assert.Equal(new[] { 6, 2 }, data.GetProperty("Editions").EnumerateArray().Select(e => e.GetProperty("SourceIndex").GetInt32()));
        var stages = data.GetProperty("StagesMs").EnumerateObject().ToArray();
        Assert.Equal(new[] { "Validation", "Export" }, stages.Select(s => s.Name));
        Assert.Equal(data.GetProperty("DurationMs").GetInt64(), stages.Sum(s => s.Value.GetInt64()));
        Assert.Empty(data.GetProperty("Queue").EnumerateArray());
    }

    [Fact]
    public async Task FinalInventoryCatchesReenabledParentAndSeparatesPendingBootFromVerifiedChanges()
    {
        const string parent = "Printing-Foundation-Features";
        const string child = "Printing-Foundation-InternetPrinting-Client";
        const string ssh = "OpenSSH.Client~~~~0.0.1.0";
        ComponentChange[] plan = [new("Feature", parent, false), new("Feature", child, true), new("Capability", ssh, false)];
        const string success = "\nThe operation completed successfully.\r\n";
        string listing = $"Feature Name : {parent}\nState : Enabled\nFeature Name : {child}\nState : Enabled";
        Assert.Throws<InvalidDataException>(() => DismFormat.Components("Feature", listing, true).ToArray());
        var both = DismFormat.Components("Feature", listing + success, true).ToArray();
        var error = Assert.Throws<InvalidDataException>(() => StudioSession.VerifyFeatureStates(plan, both));
        Assert.Contains(parent, error.Message);
        var feature = both[0] with { State = "Disabled with Payload Removed" };
        var pending = both[1] with { State = "Enable Pending" };
        var capability = DismFormat.Components("Capability", $"Capability Identity : {ssh}\nState : Not Present" + success, true).Single();
        Assert.Throws<InvalidDataException>(() => StudioSession.VerifyFeatureStates(plan, [feature, pending]));
        Assert.Throws<InvalidDataException>(() => StudioSession.VerifyFeatureStates(plan,
            [feature, pending, capability with { State = "Install Pending" }]));
        var report = new BuildReport
        {
            Applied = plan,
            FeatureStates = StudioSession.VerifyFeatureStates(plan, [feature, pending, capability])
        };
        var result = await Publish(Output(".wim"), report, new() { Components = plan.ToList() });
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(result.ReportPath!));
        var rows = json.RootElement.GetProperty("Applied").GetProperty("Components");
        Assert.Equal("StateVerified", rows[0].GetProperty("Result").GetString());
        Assert.Equal("PendingBoot", rows[1].GetProperty("Result").GetString());
        Assert.Equal("Not Present", rows[2].GetProperty("FinalState").GetString());
    }

    [Theory]
    [InlineData(true, "SetupComplete")]
    [InlineData(false, "FirstLogonCommands")]
    public async Task OnlyAppliedOfflineChangesAreCountedAndFutureActionsStayScheduled(bool complete, string trigger)
    {
        var profile = new StudioProfile
        {
            Setup = new() { UserName = "PrivadoUsuario", Password = "PrivadoSenha", ComputerName = "PrivadoPC",
                SetupComplete = complete, BypassTPMCheck = true },
            Tweaks = new() { ["power-ultimate-performance"] = 0, ["service-diagtrack"] = 3, ["ui-minimal-start-pins"] = 0 },
            Components = [new("Feature", "NetFx3", true)],
            FirstSignInApps = ["appx-whatsapp", "appx-spotify"],
            Drivers = [new(@"C:\PrivadoDriver", true, false)],
            Updates = [@"C:\PrivadoUpdate.msu"]
        };
        var report = new BuildReport
        {
            Applied = [profile.Components[0], new("Appx", "SpotifyAB.SpotifyMusic_1.0.0.0_x64__zpdnekdrzrea0", false)],
            SetupWarnings = ["PrivadoEdicao • OOBE não homologado para conta local.", "PrivadoTextoLivre"]
        };
        report.Mastering.Record("Oscdimg", TimeSpan.FromMilliseconds(10.5));
        report.Mastering.Record("UdfVerifier", TimeSpan.FromMilliseconds(2));
        report.Mastering.Record("SHA-256", TimeSpan.FromMilliseconds(0.25));
        report.Mastering.Bytes(3, 3);
        var remote = Provision.Catalog[0] with { Arguments = "PrivadoArgs" };
        var local = new Software("PrivadoLocal.exe", @"C:\PrivadoLocal.exe", "PrivadoFlags", new string('B', 64), remote.Help);
        var result = await Publish(Output(".iso"), report, profile, local, remote);
        Assert.Empty(warnings);
        string content = await File.ReadAllTextAsync(result.ReportPath!);
        Assert.DoesNotContain("Privado", content);
        Assert.DoesNotContain("Arguments", content);
        Assert.DoesNotContain("Password", content);
        Assert.DoesNotContain("powercfg.exe", content);
        using var json = JsonDocument.Parse(content);
        var data = json.RootElement;
        Assert.Equal("Oscdimg", data.GetProperty("Output").GetProperty("Writer").GetString());
        var phases = data.GetProperty("IsoMastering");
        Assert.Equal("Oscdimg", phases.GetProperty("Writer").GetString());
        Assert.False(phases.GetProperty("Retry0xC0AAB138").GetBoolean());
        Assert.Equal(3, phases.GetProperty("WrittenBytes").GetInt64());
        Assert.Equal(0.25, phases.GetProperty("PhasesMs").GetProperty("SHA-256").GetDouble());
        Assert.False(phases.GetProperty("PhasesMs").TryGetProperty("AddTree", out _));
        Assert.Contains(data.GetProperty("CompatibilityWarnings").EnumerateArray(), w => w.GetString()!.Contains("ui-minimal-start-pins"));
        var applied = data.GetProperty("Applied");
        Assert.Equal(3, applied.GetProperty("Services")[0].GetProperty("Start").GetInt32());
        Assert.Equal("BypassTPMCheck", applied.GetProperty("Registry").GetProperty("Boot")[0].GetProperty("Name").GetString());
        Assert.True(applied.GetProperty("Components")[1].GetProperty("Conditional").GetBoolean());
        var signIn = data.GetProperty("FirstSignIn");
        Assert.Equal("NotProvisioned", signIn[0].GetProperty("Offline").GetString());
        Assert.Equal("RemovalVerified", signIn[1].GetProperty("Offline").GetString());
        Assert.All(signIn.EnumerateArray(), a => Assert.Equal("Scheduled", a.GetProperty("RunOnce").GetString()));
        var queue = data.GetProperty("Queue").EnumerateArray().ToArray();
        Assert.Equal(new[] { "PowerCfg", "PowerCfg", "Installer", "Installer" }, queue.Select(j => j.GetProperty("Kind").GetString()));
        Assert.Equal(new[] { 1, 2, 3, 4 }, queue.Select(j => j.GetProperty("Order").GetInt32()));
        Assert.Equal(remote.Name, queue[3].GetProperty("Id").GetString());
        Assert.All(queue, j =>
        {
            Assert.Equal("Scheduled", j.GetProperty("Status").GetString());
            Assert.Equal(trigger, j.GetProperty("Trigger").GetString());
        });
    }

    [Fact]
    public async Task ExistingReportDoesNotChangeThePublishedFileOrReplaceAnotherReport()
    {
        var output = Output(".iso");
        var path = output.Path + ".report.json";
        await File.WriteAllTextAsync(path, "anterior");
        var result = await Publish(output, new(), new());
        Assert.Equal(output, result);
        Assert.Null(result.ReportPath);
        Assert.DoesNotContain("Privado", Assert.Single(warnings));
        Assert.Equal("anterior", await File.ReadAllTextAsync(path));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(output.Path));
        Assert.Empty(root.EnumerateFiles(".wf-*"));
    }
}
