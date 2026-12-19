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
        Assert.Contains("Erro DISM 87", found.Warning);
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
