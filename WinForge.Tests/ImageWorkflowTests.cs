using WinForge.Core;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class ImageWorkflowTests : IDisposable
{
    private const string Copilot = "Microsoft.Copilot_1.2408.10.0_neutral_~_8wekyb3d8bbwe";
    private const string NewCopilot = "Microsoft.Copilot_2.2512.10.0_neutral_~_8wekyb3d8bbwe";
    private const string Clipchamp = "Clipchamp.Clipchamp_4.0.8.0_x64__yxz26nhyzhsrt";
    private const string Staged = "Microsoft.YourPhone_1.0.0.0_x64__8wekyb3d8bbwe";
    private const string OneDrive = "priv-remove-onedrive";
    private static readonly Edition Home = new(1, "Windows 11 Home", "10.0.26100.1", "x64", 7100);
    private static readonly Edition Pro = Home with { Index = 6, Name = "Windows 11 Pro" };
    private static readonly Edition Setup = Home with { Index = 2, Name = "Windows Setup" };
    private static readonly Edition Pe = Home with { Name = "Windows PE" };
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("WinForgeWorkflow-");
    private string ProfilePath => Path.Combine(directory.FullName, "configuração.json");
    public void Dispose() => directory.Delete(true);

    private sealed class Session(bool newer) : IStudioSession
    {
        public AutomaticRecovery Recovery { get; } = new();
        public ImageSource? Source { get; private set; }
        public List<(int Index, bool Advanced)> Reads { get; } = [];
        public List<BuildRequest> Builds { get; } = [];
        public bool FailNextOpen { get; set; }
        public Task InitializeAsync(CancellationToken ct) => Task.CompletedTask;
        public Task RecoverOrphansAsync(CancellationToken ct) => throw new InvalidOperationException("Recuperação inesperada.");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<ImageSource> OpenAsync(string path, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (FailNextOpen)
            {
                FailNextOpen = false;
                throw new InvalidDataException("Mídia incompleta");
            }
            // Na mídia nova mudam a build, a versão do Appx e os índices.
            Source = new(path, "install.wim", "media",
                newer ? [Home with { Index = 6 }, Pro with { Index = 9, Version = "10.0.26100.2" }] : [Home, Pro],
                newer ? [Setup with { Index = 1 }, Pe with { Index = 2 }] : [Pe, Setup]);
            return Task.FromResult(Source);
        }

        public Task<EditionInventory> InspectEditionAsync(int index, bool includeOther, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Reads.Add((index, includeOther));
            bool pro = Source!.Editions.Single(e => e.Index == index).Name == Pro.Name;
            string listing = $"PackageName : {Clipchamp}";
            if (pro) listing += $"\nPackageName : {(newer ? NewCopilot : Copilot)}";
            var apps = new ImageAppInventory(DismFormat.Components("Appx", listing).ToArray(),
                pro ? [@"Windows\SysWOW64\OneDriveSetup.exe"] : []) { StagedApps = [Staged] };
            return Task.FromResult(new EditionInventory(apps, includeOther
                ? [new Component("Feature", "NetFx3", "Disabled", false, "/Enable-Feature /FeatureName:NetFx3")]
                : null));
        }

        public Task<Product> BuildAsync(BuildRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Builds.Add(request);
            return Task.FromResult(new Product(request.Output, ""));
        }
    }

    private sealed class ScriptedDialogs(string profile) : Dialogs
    {
        public Queue<bool> Answers { get; } = new();
        public List<string> Questions { get; } = [];
        public List<string> InfoMessages { get; } = [];
        public List<string> Errors { get; } = [];
        public override string[] Open(string filter, bool many = false) =>
            [filter.Contains("*.json") ? profile : Path.ChangeExtension(profile, ".iso")];
        public override string Save(string filter, string name) =>
            filter.Contains("*.json") ? profile : Path.ChangeExtension(profile, ".iso");
        public override bool Confirm(string text)
        {
            Questions.Add(text);
            return Answers.Dequeue();
        }
        public override void Alert(string text) => Errors.Add(text);
        public override void Info(string text) => InfoMessages.Add(text);
    }

    private sealed class Workflow : IAsyncDisposable
    {
        public Session Session { get; }
        public ScriptedDialogs Dialogs { get; }
        public StudioViewModel Model { get; }

        public Workflow(string path, bool newer = false)
        {
            Session = new(newer);
            Dialogs = new(path);
            Model = new(Session, Dialogs, new ConsoleModel());
        }

        public async Task SelectProAsync()
        {
            // A seleção do ComboBox dispara a leitura sem retornar a Task do comando.
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(Model.Idle) && Model.Idle) ready.TrySetResult();
            }
            Model.PropertyChanged += Changed;
            try
            {
                Model.Primary = Model.Editions.Single(row => row.Data.Name == Pro.Name);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally { Model.PropertyChanged -= Changed; }
        }

        public async ValueTask DisposeAsync()
        {
            await Model.CloseAsync();
            Assert.Empty(Dialogs.Errors);
            Assert.Empty(Dialogs.Answers);
        }
    }

    [Fact]
    public async Task PartialInventoryIsRetriedOnlyForMissingProfileApps()
    {
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        await vm.OpenCommand.ExecuteAsync(null);
        var feature = new Component("Feature", "NetFx3", "Disabled", false, "");
        var profile = new StudioProfile { Components = [new("Appx", Clipchamp, false)] };
        await profile.SaveAsync(ProfilePath);
        vm.SetInventory(new EditionInventory(new ImageAppInventory([], [], "DISM indisponível"), [feature]));
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.Equal((1, false), Assert.Single(workflow.Session.Reads));
        Assert.Equal("appx-clipchamp", Assert.Single(vm.Review).Help.Id);
        Assert.Contains(vm.Components, row => row.Item is Component item && item == feature);

        var confirmed = (Component)vm.Components.Single(row => row.Group == "Appx").Item;
        vm.SetInventory(new EditionInventory(new ImageAppInventory([confirmed], [], "Aviso Win32"), [feature]));
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.Single(workflow.Session.Reads);
        Assert.Equal("appx-clipchamp", Assert.Single(vm.Review).Help.Id);
    }

    [Fact]
    public async Task ImportReplacesProgramsAndIntegrationsInOneNotificationWithWorkingBindings()
    {
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        int queueChanges = 0, integrations = 0, inspectors = 0;
        vm.Queue.CollectionChanged += (_, _) => queueChanges++;
        vm.Integrations.CollectionChanged += (_, _) => integrations++;
        vm.PropertyChanged += (_, evt) => { if (evt.PropertyName == nameof(vm.Inspector)) inspectors++; };
        var profile = new StudioProfile
        {
            Apps = vm.SoftwareCatalog.Take(5).Select(item =>
                new AppReference(item.App.Source, item.App.Sha256, item.App.Arguments)).ToList(),
            Drivers = [new(directory.FullName, false, true)],
            Updates = [Path.Combine(directory.FullName, "atualizacao.cab")]
        };
        await File.WriteAllTextAsync(profile.Updates[0], "teste");
        await profile.SaveAsync(ProfilePath);
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.Equal(1, queueChanges);
        Assert.Equal(1, integrations);
        Assert.InRange(inspectors, 1, 2);
        Assert.Equal(5, vm.Queue.Count);
        Assert.Equal(2, vm.Integrations.Count);
        Assert.Equal(7, vm.Review.Count);
        vm.Queue[1].Arguments = "/quiet";
        Assert.Contains("/quiet", vm.Inspector.Technical);
        vm.Integrations[0].ToBoot = true;
        Assert.Contains(vm.Review, row => row.Help.Technical.Contains("boot.wim"));
        vm.Queue.RemoveAt(1);
        Assert.Equal(6, vm.Review.Count);
    }

    [Fact]
    public async Task PromotionChoicesWorkWithoutTheAppInDismAndSurviveJsonAndBuild()
    {
        await using (var workflow = new Workflow(ProfilePath))
        {
            var vm = workflow.Model;
            vm.Page = 1;
            vm.TogglePromotionsCommand.Execute(null);
            Assert.NotEmpty(vm.ComponentList);
            Assert.True(vm.ShowPromotions);
            workflow.Dialogs.Answers.Enqueue(false);
            vm.SelectPromotionsCommand.Execute(null);
            Assert.Empty(vm.Review);
            workflow.Dialogs.Answers.Enqueue(true);
            vm.SelectPromotionsCommand.Execute(null);
            Assert.Equal(6, vm.Review.Count);
            Assert.Contains("Adobe Express", workflow.Dialogs.Questions.Last());
            Assert.DoesNotContain(vm.Review, row => row.Help.Id == "priv-disable-consumer-experiences");
            await vm.SaveProfileCommand.ExecuteAsync(null);
        }

        var profile = await StudioProfile.LoadAsync(ProfilePath);
        Assert.Equal(new[] { "appx-adobe-express", "appx-linkedin", "appx-spotify", "appx-whatsapp" }, profile.FirstSignInApps.Order());
        Assert.Empty(profile.Components);
        Assert.Contains("ui-minimal-start-pins", profile.Tweaks.Keys);
        Assert.Contains("priv-reduce-promoted-apps", profile.Tweaks.Keys);

        await using var restored = new Workflow(ProfilePath);
        var model = restored.Model;
        restored.Dialogs.Answers.Enqueue(true);
        await model.LoadProfileCommand.ExecuteAsync(null);
        Assert.Equal(6, model.Review.Count);
        model.Page = 1;
        await model.OpenCommand.ExecuteAsync(null);
        model.Query = "WhatsApp";
        var result = Assert.Single(model.Results, r => r.Help.Id == "first-sign-in-appx-whatsapp");
        model.GoToCommand.Execute(result);
        Assert.True(model.ShowPromotions);
        Assert.True(model.ComponentList.Single(c => c.Help == result.Help).Selected);
        restored.Dialogs.Answers.Enqueue(true);
        await model.GenerateCommand.ExecuteAsync("iso");
        var request = Assert.Single(restored.Session.Builds);
        Assert.Equal(profile.FirstSignInApps, request.Profile.FirstSignInApps);
        Assert.Empty(request.Profile.Components);
    }

    [Fact]
    public async Task SearchingForAnAbsentAppOffersOnlyAConditionalChoice()
    {
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        vm.Page = 1;
        await vm.OpenCommand.ExecuteAsync(null);
        vm.AppFilter = "Adobe Express";
        var target = Assert.Single(vm.ComponentList);
        Assert.Equal("first-sign-in-appx-adobe-express", target.Help.Id);
        Assert.Contains("Se encontrado", target.Hint);
        target.Selected = true;
        await vm.ScanAppsCommand.ExecuteAsync(null);
        Assert.Equal(target.Help, Assert.Single(vm.Review).Help);
        vm.KindIndex = 7;
        Assert.All(vm.ComponentList, row => Assert.True(row.Available));
        Assert.DoesNotContain(target, vm.ComponentList);
        Assert.DoesNotContain(vm.Components, row => row.Help.Id == "appx-adobe-express");
    }

    [Fact]
    public async Task BulkSelectionOnlyAffectsFilteredRemovableAppsAndRequiresConfirmation()
    {
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        vm.Page = 1;
        await vm.OpenCommand.ExecuteAsync(null);
        await workflow.SelectProAsync();
        vm.KindIndex = 7;
        vm.AppFilter = "clipchamp";
        workflow.Dialogs.Answers.Enqueue(false);
        vm.SelectFilteredAppsCommand.Execute("select");
        Assert.Empty(vm.Review);
        workflow.Dialogs.Answers.Enqueue(true);
        vm.SelectFilteredAppsCommand.Execute("select");
        Assert.Equal("appx-clipchamp", Assert.Single(vm.Review).Help.Id);
        vm.AppFilter = "";
        workflow.Dialogs.Answers.Enqueue(true);
        vm.SelectFilteredAppsCommand.Execute("select");
        Assert.Equal(3, vm.Review.Count);
        Assert.DoesNotContain(vm.Review, r => r.Help.Technical.Contains(Staged));
        vm.AppFilter = "clipchamp";
        vm.SelectFilteredAppsCommand.Execute("clear");
        Assert.Equal(2, vm.Review.Count);
        vm.KindIndex = 5;
        vm.SelectFilteredAppsCommand.Execute("select");
        Assert.Equal(2, vm.Review.Count);
    }

    [Fact]
    public async Task FailedReplacementKeepsTheCurrentEditionAndItsSelections()
    {
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        vm.Page = 1;
        await vm.OpenCommand.ExecuteAsync(null);
        await workflow.SelectProAsync();
        var previous = vm.Primary;
        var row = vm.Components.Single(c => c.Item is Component { Name: Copilot });
        row.Selected = true;
        vm.Options.Single(f => f.Secret).Password = "temporária";
        workflow.Session.FailNextOpen = true;
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Contains("Mídia incompleta", Assert.Single(workflow.Dialogs.Errors));
        workflow.Dialogs.Errors.Clear();
        Assert.Same(previous, vm.Primary);
        Assert.Contains(row, vm.Components);
        Assert.True(row.Selected);
        Assert.Equal("temporária", vm.Options.Single(f => f.Secret).Password);
        Assert.True(vm.Idle);
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Empty(vm.Options.Single(f => f.Secret).Password);
        Assert.Empty(vm.Review);
        Assert.Equal(Home, vm.Primary?.Data);
    }

    [Fact]
    public async Task ChoosingProInImageDoesNotMountHomeAndUsesCacheUntilRefreshOrChangeOfMedia()
    {
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        await vm.OpenCommand.ExecuteAsync(null);
        vm.Primary = vm.Editions.Single(e => e.Data == Pro);
        Assert.Empty(workflow.Session.Reads);
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Idle) && vm.Idle) read.TrySetResult();
        };
        vm.NavigateCommand.Execute("1");
        await read.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((6, false), Assert.Single(workflow.Session.Reads));
        vm.Page = 0;
        vm.Primary = vm.Editions[0];
        vm.Primary = vm.Editions[1];
        vm.Page = 1;
        Assert.Single(workflow.Session.Reads);
        Assert.Contains(vm.ComponentList, c => c.Help.Id == OneDrive);
        await vm.ScanAppsCommand.ExecuteAsync(null);
        Assert.Equal(2, workflow.Session.Reads.Count);
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Equal((1, false), workflow.Session.Reads.Last());
        Assert.Equal(3, workflow.Session.Reads.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExactAppxProfileCanBeReviewedEditedSavedAndBuiltWithoutAnInspectionMount(bool openFirst)
    {
        var saved = new StudioProfile
        {
            Image = ProfileImage.Capture(Pro, [Pro], Pe),
            Tweaks = { [OneDrive] = 0 },
            Components = [new("Appx", Copilot, false), new("Appx", Clipchamp, false)]
        };
        await saved.SaveAsync(ProfilePath);
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        if (openFirst) await vm.OpenCommand.ExecuteAsync(null);
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.Equal(Pro, vm.Primary?.Data);
        Assert.True(vm.HasPendingRemovals);
        Assert.Equal(3, vm.Review.Count);
        Assert.Empty(vm.Components);
        Assert.Empty(workflow.Session.Reads);
        Assert.Contains(vm.Log.Snapshot(), line => line.Contains("sem montar a imagem"));
        var result = Assert.Single(vm.Review, row => row.Help.Id == "appx-clipchamp");
        Assert.Contains("a conferir", result.Section);
        vm.GoToCommand.Execute(result);
        var pending = Assert.Single(vm.ComponentList, c => c.Help.Id == "appx-clipchamp");
        Assert.Equal(new[] { "WhatsApp", "Adobe Express", "LinkedIn", "Spotify" },
            vm.ComponentList.Take(4).Select(c => c.Label));
        Assert.True(pending.Selected);
        Assert.Equal("ProfileApp", pending.Group);
        Assert.Contains(Clipchamp, pending.Help.Technical);
        pending.Selected = false;
        Assert.Equal(2, vm.Review.Count);
        vm.KindIndex = 7;
        Assert.Empty(vm.ComponentList);
        await vm.SaveProfileCommand.ExecuteAsync(null);
        Assert.Equal(Copilot, Assert.Single((await StudioProfile.LoadAsync(ProfilePath)).Components).Name);
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.GenerateCommand.ExecuteAsync("iso");
        Assert.Contains("Conferir apps", workflow.Dialogs.Questions.Last());
        var request = Assert.Single(workflow.Session.Builds);
        Assert.Equal(Pro.Index, request.Primary);
        Assert.Equal(new ComponentChange("Appx", Copilot, false), Assert.Single(request.Profile.Components));
        Assert.Empty(request.Profile.FirstSignInApps);
        Assert.Empty(workflow.Session.Reads);
    }

    [Fact]
    public async Task SameBuildWithDifferentAppVersionRequiresConsentAndPreservesThePlanOnRefusal()
    {
        await new StudioProfile
        {
            Image = ProfileImage.Capture(Pro, [Pro], Pe),
            Components = [new("Appx", NewCopilot, false), new("Appx", Staged, false)]
        }.SaveAsync(ProfilePath);
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.Empty(workflow.Session.Reads);
        workflow.Dialogs.Answers.Enqueue(false);
        await vm.ScanAppsCommand.ExecuteAsync(null);
        Assert.Contains(NewCopilot, workflow.Dialogs.Questions.Last());
        Assert.Contains(Copilot, workflow.Dialogs.Questions.Last());
        Assert.Contains(Staged, workflow.Dialogs.Questions.Last());
        Assert.True(vm.HasPendingRemovals);
        Assert.Equal(2, vm.Review.Count);
        Assert.Empty(vm.Components);
        await vm.SaveProfileCommand.ExecuteAsync(null);
        Assert.Equal(NewCopilot, (await StudioProfile.LoadAsync(ProfilePath)).Components[0].Name);
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.ScanAppsCommand.ExecuteAsync(null);
        Assert.Equal((Pro.Index, false), Assert.Single(workflow.Session.Reads));
        Assert.False(vm.HasProfileApps);
        Assert.Single(vm.Review);
        Assert.Equal(Copilot, ((Component)Assert.Single(vm.Components, c => c.Selected).Item).Name);
    }

    [Fact]
    public async Task PendingAppsAreScopedToOneEditionAndClearedWhenTheProfileIsReplaced()
    {
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        var saved = new StudioProfile
        {
            Image = ProfileImage.Capture(Pro, [Pro], Setup),
            Components = [new("Appx", Copilot, false)]
        };
        await saved.SaveAsync(ProfilePath);
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.True(vm.HasProfileApps);
        vm.Primary = vm.Editions.Single(e => e.Data == Home);
        Assert.False(vm.HasProfileApps);
        Assert.Empty(vm.Review);
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.True(vm.HasProfileApps);
        await new StudioProfile { Tweaks = { [OneDrive] = 0 } }.SaveAsync(ProfilePath);
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.False(vm.HasProfileApps);
        Assert.Equal(OneDrive, Assert.Single(vm.Review).Help.Id);
        Assert.Empty(workflow.Session.Reads);
    }

    [Fact]
    public async Task ExplicitInspectionOfAQuickProfileUsesExactSelectionAndReusesPrivateInventory()
    {
        var saved = new StudioProfile
        {
            Image = ProfileImage.Capture(Pro, [Pro], Setup),
            Components = [new("Appx", Copilot, false), new("Appx", Clipchamp, false)]
        };
        await saved.SaveAsync(ProfilePath);
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        vm.Page = 1;
        Assert.Empty(workflow.Session.Reads);
        vm.ComponentList.Single(c => c.Help.Id == "appx-clipchamp").Selected = false;
        await vm.InspectCommand.ExecuteAsync(null);
        Assert.False(vm.HasProfileApps);
        Assert.Equal("appx-microsoft-copilot", Assert.Single(vm.Review).Help.Id);
        vm.Page = 0;
        vm.Primary = vm.Editions.Single(e => e.Data == Home);
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.False(vm.HasProfileApps);
        Assert.Equal(2, vm.Components.Count(c => c.Selected));
        Assert.Equal((Pro.Index, true), Assert.Single(workflow.Session.Reads));
    }

    [Fact]
    public async Task ProfileWithOnlySettingsDoesNotRequireAppInventory()
    {
        await new StudioProfile
        {
            Image = ProfileImage.Capture(Pro, [Pro], Setup),
            Tweaks = { [OneDrive] = 0 }
        }.SaveAsync(ProfilePath);
        await using var workflow = new Workflow(ProfilePath);
        workflow.Dialogs.Answers.Enqueue(true);
        await workflow.Model.LoadProfileCommand.ExecuteAsync(null);
        Assert.Empty(workflow.Session.Reads);
        Assert.Equal(Pro, workflow.Model.Primary!.Data);
        Assert.Equal(OneDrive, Assert.Single(workflow.Model.Review).Help.Id);
    }

    [Fact]
    public async Task OpeningFromAppsAndSwitchingEditionsScanOnlyAppsAndDoNotCarryOverOldPackageSelections()
    {
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        vm.Page = 1;
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Equal(Home, vm.Primary?.Data);
        Assert.Equal((1, false), Assert.Single(workflow.Session.Reads));
        Assert.Equal(new[] { "WhatsApp", "Adobe Express", "LinkedIn", "Spotify" },
            vm.ComponentList.Take(4).Select(c => c.Label));
        Assert.DoesNotContain(vm.ComponentList, row => row.Help.Id == OneDrive);
        vm.AppFilter = "clipchamp";
        Assert.Single(vm.ComponentList).Selected = true;
        vm.Unlock.Selected = true;
        await workflow.SelectProAsync();
        Assert.Equal(new[] { (1, false), (6, false) }, workflow.Session.Reads);
        Assert.False(vm.Unlock.Selected);
        Assert.Empty(vm.Review);
        Assert.Empty(vm.AppFilter);
        Assert.Contains(vm.ComponentList, row => row.Label == "Adobe Express");
        vm.KindIndex = 10;
        Assert.Equal(new[] { "appx-microsoft-copilot", OneDrive, "appx-clipchamp" },
            vm.ComponentList.Take(3).Select(c => c.Help.Id));
        Assert.Contains("SysWOW64", vm.ComponentList.Single(c => c.Help.Id == OneDrive).Hint);
        Assert.Empty(vm.InventoryNote);
    }

    [Fact]
    public async Task RefreshPreservesCurrentAppxOneDriveAndAdvancedSelections()
    {
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        vm.Page = 1;
        await vm.OpenCommand.ExecuteAsync(null);
        await workflow.SelectProAsync();
        vm.ComponentList.Single(c => c.Help.Id == OneDrive).Selected = true;
        vm.Components.Single(c => c.Item is Component { Name: Copilot }).Selected = true;
        await vm.InspectCommand.ExecuteAsync(null);
        Assert.Single(vm.ComponentList).Selected = true;
        await vm.ScanAppsCommand.ExecuteAsync(null);
        Assert.Equal(new[] { (1, false), (6, false), (6, true), (6, false) }, workflow.Session.Reads);
        Assert.Equal(3, vm.Review.Count);
        Assert.True(vm.ComponentList.Single(c => c.Help.Id == OneDrive).Selected);
        Assert.True(vm.ComponentList.Single(c => c.Item is Component { Name: Copilot }).Selected);
        Assert.True(vm.Components.Single(c => c.Item is Component { Name: "NetFx3" }).Selected);
    }

    [Fact]
    public async Task ProfileCommandsRestoreOneDriveEditionBootAndNewAppxVersionAcrossSessions()
    {
        await using (var original = new Workflow(ProfilePath))
        {
            var vm = original.Model;
            vm.Page = 1;
            await vm.OpenCommand.ExecuteAsync(null);
            await original.SelectProAsync();
            vm.Editions.Single(e => e.Data == Home).Keep = true;
            vm.ComponentList.Single(c => c.Help.Id == OneDrive).Selected = true;
            vm.Components.Single(c => c.Item is Component { Name: Copilot }).Selected = true;
            vm.Unlock.Selected = true;
            vm.AddAppCommand.Execute(vm.SoftwareCatalog[0]);
            await vm.SaveProfileCommand.ExecuteAsync(null);
            Assert.Contains(ProfilePath, Assert.Single(original.Dialogs.InfoMessages));
            var profile = await StudioProfile.LoadAsync(ProfilePath);
            Assert.Equal(Copilot, Assert.Single(profile.Components).Name);
            Assert.Contains(OneDrive, profile.Tweaks.Keys);
            Assert.Equal(Pro.Name, profile.Image?.Primary.Name);
        }

        await using var restored = new Workflow(ProfilePath, newer: true);
        var current = restored.Model;
        restored.Dialogs.Answers.Enqueue(true);
        restored.Dialogs.Answers.Enqueue(true);
        await current.LoadProfileCommand.ExecuteAsync(null);
        Assert.Contains(NewCopilot, restored.Dialogs.Questions.Last());
        Assert.Equal((9, false), Assert.Single(restored.Session.Reads));
        Assert.Equal(9, current.Primary?.Data.Index);
        Assert.Equal(1, current.Boot?.Data.Index);
        Assert.All(current.Editions, e => Assert.True(e.Keep));
        Assert.True(current.ComponentList.Single(c => c.Help.Id == OneDrive).Selected);
        Assert.Same(current.Tweaks.Single(c => c.Help.Id == OneDrive), current.ComponentList.Single(c => c.Help.Id == OneDrive));
        Assert.Equal(current.SoftwareCatalog[0].App.Source, Assert.Single(current.Queue).App.Source);
        Assert.False(current.Unlock.Selected);
        Assert.Empty(restored.Session.Builds);
        restored.Dialogs.Answers.Enqueue(true);
        await current.GenerateCommand.ExecuteAsync("iso");
        var request = Assert.Single(restored.Session.Builds);
        Assert.Equal(9, request.Primary);
        Assert.Equal(1, request.BootIndex);
        Assert.Equal(new[] { 6, 9 }, request.Retain);
        Assert.Equal(new ComponentChange("Appx", NewCopilot, false), Assert.Single(request.Profile.Components));
        Assert.Contains(OneDrive, request.Profile.Tweaks.Keys);
    }

    [Fact]
    public async Task DecliningVersionChangesLeavesCurrentEditionInventoryAndQueueUntouched()
    {
        await new StudioProfile
        {
            Image = ProfileImage.Capture(Pro, [Pro], Setup),
            Tweaks = { [OneDrive] = 0 },
            Components = [new("Appx", Copilot, false)]
        }.SaveAsync(ProfilePath);
        await using var workflow = new Workflow(ProfilePath, newer: true);
        var vm = workflow.Model;
        vm.Page = 1;
        await vm.OpenCommand.ExecuteAsync(null);
        var primary = vm.Primary;
        var boot = vm.Boot;
        var row = Assert.Single(vm.Components);
        row.Selected = true;
        vm.AddAppCommand.Execute(vm.SoftwareCatalog[1]);
        var app = Assert.Single(vm.Queue);
        workflow.Dialogs.Answers.Enqueue(true);
        workflow.Dialogs.Answers.Enqueue(false);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.Contains(NewCopilot, workflow.Dialogs.Questions.Last());
        Assert.Equal(new[] { (6, false), (9, false) }, workflow.Session.Reads);
        Assert.Same(primary, vm.Primary);
        Assert.Same(boot, vm.Boot);
        Assert.Same(row, Assert.Single(vm.Components));
        Assert.True(row.Selected);
        Assert.Same(app, Assert.Single(vm.Queue));
        Assert.False(vm.Tweaks.Single(c => c.Help.Id == OneDrive).Selected);
        Assert.Empty(workflow.Session.Builds);
    }

    [Fact]
    public async Task CatalogAndGlobalSearchDistinguishDetectedItemsFromUnconfirmedReferences()
    {
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        vm.Page = 1;
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Contains("Copilot", vm.InventoryNote);
        Assert.Contains("OneDrive", vm.InventoryNote);
        Assert.DoesNotContain("Clipchamp", vm.InventoryNote);
        vm.Query = "Copilot";
        var reference = Assert.Single(vm.Results, c => c.Help.Id == "appx-microsoft-copilot");
        Assert.Contains("Referência", reference.Section);
        vm.GoToCommand.Execute(reference);
        Assert.Equal(1, vm.View);
        Assert.False(vm.ComponentList.Single(row => row.Help.Id == reference.Help.Id).Available);
        Assert.DoesNotContain(vm.ComponentList, row => row.Help.Id == "appx-clipchamp");
        Assert.All(vm.ComponentList, row => Assert.False(row.Available));
        vm.Query = "Clipchamp";
        var confirmed = Assert.Single(vm.Results, c => c.Help.Id == "appx-clipchamp");
        Assert.Contains("Na imagem", confirmed.Section);
        vm.GoToCommand.Execute(confirmed);
        Assert.True(vm.ComponentList.Single(row => row.Help.Id == confirmed.Help.Id).Available);
        Assert.Empty(vm.Review);
    }

    [Fact]
    public async Task MissingLocalInputsRequireReviewAndDoNotBlockRestoringOtherChoices()
    {
        var missing = Path.Combine(directory.FullName, "ausente");
        await new StudioProfile
        {
            Apps = [new AppReference(missing + ".exe", "abc", "/S")],
            Drivers = [new DriverFolder(missing, true, false)],
            Updates = [missing + ".cab"],
            FeatureSource = missing,
            Components = [new ComponentChange("Appx", Clipchamp, false)]
        }.SaveAsync(ProfilePath);
        await using var workflow = new Workflow(ProfilePath);
        workflow.Dialogs.Answers.Enqueue(true);
        workflow.Dialogs.Answers.Enqueue(true);
        var vm = workflow.Model;
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.Contains("ausente.exe", workflow.Dialogs.Questions.Last());
        Assert.Contains("ausente.cab", workflow.Dialogs.Questions.Last());
        Assert.Empty(vm.Integrations);
        Assert.Empty(vm.Queue);
        Assert.Null(vm.FeatureSource);
        Assert.Equal("appx-clipchamp", Assert.Single(vm.Review).Help.Id);
    }

    [Fact]
    public async Task LegacyProfileWithoutMediaRestoresSettingsAndNeverReopensAFileByItself()
    {
        await File.WriteAllTextAsync(ProfilePath, """{"Version":1,"Tweaks":{"onedrive":0},"Setup":{"Language":"pt-BR"}}""");
        await using var workflow = new Workflow(ProfilePath);
        workflow.Dialogs.Answers.Enqueue(true);
        var vm = workflow.Model;
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.Empty(workflow.Session.Reads);
        Assert.False(vm.HasSource);
        Assert.True(vm.Tweaks.Single(c => c.Help.Id == OneDrive).Selected);
        Assert.Equal("pt-BR", vm.Options.Single(f => f.Key == nameof(SetupOptions.Language)).Text);
        await vm.SaveProfileCommand.ExecuteAsync(null);
        var profile = await StudioProfile.LoadAsync(ProfilePath);
        Assert.Equal(2, profile.Version);
        Assert.Contains(OneDrive, profile.Tweaks.Keys);
    }

    [Fact]
    public async Task FilesWithoutProvisioningCannotBecomeRemovalTargetsViaProfileOrUi()
    {
        await new StudioProfile { Components = [new("Appx", Staged, false)] }.SaveAsync(ProfilePath);
        await using var workflow = new Workflow(ProfilePath);
        var vm = workflow.Model;
        vm.Page = 1;
        await vm.OpenCommand.ExecuteAsync(null);
        var preview = vm.ComponentList.Single(c => c.Item is string id && id == Staged);
        Assert.False(preview.Available);
        Assert.Contains("Somente leitura", preview.Hint);
        workflow.Dialogs.Answers.Enqueue(true);
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.Contains(Staged, workflow.Dialogs.Questions.Last());
        Assert.Empty(vm.Review);
        await vm.SaveProfileCommand.ExecuteAsync(null);
        Assert.Empty((await StudioProfile.LoadAsync(ProfilePath)).Components);
        workflow.Dialogs.Answers.Enqueue(true);
        await vm.GenerateCommand.ExecuteAsync("iso");
        Assert.Empty(Assert.Single(workflow.Session.Builds).Profile.Components);
    }
}
