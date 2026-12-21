using WinForge.Core;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class AutomaticRecoveryUiTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("WinForge-RecoveryUI-");
    private readonly ConsoleModel log = new();
    private readonly ScriptedDialogs dialogs = new();

    private sealed class ScriptedDialogs : Dialogs
    {
        internal List<string> Errors { get; } = [];
        internal string Profile { get; set; } = "";
        internal int OpenCount { get; private set; }
        internal int ConfirmCount { get; private set; }
        public override string[] Open(string filter, bool many = false)
        {
            OpenCount++;
            return [Profile];
        }
        public override bool Confirm(string text)
        {
            ConfirmCount++;
            return true;
        }
        public override void Alert(string text) => Errors.Add(text);
        public override void Info(string text) { }
    }

    private sealed class Session(ConsoleModel log) : IStudioSession
    {
        public AutomaticRecovery Recovery { get; } = new(log);
        public bool? EnabledAtStartup { get; private set; }
        public int ManualAttempts { get; private set; }
        public int StartupAttempts { get; private set; }
        public MountCheck? Result { get; set; }
        public ImageSource? Source => null;
        public Task InitializeAsync(CancellationToken ct)
        {
            StartupAttempts++;
            EnabledAtStartup = Recovery.Enabled;
            if (Result is { } outcome) Recovery.LastCheck = outcome;
            return Task.CompletedTask;
        }
        public Task RecoverOrphansAsync(CancellationToken ct)
        {
            ManualAttempts++;
            if (Result is { } outcome)
            {
                Recovery.LastCheck = outcome;
                return Task.CompletedTask;
            }
            throw new IOException("falha na recuperação manual");
        }
        public Task<ImageSource> OpenAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task<EditionInventory> InspectEditionAsync(int index, bool includeOther, CancellationToken ct) => throw new NotSupportedException();
        public Task<Product> BuildAsync(BuildRequest request, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public void Dispose() => root.Delete(true);

    [Fact]
    public async Task ToggleIsLocalSearchableAndRestoredBeforeInitialization()
    {
        var first = new StudioViewModel(new Session(log), dialogs, log, new RecoveryPreferences(root.FullName));
        await first.InitializeAsync();
        Assert.False(first.AutomaticRecoveryEnabled);
        first.Query = "recuperação automática";
        var result = Assert.Single(first.Results, r => r.Help.Title == "Recuperação automática");
        first.GoToCommand.Execute(result);
        Assert.Equal(0, first.Page);
        await first.ToggleRecoveryCommand.ExecuteAsync(null);
        Assert.True(first.AutomaticRecoveryEnabled);
        Assert.Empty(first.Review);
        await first.CloseAsync();

        var otherLog = new ConsoleModel();
        var session = new Session(otherLog);
        var second = new StudioViewModel(session, dialogs, otherLog, new RecoveryPreferences(root.FullName));
        await second.InitializeAsync();
        Assert.True(session.EnabledAtStartup);
        Assert.True(second.AutomaticRecoveryEnabled);
        Assert.Empty(second.Review);
        await second.ToggleRecoveryCommand.ExecuteAsync(null);
        Assert.False(session.Recovery.Enabled);
        Assert.False(new RecoveryPreferences(root.FullName).Load());
        Assert.Empty(dialogs.Errors);
        await second.CloseAsync();
    }

    [Fact]
    public async Task InvalidPreferencesPreserveStartupAndDoNotSilentlyChangeTheDisplayedState()
    {
        var path = Path.Combine(root.FullName, "preferences.json");
        await File.WriteAllTextAsync(path, "{");
        var session = new Session(log);
        var vm = new StudioViewModel(session, dialogs, log, new RecoveryPreferences(root.FullName));
        await vm.InitializeAsync();
        Assert.False(session.EnabledAtStartup);
        Assert.True(log.Expanded);
        Assert.Contains(log.Snapshot(), l => l.Contains("Preferência de recuperação indisponível"));
        await vm.ToggleRecoveryCommand.ExecuteAsync(null);
        Assert.Single(dialogs.Errors);
        Assert.False(vm.AutomaticRecoveryEnabled);
        Assert.Equal("{", await File.ReadAllTextAsync(path));
        await vm.CloseAsync();
    }

    [Fact]
    public async Task EnablingAfterFailedStartupRechecksOnceAndKeepsTheResultSeparateFromThePreference()
    {
        var session = new Session(log) { Result = MountCheck.Isolated };
        session.Recovery.LastCheck = MountCheck.Pending;
        var vm = new StudioViewModel(session, dialogs, log, new RecoveryPreferences(root.FullName));
        Assert.True(vm.CleanupPending);
        await vm.ToggleRecoveryCommand.ExecuteAsync(null);
        Assert.True(vm.AutomaticRecoveryEnabled);
        Assert.True(session.EnabledAtStartup);
        Assert.Equal(1, session.StartupAttempts);
        Assert.Equal(0, session.ManualAttempts);
        Assert.False(vm.CleanupPending);
        Assert.Contains("isolados", vm.CleanupStatus);
        await vm.ToggleRecoveryCommand.ExecuteAsync(null);
        Assert.False(vm.AutomaticRecoveryEnabled);
        Assert.Contains("isolados", vm.CleanupStatus);
        Assert.Equal(1, session.StartupAttempts);
        Assert.Empty(dialogs.Errors);
        await vm.CloseAsync();
    }

    [Fact]
    public async Task CleanupButtonWorksWithPreferenceOffAndDisplaysLastResult()
    {
        var session = new Session(log) { Result = MountCheck.Recovered };
        var vm = new StudioViewModel(session, dialogs, log, new RecoveryPreferences(root.FullName));
        await vm.RecoverOrphansCommand.ExecuteAsync(null);
        Assert.Contains("recuperadas", vm.CleanupStatus);
        session.Result = MountCheck.Clear;
        await vm.RecoverOrphansCommand.ExecuteAsync(null);
        Assert.Contains("Nenhuma", vm.CleanupStatus);
        Assert.Equal(2, session.ManualAttempts);
        Assert.False(vm.AutomaticRecoveryEnabled);
        Assert.Empty(dialogs.Errors);
        await vm.CloseAsync();
    }

    [Fact]
    public async Task RepeatedRecoveryFailuresAreShownOnceWithoutLeakingThePassword()
    {
        var session = new Session(log);
        session.Recovery.LastCheck = MountCheck.Pending;
        var vm = new StudioViewModel(session, dialogs, log, new RecoveryPreferences(root.FullName));
        vm.Options.Single(f => f.Secret).Password = "abc123";
        static Exception Pending() => new AggregateException("Sessão pendente", new IOException("Diretório em uso abc123"));
        await vm.RunAsync("Abrir imagem", _ => throw new AggregateException("Falha", Pending(), Pending()));
        Assert.Equal("Diretório em uso [oculto]", Assert.Single(dialogs.Errors));
        Assert.Single(log.Snapshot(), line => line.Contains("Detalhe da falha"));
        Assert.True(vm.CleanupPending);
        await vm.CloseAsync();
    }

    [Fact]
    public async Task BusyStateForbidsToggleAndManualFailureIsNotRepeated()
    {
        var session = new Session(log);
        var vm = new StudioViewModel(session, dialogs, log, new RecoveryPreferences(root.FullName));
        await vm.ToggleRecoveryCommand.ExecuteAsync(null);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = vm.RunAsync("Inspeção", _ => finish.Task);
        try
        {
            Assert.False(vm.ToggleRecoveryCommand.CanExecute(null));
            await vm.ToggleRecoveryCommand.ExecuteAsync(null);
            Assert.True(vm.AutomaticRecoveryEnabled);
        }
        finally { finish.TrySetResult(); await task; }
        await vm.RecoverOrphansCommand.ExecuteAsync(null);
        Assert.Equal(1, session.ManualAttempts);
        Assert.Contains("recuperação manual", Assert.Single(dialogs.Errors));
        await vm.CloseAsync();
        Assert.False(vm.ToggleRecoveryCommand.CanExecute(null));
    }

    [Fact]
    public async Task LockedJsonIsRetriedAfterReleaseWithoutRepeatingDialogs()
    {
        var session = new Session(log);
        var vm = new StudioViewModel(session, dialogs, log, new RecoveryPreferences(root.FullName));
        await vm.ToggleRecoveryCommand.ExecuteAsync(null);
        dialogs.Profile = Path.Combine(root.FullName, "perfil.json");
        await new StudioProfile { Tweaks = { ["priv-remove-onedrive"] = 0 } }.SaveAsync(dialogs.Profile);
        using var handle = File.Open(dialogs.Profile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        log.Lines.CollectionChanged += (_, _) =>
        {
            if (log.Message.Contains("Arquivo em uso")) handle.Dispose();
        };
        await vm.LoadProfileCommand.ExecuteAsync(null);
        Assert.Single(log.Snapshot(), line => line.Contains("Arquivo em uso"));
        Assert.Empty(dialogs.Errors);
        Assert.Equal(1, dialogs.OpenCount);
        Assert.Equal(1, dialogs.ConfirmCount);
        Assert.Equal("priv-remove-onedrive", Assert.Single(vm.Review).Help.Id);
        Assert.True(vm.AutomaticRecoveryEnabled);
        await vm.CloseAsync();
    }

    [Theory]
    [InlineData(true, 32, true, 2)]
    [InlineData(true, 32, false, 2)]
    [InlineData(true, 5, false, 1)]
    [InlineData(false, 32, false, 1)]
    public async Task OptionalAppxRetryKeepsThePartialInventoryOnPersistentErrors(bool enabled, int code,
        bool resolves, int expectedAttempts)
    {
        var recovery = new AutomaticRecovery(log) { Enabled = enabled };
        int attempts = 0;
        const string id = "Microsoft.Copilot_1.2408.10.0_neutral_~_8wekyb3d8bbwe";
        Task<string> Query(CancellationToken ct)
        {
            if (++attempts < 2 || !resolves) throw new AppxQueryException("Erro de consulta", code);
            return Task.FromResult("PackageName : " + id);
        }
        var result = await ImageAppInventory.InspectAsync(root.FullName,
            ct => recovery.AppxQueryAsync(Query, ct), default);
        Assert.Equal(expectedAttempts, attempts);
        if (resolves)
        {
            Assert.Equal(id, Assert.Single(result.Apps).Name);
            Assert.Null(result.Warning);
        }
        else
        {
            Assert.Empty(result.Apps);
            Assert.Contains("Erro de consulta", result.Warning);
        }
    }
}
