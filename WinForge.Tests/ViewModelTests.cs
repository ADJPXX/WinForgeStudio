using WinForge.Core;
using WinForge.KnowledgeBase;
using WinForge.UI;

namespace WinForge.Tests;

public class ViewModelTests
{
    private static StudioViewModel NewModel()
    {
        var log = new ConsoleModel();
        return new StudioViewModel(new StudioSession(log), new Dialogs(), log);
    }

    [Theory]
    [InlineData("impressora", 3)]
    [InlineData("telemetria", 2)]
    [InlineData("Microsoft.XboxIdentityProvider", 1)]
    [InlineData("onedrive", 2)]
    [InlineData("7-Zip", 4)]
    [InlineData("BypassTPMCheck", 5)]
    public void SearchFindsExplanationsAndConsequencesEvenBeforeMounting(string text, int page)
    {
        var vm = NewModel();
        vm.Query = text;
        Assert.Equal(9, vm.View);
        var match = vm.Results.First(c => c.Page == page);
        vm.GoToCommand.Execute(match);
        Assert.Equal(match.Help, vm.Inspector);
        Assert.Equal(page, vm.View);
        Assert.Empty(vm.Query);
        Assert.Empty(vm.Review);
    }

    [Fact]
    public void WelcomeFollowsNavigationAndSearchWithoutLosingChanges()
    {
        var vm = NewModel();
        Assert.True(vm.IsStart);
        Assert.True(vm.NeedsSource);
        var profiles = vm.Presets;
        Assert.Equal(4, profiles.Select(p => p.ShortName).Distinct().Count());
        Assert.All(profiles, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Icon));
            Assert.False(string.IsNullOrWhiteSpace(p.Size));
        });
        vm.Tweaks[0].Selected = true;
        vm.Query = "impressora";
        Assert.False(vm.IsStart);
        vm.ClearCommand.Execute(null);
        Assert.True(vm.IsStart);
        vm.NavigateCommand.Execute("7");
        Assert.False(vm.IsStart);
        vm.NavigateCommand.Execute("0");
        Assert.True(vm.IsStart);
        Assert.Single(vm.Review);
    }

    [Fact]
    public void AppsShowFirstSignInChoicesImmediatelyAndKeepReferenceModeReadOnly()
    {
        var vm = NewModel();
        vm.NavigateCommand.Execute("1");
        Assert.Equal(new[] { "WhatsApp", "Adobe Express", "LinkedIn", "Spotify" },
            vm.ComponentList.Take(4).Select(c => c.Label));
        Assert.All(vm.ComponentList.Take(4), c => Assert.True(c.Available));
        Assert.Contains("Abra uma imagem", vm.ListMessage);
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.KindIndex = 5;
        Assert.Contains(nameof(vm.ComponentList), changes);
        Assert.Contains(nameof(vm.ListMessage), changes);
        Assert.NotEmpty(vm.ComponentList);
        Assert.All(vm.ComponentList, c => Assert.False(c.Available));
        vm.KindIndex = 0;
        Assert.Equal("WhatsApp", vm.ComponentList.First().Label);
        Assert.Empty(vm.Review);
    }

    [Fact]
    public void ChangingTargetInvalidatesTheDestructiveConfirmation()
    {
        var vm = NewModel();
        var map = vm.Options.ToDictionary(f => f.Key);
        var partition = map[nameof(SetupOptions.Partition)];
        var confirm = map[nameof(SetupOptions.ConfirmErase)];
        partition.Marked = true;
        confirm.Text = "APAGAR 0";
        Assert.Contains("WinForge-Partition.cmd", vm.Xml);
        Assert.Contains("<DiskID>0</DiskID>", vm.Xml);
        Assert.DoesNotContain("DiskConfiguration", vm.Xml);
        map[nameof(SetupOptions.DiskNumber)].Text = "1";
        Assert.Empty(confirm.Text);
        Assert.DoesNotContain("WinForge-Partition.cmd", vm.Xml);
        Assert.DoesNotContain("InstallTo", vm.Xml);
        confirm.Text = "APAGAR 1";
        Assert.Contains("<DiskID>1</DiskID>", vm.Xml);
        partition.Marked = false;
        partition.Marked = true;
        Assert.Empty(confirm.Text);
        Assert.DoesNotContain("WinForge-Partition.cmd", vm.Xml);
        Assert.DoesNotContain("InstallTo", vm.Xml);
    }

    [Fact]
    public void PreviewRequiresBothAutomaticPartitionAndMatchingConsentForTheActualDiskPlan()
    {
        var profile = new StudioProfile { Setup = new() { DiskNumber = "7", ConfirmErase = "APAGAR 7" } };
        Assert.DoesNotContain("WinForge-Partition.cmd", StudioSession.AutomationPreview(profile, "x64"));
        profile.Setup.Partition = true;
        var preview = StudioSession.AutomationPreview(profile, "x64");
        Assert.Contains(Provision.DiskPlan(profile.Setup), preview);
        Assert.Contains("WinRE", preview);
        Assert.Contains("reagentc /info", preview);
        Assert.DoesNotContain(profile.Setup.ConfirmErase, preview);
        profile.Setup.DiskNumber = "8";
        var pending = StudioSession.AutomationPreview(profile, "x64");
        Assert.DoesNotContain("WinForge-Partition.cmd", pending);
        Assert.DoesNotContain("select disk", pending, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("InstallTo", pending);
    }

    [Fact]
    public void PasswordDoesNotPopulateTextBindingsOrHelp()
    {
        var options = new SetupOptions { Password = "temporary-test-value" };
        var key = nameof(SetupOptions.Password);
        var f = new Field(options, typeof(SetupOptions).GetProperty(key)!, Provision.Options[key], _ => { });
        Assert.True(f.Secret);
        Assert.Empty(f.Text);
        Assert.DoesNotContain(options.Password, f.Help.Technical);
    }

    [Fact]
    public void EditsAndServiceModesHaveMatchingReview()
    {
        var vm = NewModel();
        var service = vm.Services.First();
        service.Mode = 1;
        Assert.Empty(vm.Review);
        service.Selected = true;
        Assert.Contains("REG_DWORD 3", Assert.Single(vm.Review).Help.Technical);
        service.Mode = 0;
        Assert.Contains("REG_DWORD 2", Assert.Single(vm.Review).Help.Technical);
        service.Selected = false;
        Assert.Empty(vm.Review);
    }

    [Fact]
    public void OrderingProgramsAndTogglingExecutionRecalculatesXml()
    {
        var vm = NewModel();
        vm.AddAppCommand.Execute(vm.SoftwareCatalog[0]);
        vm.AddAppCommand.Execute(vm.SoftwareCatalog[1]);
        vm.Reorder(vm.Queue[1], 0);
        Assert.Equal(vm.SoftwareCatalog[1].App, vm.Queue[0].App);
        Assert.Contains("FirstLogonCommands", vm.Xml);
        vm.AppOptions.Single(f => f.Key == nameof(SetupOptions.SetupComplete)).Marked = true;
        Assert.DoesNotContain("FirstLogonCommands", vm.Xml);
    }

    [Fact]
    public void SelectingAnotherEditionNotifiesInventoryAndRevokesPackagePermission()
    {
        var vm = NewModel();
        vm.Unlock.Selected = true;
        bool refreshed = false;
        vm.PropertyChanged += (_, args) => refreshed |= args.PropertyName == nameof(vm.ComponentList);
        vm.Primary = new EditionRow(new Edition(2, "Test", "10.0.1", "x64", 123L));
        Assert.True(refreshed);
        Assert.True(vm.Primary.Keep);
        Assert.False(vm.Unlock.Selected);
        Assert.NotEmpty(vm.ComponentList);
        Assert.All(vm.ComponentList, row => Assert.IsType<PackageDefinition>(row.Item));
    }
}
