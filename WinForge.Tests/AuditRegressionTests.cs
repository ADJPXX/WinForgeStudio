using WinForge.Core;
using WinForge.KnowledgeBase;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class AuditRegressionTests
{
    [Fact]
    public void ExtendedPathsCannotHideAConflictingMountOrImage()
    {
        var row = new MountedWim(@"\\?\C:\Jobs\Mount", @"\\?\C:\Jobs\Original\install.wim", 1, "OK");
        Assert.Same(row, MediaEngine.FindOwned([row], @"C:\Jobs\Mount\", @"C:\Jobs\Original\install.wim", 1));
        Assert.Throws<InvalidDataException>(() => MediaEngine.FindOwned([row], @"C:\Jobs\Mount", @"C:\Other.wim", 1));
        Assert.True(MediaEngine.SamePath(@"\\?\UNC\host\Folder\file.wim", @"\\host\folder\file.wim"));
        Assert.False(MediaEngine.SamePath(row.Image, @"C:\Jobs\Original\install2.wim"));
    }

    [Theory]
    [InlineData("""{"Version":1,"Version":2}""")]
    [InlineData("""{"Setup":{"Partition":false,"Parti\u0074ion":true}}""")]
    [InlineData("""{"Tweaks":{"service-spooler":2,"service-spooler":4}}""")]
    [InlineData("""{"Tweaks":{"onedrive":0,"priv-remove-onedrive":0}}""")]
    [InlineData("""{"Drivers":[{"Path":"C:\\*.inf","Boot":true}]}""")]
    [InlineData("""{"Components":[{"Name":"First","Kind":"Feature","Name":"Second"}]}""")]
    public void AmbiguousProfileIsRejectedBeforeApplyingAnyOption(string json) =>
        Assert.Throws<InvalidDataException>(() => StudioProfile.Load(json));

    [Fact]
    public void DuplicateAliasesCannotBeSavedEither()
    {
        var profile = new StudioProfile { Tweaks = { ["onedrive"] = 0, ["priv-remove-onedrive"] = 0 } };
        Assert.Throws<InvalidDataException>(() => profile.Save());
    }

    [Fact]
    public void OnlyChangesToInstallRequireAnIntermediateWim()
    {
        var profile = new StudioProfile { Esd = true, NoPrompt = true };
        Assert.False(StudioSession.NeedsInstallMount(profile, 0));
        profile.Drivers.Add(new(@"C:\drivers", true, false));
        Assert.False(StudioSession.NeedsInstallMount(profile, 0));
        Assert.True(StudioSession.NeedsInstallMount(profile, 1));
        profile.Drivers.Add(new(@"C:\drivers2", false, true));
        Assert.True(StudioSession.NeedsInstallMount(profile, 0));
        Assert.True(StudioSession.NeedsInstallMount(new() { Updates = [@"C:\Update.cab"] }, 0));
        Assert.True(StudioSession.NeedsInstallMount(new() { Components = [new("Feature", "NetFx3", true)] }, 0));
    }

    [Fact]
    public async Task CancellationAfterWritingTheTemporaryFilePreservesExistingLog()
    {
        var dir = Directory.CreateTempSubdirectory("WinForgeLog-");
        try
        {
            var path = Path.Combine(dir.FullName, "relatório.log");
            await File.WriteAllTextAsync(path, "anterior");
            using var cancel = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UserFiles.ReplaceAsync(path, (stream, token) =>
            {
                stream.WriteByte(10);
                cancel.Cancel();
                return Task.CompletedTask;
            }, cancel.Token));
            Assert.Equal("anterior", await File.ReadAllTextAsync(path));
            Assert.Single(dir.GetFiles());
            await UserFiles.ExportLogAsync(path, ["Etapa 1", "Ação concluída"], default);
            Assert.Equal(new[] { "Etapa 1", "Ação concluída" }, await File.ReadAllLinesAsync(path));
            Assert.Single(dir.GetFiles());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("origem.iso")]
    [InlineData("perfil.json")]
    [InlineData("origem.iso:oculto.log")]
    public async Task LogCannotOverwriteOtherFileTypes(string name)
    {
        var dir = Directory.CreateTempSubdirectory("WinForgeLog-");
        try
        {
            var path = Path.Combine(dir.FullName, name);
            await Assert.ThrowsAsync<InvalidDataException>(() => UserFiles.ExportLogAsync(path, ["texto"], default));
            Assert.Empty(dir.GetFiles());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("Printing-Foundation-Features")]
    [InlineData("Printing-Foundation-InternetPrinting-Client")]
    public void PrintingFeaturesAreDistinctFromEssentialFoundationPackages(string name)
    {
        var item = new Component("Feature", name, "Disabled", false, "");
        Assert.False(DismCommands.Protected(item));
        Assert.Contains("/FeatureName:" + name, DismCommands.Change("mount", item, true, false));
        Assert.True(DismCommands.Protected(item with { Locked = true }));
        Assert.True(DismCommands.Protected(item with { State = "Enable Pending" }));
        Assert.True(DismCommands.Protected(item with { Name = name + "-Extra" }));
        Assert.True(DismCommands.Protected(new("Package", "Microsoft-Windows-Foundation-Package~abc", "Installed", false, "")));
    }

    [Theory]
    [InlineData(19044, false)]
    [InlineData(19045, true)]
    [InlineData(22000, false)]
    [InlineData(22621, false)]
    [InlineData(22631, true)]
    [InlineData(26100, true)]
    public void ManagedEdgePolicyRespectsTheCatalogBuildRange(int build, bool expected) =>
        Assert.Equal(expected, Catalog.SupportsBuild(Catalog.FindTweak("priv-managed-edge-uninstall").Help, build));

    [Fact]
    public async Task SearchCacheFollowsInventoryReplacementAndDistinguishesLanguageVariants()
    {
        var log = new ConsoleModel();
        await using var session = new StudioSession(log);
        var vm = new StudioViewModel(session, new Dialogs(), log);
        Component Language(string lang)
        {
            var name = "Language.OCR~~~" + lang + "~0.0.1.0";
            return new("Capability", name, "Installed", false, "/Remove-Capability /CapabilityName:" + name);
        }
        vm.SetInventory(new(new([], []), [Language("en-US"), Language("pt-BR")]));
        vm.Query = "OCR~~~pt-BR";
        var match = Assert.Single(vm.Results);
        Assert.Contains("pt-BR", match.Section);
        vm.GoToCommand.Execute(match);
        Assert.Same(match.Help, vm.Inspector);
        Assert.Contains("pt-BR", vm.ComponentList.Single(c => ReferenceEquals(c.Help, match.Help)).Hint);
        vm.Query = "OCR~~~pt-BR";
        Assert.Single(vm.Results);
        vm.SetInventory(new(new([], []), [Language("en-US")]));
        Assert.Empty(vm.Results);
        vm.Query = "OCR~~~en-US";
        Assert.Single(vm.Results);
    }

    [Fact]
    public async Task AccentsAndCaseDoNotChangeSearchAndServicePreviewDoesNotBecomeStale()
    {
        var log = new ConsoleModel();
        await using var session = new StudioSession(log);
        var vm = new StudioViewModel(session, new Dialogs(), log);
        vm.Query = "CÂMERA";
        var expected = vm.Results.ToArray();
        Assert.NotEmpty(expected);
        vm.Query = "camera";
        Assert.Equal(expected, vm.Results);
        vm.Query = "spooler";
        var entry = vm.Services.Single(s => s.Help.Id == "service-spooler");
        Assert.Contains(vm.Results, r => ReferenceEquals(r.Help, entry.Help));
        entry.Mode = 0;
        Assert.Contains(vm.Results, r => ReferenceEquals(r.Help, entry.Help) && r.Help.Technical.Contains("REG_DWORD 2"));
    }
}
