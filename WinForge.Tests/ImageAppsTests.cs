using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.Tests;

public sealed class ImageAppsTests : IDisposable
{
    private const string Copilot = "Microsoft.Copilot_1.2408.10.0_neutral_~_8wekyb3d8bbwe";
    private const string Clipchamp = "Clipchamp.Clipchamp_4.0.8.0_x64__yxz26nhyzhsrt";
    private const string OneDrive = "Microsoft.OneDriveSync_242.0.1.0_x86__8wekyb3d8bbwe";
    private const string NoApps = "No provisioned Appx packages found.\r\nThe operation completed successfully.";
    private readonly string mount = Directory.CreateTempSubdirectory("WinForge-edicao-").FullName;

    public void Dispose() => Directory.Delete(mount, true);

    private string Write(string relative, string content)
    {
        var path = Path.Combine(mount, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task FailedAppxQueryStillFindsTheDesktopInstallerWithoutInventingPackages()
    {
        const string relative = @"Windows\System32\OneDriveSetup.exe";
        Write(relative, "amostra");
        var found = await ImageAppInventory.InspectAsync(mount,
            _ => Task.FromException<string>(new AppxQueryException("Erro DISM 87.")), default);
        Assert.Equal(relative, Assert.Single(found.OneDriveInstallers));
        Assert.Empty(found.Apps);
        Assert.True(found.AppxIncomplete);
        Assert.Contains("Erro DISM 87", found.Warning);
    }

    [Fact]
    public async Task MissingDismFooterKeepsVisiblePackagesWithoutProvingOtherPackagesAbsent()
    {
        var inventory = await ImageAppInventory.InspectAsync(mount,
            _ => Task.FromResult($"PackageName : {Copilot}"), default);
        Assert.Equal(Copilot, Assert.Single(inventory.Apps).Name);
        Assert.True(inventory.AppxIncomplete);
        Assert.NotNull(inventory.Warning);
    }

    [Fact]
    public async Task StartShortcutsSurviveAnIncompleteDismScanWithoutGivingPermissionToRemove()
    {
        const string link = @"ProgramData\Microsoft\Windows\Start Menu\Programs\Oferta WhatsApp.lnk";
        Write(link, "");
        var inventory = await ImageAppInventory.InspectAsync(mount,
            _ => Task.FromException<string>(new AppxQueryException("Consulta incompleta")), default);
        Assert.Equal(new StartEntry("Oferta WhatsApp", link), Assert.Single(inventory.StartEntries));
        Assert.Empty(inventory.Apps);
        Assert.Empty(AppExclusions.ObservedFamilies(inventory));
        Assert.Contains("Consulta incompleta", inventory.Warning);
    }

    [Fact]
    public async Task ProcessFailuresAndCancellationCannotBeTurnedIntoPartialScans()
    {
        await Assert.ThrowsAsync<IOException>(() => ImageAppInventory.InspectAsync(mount,
            _ => Task.FromException<string>(new IOException("Falha no processo.")), default));
        using var source = new CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageAppInventory.InspectAsync(mount,
            _ => Task.FromException<string>(new AppxQueryException("DISM interrompido.")), source.Token));
    }

    [Fact]
    public void ActualFullNamesReachTheInspectorAndRemovalCommand()
    {
        var result = ImageAppInventory.Read(mount, $"""
            Deployment Image Servicing and Management tool
            Version: 10.0.26100.1
            Image Version: 10.0.26200.1

            DisplayName : Microsoft.Copilot
            Version : 1.2408.10.0
            Architecture : neutral
            ResourceId : ~
            PackageName : {Copilot}
            Regions : all

            Display Name : Clipchamp.Clipchamp
            Package Name : {Clipchamp}
            DisplayName : Microsoft.OneDriveSync
            PackageName : {OneDrive}
            The operation completed successfully.
            """, default);
        Assert.Null(result.Warning);
        Assert.Empty(result.OneDriveInstallers);
        Assert.Empty(result.StagedApps);
        Assert.Equal([Copilot, Clipchamp, OneDrive], result.Apps.Select(c => c.Name));
        Assert.Equal(["Microsoft Copilot", "Clipchamp", "Integração do OneDrive"],
            result.Apps.Select(c => Catalog.Package(c.Kind, c.Name, c.Technical).Title));
        foreach (var app in result.Apps)
        {
            Assert.Equal("Appx", app.Kind);
            Assert.Equal("Provisioned", app.State);
            Assert.False(app.Locked);
            Assert.Contains("/PackageName:" + app.Name, app.Technical);
            Assert.Contains("/PackageName:" + app.Name, DismCommands.Change(mount, app, false, false));
        }
    }

    [Fact]
    public void DifferencesInSpacingCaseAndLanguageDoNotChangeTheOriginalIdentity()
    {
        var apps = DismFormat.Components("Appx",
            $"\uFEFFPackage\tFull Name: {Copilot}\r\npackagename: {Copilot.ToUpperInvariant()}\n" +
            $"Nome do pacote : {Clipchamp}\nPackageName : Microsoft.WindowsStore_1.0.0.0_arm64__8wekyb3d8bbwe").ToArray();
        Assert.Equal(3, apps.Length);
        Assert.Equal(Copilot, apps[0].Name);
        Assert.Equal(Clipchamp, apps[1].Name);
        Assert.True(apps[2].Locked);
    }

    [Theory]
    [InlineData("")]
    [InlineData("The operation completed successfully.")]
    [InlineData("DisplayName: Microsoft.Copilot")]
    [InlineData("DisplayName: Microsoft.Copilot\nPackageName: Microsoft.Copilot")]
    [InlineData("PackageName: Microsoft.Copilot_8wekyb3d8bbwe")]
    [InlineData("PackageName: Microsoft.Copilot_1.2.3.4_x64__8wekyb3d8bbwe /Online")]
    [InlineData("PackageName: Microsoft.Copilot_1.2.3.4_x64__8wekyb3d8bbwe\\path")]
    [InlineData("PackageName: Foo_1.0.0.0_unknown__8wekyb3d8bbwe")]
    [InlineData("PackageName: Foo_1.0.65536.0_arm__8wekyb3d8bbwe")]
    [InlineData("PackageName: Foo_1.0.0_neutral_~_8wekyb3d8bbwe")]
    [InlineData("PackageName: Foo_1.0.0.0_neutral_~_abc")]
    [InlineData("Package Identity : Microsoft-Copilot~31bf3856ad364e35~amd64~~1.0.2.3")]
    [InlineData("No provisioned Appx packages found.")]
    public void AnUnreadableReportIsNotAnEmptyVerifiedEdition(string text)
    {
        var result = ImageAppInventory.Read(mount, text, default);
        Assert.Empty(result.Apps);
        Assert.NotNull(result.Warning);
        Assert.Throws<InvalidDataException>(() => DismFormat.Components("Appx", text).ToArray());
    }

    [Fact]
    public void IncompleteListingIsVisibleForReviewButRejectedWhenServicing()
    {
        string listing = $"DisplayName: Microsoft.Copilot\nPackageName: {Copilot}\nDisplayName: Clipchamp.Clipchamp";
        var result = ImageAppInventory.Read(mount, listing, default);
        Assert.Equal(Copilot, Assert.Single(result.Apps).Name);
        Assert.NotNull(result.Warning);
        Assert.Throws<InvalidDataException>(() => DismFormat.Components("Appx", listing).ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void DesktopInstallerIsIndependentOfProvisioning(bool system32, bool sysWow64)
    {
        const string native = @"Windows\System32\OneDriveSetup.exe";
        const string wow = @"Windows\SysWOW64\OneDriveSetup.exe";
        if (system32) Write(native, "Win32");
        if (sysWow64) Write(wow, "Win32");
        Write(@"Windows\Temp\OneDriveSetup.exe", "Temp");
        var result = ImageAppInventory.Read(mount, NoApps, default);
        Assert.Empty(result.Apps);
        Assert.Null(result.Warning);
        Assert.Equal(system32, result.OneDriveInstallers.Contains(native));
        Assert.Equal(sysWow64, result.OneDriveInstallers.Contains(wow));
        Assert.All(result.OneDriveInstallers, p => Assert.Equal("Win32", File.ReadAllText(Path.Combine(mount, p))));
    }

    private static string Manifest(string name) => $"""
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
          <Identity Name="{name}" Version="4.0.8.0" ProcessorArchitecture="x64" Publisher="CN=Test" />
          <Applications><Application Id="App" /></Applications>
        </Package>
        """;

    [Fact]
    public void MatchingManifestHasReadOnlyEvidenceAndReleasesTheFile()
    {
        string file = Write($@"Program Files\WindowsApps\{Clipchamp}\AppxManifest.xml", Manifest("Clipchamp.Clipchamp"));
        var result = ImageAppInventory.Read(mount, $"PackageName : {Copilot}", default);
        Assert.Equal(Copilot, Assert.Single(result.Apps).Name);
        Assert.Equal(Clipchamp, Assert.Single(result.StagedApps));
        Assert.Null(result.Warning);
        var provisioned = ImageAppInventory.Read(mount,
            "PackageName: Clipchamp.Clipchamp_4.0.8.0_neutral_~_yxz26nhyzhsrt", default);
        Assert.Empty(provisioned.StagedApps);
        using var exclusive = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    [Fact]
    public void OnlyDeclaredApplicationsCanAppearAsStagedEvidence()
    {
        string path = $@"Program Files\WindowsApps\{Clipchamp}\AppxManifest.xml";
        string valid = Manifest("Clipchamp.Clipchamp");
        Write(path, valid.Replace("Applications", "Properties"));
        Assert.Empty(ImageAppInventory.Read(mount, NoApps, default).StagedApps);
        Write(path, valid.Replace(" Id=\"App\"", ""));
        Assert.Empty(ImageAppInventory.Read(mount, NoApps, default).StagedApps);
    }

    [Fact]
    public void UntrustedManifestCannotHideConfirmedAppsOrIntroduceExtraRemovalTargets()
    {
        string path = $@"Program Files\WindowsApps\{Clipchamp}\AppxManifest.xml";
        Write(path, Manifest("Microsoft.Copilot"));
        Write($@"Program Files\WindowsApps\Additional\{Clipchamp}\AppxManifest.xml", Manifest("Clipchamp.Clipchamp"));
        Assert.Empty(ImageAppInventory.Read(mount, NoApps, default).StagedApps);
        Write(path, "<!DOCTYPE Package [<!ENTITY invalid 'test'>]>" + Manifest("Clipchamp.Clipchamp"));
        var result = ImageAppInventory.Read(mount, $"PackageName : {Copilot}", default);
        Assert.Equal(Copilot, Assert.Single(result.Apps).Name);
        Assert.Empty(result.StagedApps);
        Assert.NotNull(result.Warning);
        Assert.True(result.StagedIncomplete);
        Assert.False(result.AppxIncomplete);
    }

    [Fact]
    public void UnknownAppAndSystemManifestsRemainSeparateFromDismRemovalTargets()
    {
        const string vendor = "Fabrikam.PhotoStudio_4.0.8.0_x64__a1b2c3d4e5f6g";
        const string host = "Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy";
        string file = Write($@"Program Files\WindowsApps\{vendor}\AppxManifest.xml", Manifest("Fabrikam.PhotoStudio"));
        string system = Write($@"Windows\SystemApps\{host}\AppxManifest.xml", Manifest("Microsoft.Windows.StartMenuExperienceHost"));
        var result = ImageAppInventory.Read(mount, "PackageName: " + Copilot, default);
        Assert.Null(result.Warning);
        Assert.Equal(Copilot, Assert.Single(result.Apps).Name);
        Assert.Equal(vendor, Assert.Single(result.StagedApps));
        Assert.Equal(host, Assert.Single(result.SystemApps));
        using var appLock = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var hostLock = File.Open(system, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(appLock.Length > 0 && hostLock.Length > 0);
    }

    [Fact]
    public void DeduplicationFollowsPublisherAndFamilyInsteadOfLanguageArchitectureOrTitle()
    {
        const string vendor = "Fabrikam.PhotoStudio";
        const string second = "Fabrikam.PhotoStudio_4.0.8.0_x64__b1c2d3e4f5g6h";
        Write($@"Windows\SystemApps\{vendor}_a1b2c3d4e5f6g\AppxManifest.xml", Manifest(vendor));
        Write($@"Program Files\WindowsApps\{vendor}_4.0.8.0_x64__a1b2c3d4e5f6g\AppxManifest.xml", Manifest(vendor));
        Write($@"Program Files\WindowsApps\{second}\AppxManifest.xml", Manifest(vendor));
        var listed = ImageAppInventory.Read(mount, $"PackageName: {vendor}_5.0.0.1_neutral_~_A1B2C3D4E5F6G", default);
        Assert.Single(listed.Apps);
        Assert.Empty(listed.SystemApps);
        Assert.Equal(second, Assert.Single(listed.StagedApps));
        var unlisted = ImageAppInventory.Read(mount, NoApps, default);
        Assert.Empty(unlisted.Apps);
        Assert.Equal(vendor + "_a1b2c3d4e5f6g", Assert.Single(unlisted.SystemApps));
        Assert.Equal(second, Assert.Single(unlisted.StagedApps));
    }

    [Theory]
    [InlineData("Framework", "true")]
    [InlineData("ResourcePackage", "1")]
    public void ResourcesAndSharedFrameworksAreNotReportedAsApplications(string flag, string value)
    {
        string xml = Manifest("Fabrikam.Runtime").Replace("<Applications>",
            $"<Properties><{flag}>{value}</{flag}></Properties><Applications>");
        Write(@"Program Files\WindowsApps\Fabrikam.Runtime_4.0.8.0_x64__a1b2c3d4e5f6g\AppxManifest.xml", xml);
        Write(@"Windows\SystemApps\Fabrikam.Runtime_a1b2c3d4e5f6g\AppxManifest.xml", xml);
        Write(@"Program Files\WindowsApps\Fabrikam.Language_4.0.8.0_x64_pt-BR_a1b2c3d4e5f6g\AppxManifest.xml",
            Manifest("Fabrikam.Language"));
        var result = ImageAppInventory.Read(mount, NoApps, default);
        Assert.Empty(result.SystemApps);
        Assert.Empty(result.StagedApps);
    }

    [Fact]
    public void SystemFolderMustIdentifyAValidDeclaredApplication()
    {
        Write(@"Windows\SystemApps\ShellExperienceHost_cw5n1h2txyewy\AppxManifest.xml",
            Manifest("Microsoft.Windows.ShellExperienceHost"));
        Write(@"Windows\SystemApps\Fabrikam.Fake_cw5n1h2txyewy\AppxManifest.xml", Manifest("Fabrikam.Different"));
        Write(@"Windows\SystemApps\Fabrikam.Version_cw5n1h2txyewy\AppxManifest.xml",
            Manifest("Fabrikam.Version").Replace("4.0.8.0", "1.0.70000.0"));
        Write(@"Windows\SystemApps\Fabrikam.Missing_cw5n1h2txyewy\Another.xml", Manifest("Fabrikam.Missing"));
        Write(@"Windows\SystemApps\Fabrikam.DTD_cw5n1h2txyewy\AppxManifest.xml",
            "<!DOCTYPE Package [<!ENTITY invalid 'test'>]>" + Manifest("Fabrikam.DTD"));
        Write($@"Program Files\WindowsApps\{Clipchamp}\AppxManifest.xml", Manifest("Clipchamp.Clipchamp"));
        var found = ImageAppInventory.Read(mount, NoApps, default);
        Assert.Equal("ShellExperienceHost_cw5n1h2txyewy", Assert.Single(found.SystemApps));
        Assert.Contains("SystemApps", found.Warning);
        Assert.False(found.AppxIncomplete);
        Assert.False(found.StagedIncomplete);
        Assert.Empty(found.Apps);
        Assert.Equal(Clipchamp, Assert.Single(found.StagedApps));
    }

    [Fact]
    public async Task FailedDismListingStillReportsValidatedFilesWithoutClaimingProvisioning()
    {
        Write(@"Windows\SystemApps\Fabrikam.App_a1b2c3d4e5f6g\AppxManifest.xml", Manifest("Fabrikam.App"));
        Write(@"Program Files\WindowsApps\Fabrikam.Chat_4.0.8.0_x64__a1b2c3d4e5f6g\AppxManifest.xml", Manifest("Fabrikam.Chat"));
        var found = await ImageAppInventory.InspectAsync(mount,
            _ => Task.FromException<string>(new AppxQueryException("Falha simulada.")), default);
        Assert.Contains("Falha simulada.", found.Warning);
        Assert.Empty(found.Apps);
        Assert.Single(found.SystemApps);
        Assert.Single(found.StagedApps);
    }

    [Fact]
    public void QueriesAreIsolatedDeduplicatedAndRestrictedToKnownTypes()
    {
        var apps = Assert.Single(MediaEngine.QueriesFor(["Appx", "Appx"]));
        Assert.Equal("/Get-ProvisionedAppxPackages", apps.Query);
        Assert.Equal(["/Get-Capabilities", "/Get-Features", "/Get-Packages"],
            MediaEngine.QueriesFor(["Feature", "Capability", "Package"]).Select(q => q.Query));
        Assert.Throws<InvalidDataException>(() => MediaEngine.QueriesFor(["Appx", "/Online"]));
        Assert.Throws<InvalidDataException>(() => MediaEngine.QueriesFor([]));
    }

    [Fact]
    public async Task RequiresOwnedMountAndHonorsCancellationBeforeDism()
    {
        var engine = new MediaEngine();
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.AppsAsync(mount, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.OtherComponentsAsync(mount, default));
        var canceled = new CancellationToken(true);
        await engine.RunMountedWorkAsync(mount, async (dir, _) =>
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.AppsAsync(dir, canceled));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.OtherComponentsAsync(dir, canceled));
        }, default);
        Assert.ThrowsAny<OperationCanceledException>(() => ImageAppInventory.Read(mount, NoApps, canceled));
    }
}
