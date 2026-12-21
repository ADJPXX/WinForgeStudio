using System.Windows.Threading;
using WinForge.Core;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class UiPerformanceTests
{
    [Fact]
    public void DispatcherBatchesMessagesAndRetainsPercentageFromOutsideTheVisibleTail()
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        var log = new ConsoleModel(dispatcher);
        int collections = 0, messages = 0;
        log.Lines.CollectionChanged += (_, _) => collections++;
        log.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ConsoleModel.Message)) messages++; };
        log.Report(new("Copiar", "Início", 45));
        for (int i = 0; i < 750; i++) log.Report(new("Copiar", $"Arquivo {i}"));

        Assert.Empty(log.Lines);
        Assert.Equal(751, log.Snapshot().Length);
        dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        Assert.Equal(1, collections);
        Assert.Equal(1, messages);
        Assert.Equal(600, log.Lines.Count);
        Assert.EndsWith("Arquivo 150", log.Lines[0]);
        Assert.EndsWith("Arquivo 749", log.Lines[^1]);
        Assert.Equal(45, log.Percent);
        Assert.False(log.Unknown);
        Assert.Equal("Arquivo 749", log.Message);

        log.Report(new("Verificar", "Nova etapa"));
        log.Report(new("Verificar", "Em andamento"));
        dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        Assert.Equal(2, collections);
        Assert.Equal(600, log.Lines.Count);
        Assert.EndsWith("Arquivo 152", log.Lines[0]);
        Assert.Equal("Verificar", log.Stage);
        Assert.True(log.Unknown);
        Assert.Empty(log.Percentage);
        int resets = 0;
        log.Lines.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
        };
        log.Report(new("Verificar", "Fim", 100));
        dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        Assert.Equal(0, resets);
        Assert.False(log.Unknown);
        Assert.Equal("100%", log.Percentage);
        Assert.EndsWith("Fim", log.Lines[^1]);
        Assert.Equal(754, log.Snapshot().Length);
    }

    [Fact]
    public void EmptyComponentPlanDoesNotTraverseInventory()
    {
        static IEnumerable<Component> Unused()
        {
            yield return new Component("Feature", "NetFx3", "Disabled", false, "");
            throw new InvalidOperationException("O perfil não altera componentes.");
        }
        var match = new StudioProfile().MatchComponents(Unused(), false);
        Assert.Empty(match.Selected);
        Assert.Empty(match.Warnings);
    }

    [Fact]
    public async Task FilterCacheTracksCategoryRiskTextAndImageChanges()
    {
        var log = new ConsoleModel();
        var model = new StudioViewModel(new StudioSession(log), new Dialogs(), log);
        static EditionInventory Inventory(string app) => new(new ImageAppInventory(
            [new Component("Appx", app + "_1.0.0.0_x64__8wekyb3d8bbwe", "Provisioned", false, "")], []),
            [new Component("Feature", "NetFx3", "Disabled", false, "")]);

        model.SetInventory(Inventory("Microsoft.Copilot"));
        var first = model.ComponentList;
        Assert.Same(first, model.ComponentList);
        var selected = Assert.Single(first, row => row.Item is Component);
        selected.Selected = true;
        Assert.Single(model.Review);
        Assert.Same(model, model.ReviewItems[0]);
        Assert.Same(model.Review[0], model.ReviewItems[1]);
        model.AppFilter = "nada-nesta-lista";
        Assert.Empty(model.ComponentList);
        model.AppFilter = "copilot";
        Assert.Contains(selected, model.ComponentList);
        Assert.Contains(model.ComponentList, row => row.Group == "FirstSignIn");
        model.RiskIndex = ((int)selected.Help.Risk + 1) % 3 + 1;
        Assert.DoesNotContain(selected, model.ComponentList);
        Assert.All(model.ComponentList, row => Assert.Equal(model.RiskIndex, (int)row.Help.Risk + 1));
        model.RiskIndex = 0;
        model.AppFilter = "";
        model.KindIndex = 1;
        Assert.Equal("Feature", Assert.Single(model.ComponentList).Group);
        model.KindIndex = 0;
        Assert.True(Assert.Single(model.ComponentList, row => row.Item is Component).Selected);
        model.SetInventory(Inventory("Clipchamp.Clipchamp"));
        Assert.Equal("appx-clipchamp", Assert.Single(model.ComponentList, row => row.Item is Component).Help.Id);
        Assert.Empty(model.Review);
        Assert.Single(model.ReviewItems);
        await model.CloseAsync();
    }

    [Fact]
    public void DestinationPreflightDoesNotCreateOrOverwriteFiles()
    {
        var root = Directory.CreateTempSubdirectory("WinForgeDestination-");
        try
        {
            string sub = Path.Combine(root.FullName, "nova");
            string path = Path.Combine(sub, "Windows 11.iso");
            Assert.Equal(path, MediaEngine.ValidateDestination(path));
            Assert.Throws<ArgumentException>(() => MediaEngine.ValidateDestination(Path.Combine(sub, "arquivo:fluxo.iso")));
            Assert.False(Directory.Exists(sub));
            Directory.CreateDirectory(sub);
            File.WriteAllText(path, "anterior");
            Assert.Throws<IOException>(() => MediaEngine.ValidateDestination(path));
            Assert.Equal("anterior", File.ReadAllText(path));
        }
        finally { root.Delete(true); }
    }
}
