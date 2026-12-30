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
        internal string? WorkspaceParent { get; set; }
        public override string? WorkspaceFolder() => WorkspaceParent;
        internal int OpenCount { get; private set; }
        internal int ConfirmCount { get; private set; }
        internal string? ClipboardText { get; private set; }
        internal string? LastConfirmation { get; private set; }
        public override void CopyText(string text) => ClipboardText = text;
        public override string[] Open(string filter, bool many = false)
        {
            OpenCount++;
            return [Profile];
        }
        public override bool Confirm(string text)
        {
            ConfirmCount++;
            LastConfirmation = text;
            return true;
        }
        public override void Alert(string text) => Errors.Add(text);
        public override void Info(string text) { }
    }

    private class Session(ConsoleModel log) : IStudioSession, IResidueSession
    {
        public List<IsolatedResidue> Items { get; } = [];
        internal TaskCompletionSource? PauseListing { get; set; }
        public async Task<IReadOnlyList<IsolatedResidue>> ListResiduesAsync(CancellationToken ct)
        {
            if (PauseListing != null)
            {
                PauseListing.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            return Items.ToArray();
        }
        public Task DeleteResidueAsync(IsolatedResidue residue, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Contains(Items, item => ReferenceEquals(item, residue));
            Items.Remove(residue);
            return Task.CompletedTask;
        }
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

    private sealed class WorkspaceSession(ConsoleModel log) : Session(log), IWorkspaceSession
    {
        public string? Loaded { get; private set; }
        public int? StartupAtLoad { get; private set; }
        public WorkspaceStatus LoadWorkspace(WorkspaceSettings settings)
        {
            StartupAtLoad = StartupAttempts;
            Loaded = settings.Selected;
            return new(settings, @"C:\Jobs", 8L << 30, settings.Selected == null
                ? [] : ["Pasta escolhida indisponível. Usando a pasta padrão."]);
        }
        public WorkspaceStatus ChooseWorkspace(string? parent)
        {
            if (parent == null) return new(new(null, []), @"C:\Jobs", 8L << 30, []);
            var path = Path.Combine(parent, "WinForge-Jobs-00000000000000000000000000000001");
            return new(new(path, [path]), path, 40L << 30, []);
        }
    }

    [Fact]
    public async Task WorkspaceAppliesOnNextStartBeforeRecoveryAndWarnsAboutAnUnavailableVolume()
    {
        var preferences = new RecoveryPreferences(root.FullName);
        var session = new WorkspaceSession(log);
        var vm = new StudioViewModel(session, dialogs, log, preferences);
        await vm.InitializeAsync();
        dialogs.WorkspaceParent = @"E:\Laboratório";
        await vm.ChooseWorkspaceCommand.ExecuteAsync(null);
        string? selected = preferences.LoadSettings().Workspace.Selected;
        Assert.NotNull(selected);
        Assert.StartsWith(dialogs.WorkspaceParent, selected);
        Assert.Contains("GiB livres", vm.NextWorkspace);
        Assert.Contains(selected, vm.NextWorkspace);
        Assert.Contains(@"C:\Jobs", vm.CurrentWorkspace);
        Assert.Null(session.Loaded);
        Assert.Equal(1, session.StartupAttempts);
        Assert.Empty(vm.Review);
        await vm.CloseAsync();
        var laterLog = new ConsoleModel();
        var laterSession = new WorkspaceSession(laterLog);
        var later = new StudioViewModel(laterSession, dialogs, laterLog, preferences);
        await later.InitializeAsync();
        Assert.Equal(0, laterSession.StartupAtLoad);
        Assert.Equal(selected, laterSession.Loaded);
        Assert.True(later.WorkspaceExpanded);
        Assert.Contains("indisponível", later.WorkspaceWarning);
        Assert.Contains(@"C:\Jobs", later.CurrentWorkspace);
        using (File.Open(Path.Combine(root.FullName, "preferences.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            await later.RestoreWorkspaceCommand.ExecuteAsync(null);
        Assert.Single(dialogs.Errors);
        Assert.Empty(later.NextWorkspace);
        Assert.Equal(selected, preferences.LoadSettings().Workspace.Selected);
        await later.RestoreWorkspaceCommand.ExecuteAsync(null);
        var restored = preferences.LoadSettings().Workspace;
        Assert.Null(restored.Selected);
        Assert.Equal(selected, Assert.Single(restored.Known));
        Assert.Equal(0, laterSession.ManualAttempts);
        await later.CloseAsync();
    }

    [Fact]
    public async Task ResidueActionsRequireExplicitReviewAndNeverAcceptAnOldOrForgedRow()
    {
        var session = new Session(log) { Result = MountCheck.Isolated };
        session.Items.Add(new("isolada", "origem", DateTimeOffset.UtcNow, 8192, null));
        session.Items.Add(new("legada", null, null, null, "Sem comprovação"));
        var vm = new StudioViewModel(session, dialogs, log, new RecoveryPreferences(root.FullName));
        await vm.InitializeAsync();
        await vm.RecoverOrphansCommand.ExecuteAsync(null);
        Assert.Equal(2, session.Items.Count);
        Assert.False(vm.ShowingResidues);
        await vm.ShowResiduesCommand.ExecuteAsync(null);
        Assert.Contains("sem medição", vm.ResidueStatus);
        var valid = vm.Residues[0];
        await vm.DeleteResidueCommand.ExecuteAsync(new ResidueRow(valid.Item));
        await vm.DeleteResidueCommand.ExecuteAsync(vm.Residues[1]);
        Assert.Equal(0, dialogs.ConfirmCount);
        await vm.DeleteResidueCommand.ExecuteAsync(valid);
        await vm.DeleteResidueCommand.ExecuteAsync(valid);
        Assert.Equal(1, dialogs.ConfirmCount);
        Assert.Contains("não usa a Lixeira", dialogs.LastConfirmation);
        Assert.Contains("duas vezes", dialogs.LastConfirmation);
        Assert.Equal("legada", Assert.Single(vm.Residues).Item.Path);
        Assert.Empty(dialogs.Errors);
        await vm.CloseAsync();
    }

    [Fact]
    public async Task RefreshReplacesStaleRowsAndKeepsVolumeTotalsAndDiagnosticIndependentOfUntrustedText()
    {
        var session = new Session(log) { Result = MountCheck.Isolated };
        session.Items.Add(new(@"E:\Jobs\isolada", "origem", DateTimeOffset.UtcNow, 50, null) { Entries = 12 });
        session.Items.Add(new(@"e:\Jobs\outra", null, null, 75, "Sem procedência"));
        session.Items.Add(new(@"E:\Jobs\$(nome)", null, null, null, "Limite de varredura"));
        session.Items.Add(new(@"D:\Jobs\isolada", null, null, 10, "Sem procedência"));
        var vm = new StudioViewModel(session, dialogs, log, new RecoveryPreferences(root.FullName));
        await vm.InitializeAsync();
        await vm.ShowResiduesCommand.ExecuteAsync(null);
        var rows = vm.ResidueStatus.Split('\n');
        Assert.Equal(2, rows.Length);
        Assert.StartsWith(@"D:\", rows[0]);
        Assert.Contains("10 bytes", rows[0]);
        Assert.DoesNotContain("incompleto", rows[0]);
        Assert.StartsWith(@"E:\", rows[1]);
        Assert.Contains("125 bytes", rows[1]);
        Assert.Contains("1 sem medição segura", rows[1]);
        var stale = vm.Residues[0];
        Assert.Contains("12 entradas lidas", stale.Detail);
        vm.CopyResidueDiagnosticCommand.Execute(null);
        Assert.Equal("& \"$env:SystemRoot\\System32\\dism.exe\" /English /Get-MountedImageInfo", dialogs.ClipboardText);

        session.PauseListing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = vm.RefreshResiduesCommand.ExecuteAsync(null);
        await session.PauseListing.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.IsBusy);
        Assert.True(log.Unknown);
        Assert.False(vm.DeleteResidueCommand.CanExecute(stale));
        vm.CancelCommand.Execute(null);
        await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(vm.Residues);
        Assert.True(vm.ShowingResidues);
        Assert.Contains("Atualizar", vm.ResidueStatus);

        session.PauseListing = null;
        session.Items.RemoveAt(2);
        await vm.RefreshResiduesCommand.ExecuteAsync(null);
        Assert.DoesNotContain("incompleto", vm.ResidueStatus);
        await vm.DeleteResidueCommand.ExecuteAsync(stale);
        Assert.Equal(0, dialogs.ConfirmCount);
        Assert.Equal(3, vm.Residues.Length);
        Assert.Empty(dialogs.Errors);
        await vm.CloseAsync();
    }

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
            return Task.FromResult($"PackageName : {id}\r\nThe operation completed successfully.\r\n");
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
