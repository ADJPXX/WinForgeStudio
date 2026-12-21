using System.Text.Json;
using WinForge.Core;
using WinForge.KnowledgeBase;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class AllAppsTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("WinForge-AllApps-");
    public void Dispose() => directory.Delete(true);

    private sealed class FileDialogs(string path) : Dialogs
    {
        public List<string> Errors { get; } = [];
        public override string[] Open(string filter, bool many = false) => [path];
        public override string Save(string filter, string name) => Path.ChangeExtension(path, ".ps1");
        public override void Alert(string text) => Errors.Add(text);
    }

    private static StudioViewModel Model(Dialogs? dialogs = null)
    {
        var log = new ConsoleModel();
        return new StudioViewModel(new StudioSession(log), dialogs ?? new Dialogs(), log);
    }

    [Fact]
    public void EveryCatalogAppHasOneVisibleEntryWithOrWithoutAnImage()
    {
        var vm = Model();
        var all = Catalog.Packages.Where(p => p.Kind == "Appx").ToArray();
        Assert.Equal(all.Select(p => p.Id).Order(),
            vm.ComponentList.Select(c => Assert.IsType<PackageDefinition>(c.Item).Id).Order());
        Assert.Equal(AppExclusions.Options.Count, vm.ComponentList.Count(c => c.Available));
        Assert.Contains(vm.ComponentList, c => c.Group == "Appx" && !c.Available);
        var available = all.Select(p => new Component("Appx", p.Name + "_1.0.0.0_x64__abcde12345678",
            "Provisioned", true, "Dism")).ToArray();
        vm.SetInventory(new(new ImageAppInventory(available, [])));
        Assert.Equal(all.Length, vm.ComponentList.Count());
        Assert.All(vm.ComponentList, row =>
        {
            Assert.False(row.Available);
            Assert.IsType<Component>(row.Item);
        });
        Assert.Empty(vm.Review);
    }

    [Theory]
    [InlineData("whats app", "WhatsApp")]
    [InlineData("5319275A.WhatsAppDesktop", "WhatsApp")]
    [InlineData("creATIVE cloud EXPRESs", "Adobe Express")]
    [InlineData("adobe express", "Adobe Express")]
    [InlineData("linkedin", "LinkedIn")]
    [InlineData("spotifY", "Spotify")]
    public void NamesAliasesAndIdentitiesWorkWithoutAnImage(string search, string label)
    {
        var vm = Model();
        vm.AppFilter = search;
        var choice = Assert.Single(vm.ComponentList);
        Assert.Equal(label, choice.Label);
        Assert.Equal("FirstSignIn", choice.Group);
        Assert.Contains("Catálogo", choice.Hint);
        choice.Selected = true;
        vm.TogglePromotionsCommand.Execute(null);
        Assert.Same(choice, Assert.Single(vm.ComponentList, row => row.Selected));
        Assert.Single(vm.Review);
        Assert.Empty(vm.Components);
    }

    [Fact]
    public void ChoosingWhatsAppBeforeScanningKeepsTheFirstSignInActionSeparateFromOfflineRemoval()
    {
        var vm = Model();
        var first = vm.ComponentList.First();
        first.Selected = true;
        const string identity = "5319275A.WhatsAppDesktop_1.0.0.0_x64__abcde12345678";
        vm.SetInventory(new(new ImageAppInventory([new("Appx", identity, "Provisioned", false, identity)], [])));
        var found = Assert.Single(vm.ComponentList, c => c.Label == "WhatsApp");
        Assert.NotNull(found.SignInOption);
        Assert.Same(first, found.SignInOption);
        Assert.True(found.SignInOption.Selected);
        Assert.False(found.Selected);
        Assert.Equal("first-sign-in-appx-whatsapp", Assert.Single(vm.Review).Help.Id);
        vm.TogglePromotionsCommand.Execute(null);
        Assert.Single(vm.ComponentList, c => c.Selected).Selected = false;
        Assert.False(found.SignInOption.Selected);
        Assert.Empty(vm.Review);
    }

    [Fact]
    public void ShortcutsDoNotHideDistinctApplicationsOrGenerateDismOrSignInTargets()
    {
        var vm = Model();
        const string identity = "5319275A.WhatsAppDesktop_1.0.0.0_x64__abcde12345678";
        var names = new[] { identity, identity.Replace("abcde12345678", "abcde12345679"),
            "OEM.Other_2.0.0.0_x64__abcde12345678" };
        vm.SetInventory(new(new ImageAppInventory(names.Select(name =>
            new Component("Appx", name, "Provisioned", false, name)).ToArray(), [])
        {
            StartEntries = [
                new("5319275A.WhatsAppDesktop", "LayoutModification.json", "5319275A.WhatsAppDesktop_abcde12345678!App"),
                new("Adobe Express", "Adobe Express.url"), new("OEM.Browser", "Browser.lnk")
            ]
        }));
        Assert.Equal(2, vm.ComponentList.Count(c => c.Label == "WhatsApp" && c.Available));
        Assert.DoesNotContain(vm.ComponentList, c => c.Help.Id == "first-sign-in-appx-whatsapp");
        Assert.Contains(vm.ComponentList, c => c.Label == "OEM.Other");
        Assert.Contains(vm.ComponentList, c => c.Label == "Adobe Express" && c.Group == "FirstSignIn");
        Assert.Equal(3, vm.ComponentList.Count(c => c.Item is StartEntry));
        vm.KindIndex = 11;
        Assert.Equal(3, vm.ComponentList.Count());
        Assert.All(vm.ComponentList, row => Assert.False(row.Available));
        vm.AppFilter = "WhatsApp";
        var pin = Assert.Single(vm.ComponentList);
        Assert.Equal("WhatsApp", pin.Label);
        Assert.Contains("LayoutModification.json", pin.Help.Technical);
        vm.AppFilter = "";
        vm.KindIndex = 7;
        Assert.Equal(3, vm.ComponentList.Count());
        Assert.All(vm.ComponentList, row => Assert.IsType<Component>(row.Item));
        vm.KindIndex = 6;
        Assert.Equal("OEM.Other_abcde12345678", Assert.Single(vm.ComponentList, c => c.Group == "FirstSignInFamily").Item);
        Assert.Empty(vm.Review);
    }

    [Fact]
    public async Task ReportIsSearchableButIsolatedFromImageActionsEvenAfterARejectedImport()
    {
        string path = Path.Combine(directory.FullName, "WinForge.apps.json");
        var dialogs = new FileDialogs(path);
        var vm = Model(dialogs);
        vm.Page = 1;
        vm.ComponentList.First().Selected = true;
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new InstalledAppReport("WinForge.Apps.v1",
            [new("Appx", "5319275A.WhatsAppDesktop", "5319275A.WhatsAppDesktop", "1.2", ""),
             new("Start", "Adobe Express", "", "", ""), new("Win32", "Editor da VM", "", "1.5", "Fornecedor"),
             new("Provisioned", "Vendor.Unknown", "Vendor.Unknown", "", "")], ["Exemplo de leitura parcial."])));
        vm.ToggleInstalledCommand.Execute(null);
        await vm.LoadInstalledAppsCommand.ExecuteAsync(null);
        Assert.Empty(dialogs.Errors);
        Assert.True(vm.ShowInstalled);
        Assert.Contains("leitura parcial", vm.InstalledGuide.Risks);
        Assert.Equal(4, vm.ComponentList.Count());
        Assert.All(vm.ComponentList, c => Assert.False(c.Available));
        vm.AppFilter = "whats app";
        Assert.Equal("WhatsApp", Assert.Single(vm.ComponentList).Label);
        vm.Query = "Editor da VM";
        vm.GoToCommand.Execute(Assert.Single(vm.Results));
        Assert.True(vm.ShowInstalled);
        await File.WriteAllTextAsync(path, "{}");
        await vm.LoadInstalledAppsCommand.ExecuteAsync(null);
        Assert.Single(dialogs.Errors);
        Assert.Equal(4, vm.ComponentList.Count());
        vm.ToggleInstalledCommand.Execute(null);
        Assert.DoesNotContain(vm.ComponentList, c => c.Item is InstalledAppEntry);
        Assert.Empty(vm.Components);
        Assert.Equal("first-sign-in-appx-whatsapp", Assert.Single(vm.Review).Help.Id);
        await vm.CloseAsync();
    }

    [Fact]
    public async Task EmbeddedCollectorIsSavedOnlyOnRequestAndNeverOverwritesExistingFiles()
    {
        string path = Path.Combine(directory.FullName, "Export-WinForgeApps.ps1");
        var dialogs = new FileDialogs(path);
        var vm = Model(dialogs);
        await vm.SaveInventoryScriptCommand.ExecuteAsync(null);
        Assert.Empty(dialogs.Errors);
        string script = await File.ReadAllTextAsync(path);
        Assert.Contains("WinForge.Apps.v1", script);
        Assert.Contains("Get-AppxPackage", script);
        Assert.Contains("Get-StartApps", script);
        await File.WriteAllTextAsync(path, "conteúdo anterior");
        await Assert.ThrowsAsync<IOException>(() => UserFiles.SaveInventoryScriptAsync(path, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => UserFiles.SaveInventoryScriptAsync(path + ".cmd", default));
        Assert.Equal("conteúdo anterior", await File.ReadAllTextAsync(path));
        Assert.Single(directory.GetFiles());
        await vm.CloseAsync();
    }
}
