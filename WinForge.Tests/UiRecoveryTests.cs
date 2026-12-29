using WinForge.Core;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class UiRecoveryTests
{
    private sealed class TestDialogs : Dialogs
    {
        public List<string> Errors { get; } = [];
        public int DiagnosticRequests { get; private set; }
        public override string? SaveDiagnostic()
        {
            DiagnosticRequests++;
            return null;
        }
        public override void Alert(string text) => Errors.Add(text);
    }

    private readonly ConsoleModel log = new();
    private readonly TestDialogs dialogs = new();
    private StudioViewModel Model() => new(new StudioSession(log), dialogs, log);

    [Fact]
    public async Task BusyStateBlocksAllDiskCommandsAndCancellationIsConsumedOnce()
    {
        var model = Model();
        Assert.True(model.Idle);
        Assert.False(model.CanCancel);
        Assert.False(model.CancelCommand.CanExecute(null));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0;
        var run = model.RunAsync("Teste", async token =>
        {
            using var registration = token.Register(() => cancelled.TrySetResult());
            await release.Task;
            token.ThrowIfCancellationRequested();
        });
        try
        {
            Assert.True(model.IsBusy);
            Assert.False(model.Idle);
            Assert.True(model.CanCancel);
            Assert.True(model.CancelCommand.CanExecute(null));
            Assert.False(model.InspectCommand.CanExecute(null));
            Assert.False(model.ScanAppsCommand.CanExecute(null));
            Assert.False(model.OpenCommand.CanExecute(null));
            Assert.False(model.GenerateCommand.CanExecute("iso"));
            Assert.False(model.SaveProfileCommand.CanExecute(null));
            Assert.False(model.LoadProfileCommand.CanExecute(null));
            Assert.False(model.SaveLogCommand.CanExecute(null));
            Assert.False(model.ExportDiagnosticCommand.CanExecute(null));
            await model.ExportDiagnosticCommand.ExecuteAsync(null);
            Assert.Equal(0, dialogs.DiagnosticRequests);
            Assert.False(model.LocalCommand.CanExecute(null));
            Assert.False(model.RecoverOrphansCommand.CanExecute(null));
            await model.RunAsync("Conflito", _ => { starts++; return Task.CompletedTask; });
            Assert.Equal(0, starts);
            model.CancelCommand.Execute(null);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(model.CanCancel);
            Assert.False(model.CancelCommand.CanExecute(null));
            Assert.True(model.IsBusy);
            Assert.False(model.RecoverOrphansCommand.CanExecute(null));
            model.CancelCommand.Execute(null);
        }
        finally { release.TrySetResult(); await run; }
        Assert.True(model.Idle);
        Assert.True(model.RecoverOrphansCommand.CanExecute(null));
        Assert.False(model.CanCancel);
        Assert.Empty(dialogs.Errors);
        Assert.Single(log.Snapshot(), line => line.Contains("Cancelando"));
        Assert.True(model.ExportDiagnosticCommand.CanExecute(null));
        var before = log.Snapshot();
        await model.ExportDiagnosticCommand.ExecuteAsync(null);
        Assert.Equal(1, dialogs.DiagnosticRequests);
        Assert.Same(Guide.Diagnostic, model.Inspector);
        Assert.Equal(before, log.Snapshot());
        await model.CloseAsync();
    }

    [Fact]
    public async Task ClosingDuringWorkWaitsForCleanupAndRejectsFurtherRequests()
    {
        var model = Model();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = CancellationToken.None;
        var run = model.RunAsync("Teste", ct => { token = ct; return release.Task; });
        var closing = model.CloseAsync();
        try
        {
            Assert.True(token.IsCancellationRequested);
            Assert.Same(closing, model.CloseAsync());
            Assert.False(closing.IsCompleted);
            Assert.False(model.Idle);
            Assert.False(model.CanCancel);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(run, closing).WaitAsync(TimeSpan.FromSeconds(5));
        await model.RunAsync("Operação tardia", _ => throw new Exception("Acesso após fechar"));
        Assert.False(model.OpenCommand.CanExecute(null));
        Assert.Empty(dialogs.Errors);
    }

    [Fact]
    public async Task FailurePreservesBothDiagnosticsAndUnlocksRecovery()
    {
        var model = Model();
        await model.RunAsync("Teste", _ => throw new AggregateException("falha dupla",
            new InvalidDataException("erro do ajuste"), new IOException("hive bloqueada")));
        Assert.Single(dialogs.Errors);
        Assert.Contains(log.Snapshot(), s => s.Contains("Detalhe da falha") && s.Contains("erro do ajuste"));
        Assert.Contains(log.Snapshot(), s => s.Contains("Detalhe da falha") && s.Contains("hive bloqueada"));
        Assert.True(model.Idle);
        Assert.True(model.RecoverOrphansCommand.CanExecute(null));
        model.Query = "montagens órfãs";
        Assert.Contains(model.Results, row => row.Page == 0 && row.Help.Title == "Limpar Montagens Órfãs");
        await model.CloseAsync();
    }

    [Fact]
    public async Task PersistentLogSurvivesCloseAndNeverExportsTheTemporaryPassword()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            await using var first = ConsoleModel.StartSession(folder.FullName);
            var vm = new StudioViewModel(new StudioSession(first), dialogs, first);
            var secret = vm.Options.Single(f => f.Secret);
            secret.Password = "sensitive-test<&>";
            first.Report(new("Saída sensitive-test<&>", "Resposta sensitive-test&lt;&amp;&gt;"));
            first.Report(new("Linha extensa", new string('x', 8188) + secret.Password));
            Assert.Contains(first.Snapshot(), line => line.Contains("Saída [oculto]") && line.Contains("Resposta [oculto]"));
            Assert.DoesNotContain(first.Snapshot(), line => line.Contains("sens"));
            await vm.RunAsync("Teste de gravação", _ => throw new IOException("Falha de escrita sensitive-test&lt;&amp;&gt;"));
            Assert.Contains(first.LogFile!, Assert.Single(dialogs.Errors));
            Assert.DoesNotContain("sensitive-test", dialogs.Errors[0]);
            await vm.CloseAsync();
            var saved = await File.ReadAllTextAsync(first.LogFile!);
            Assert.Contains("Teste de gravação", saved);
            Assert.Contains("Falha de escrita", saved);
            Assert.Contains("IOException", saved);
            Assert.DoesNotContain("sensitive-test", saved);
            Assert.Contains("Sessão liberada", saved);
            await using var second = ConsoleModel.StartSession(folder.FullName);
            Assert.NotEqual(first.LogFile, second.LogFile);
            Assert.Equal(saved, await File.ReadAllTextAsync(first.LogFile!));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task LogFailureDoesNotPreventManualExport()
    {
        string file = Path.GetTempFileName();
        try
        {
            await using var model = ConsoleModel.StartSession(file);
            Assert.NotNull(model.FileError);
            model.Report(new("Teste", "mensagem do console"));
            Assert.Contains(model.Snapshot(), s => s.Contains("mensagem do console"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void DisplayAndExportRemainBoundedDuringLargeOutputs()
    {
        for (int i = 0; i < 1300; i++)
            log.Report(new("Etapa", new string('A', 4096) + i));
        Assert.Equal(600, log.Lines.Count);
        string[] saved = log.Snapshot();
        Assert.Contains("limite", saved[0]);
        Assert.EndsWith("1299", saved[^1]);
        Assert.InRange(saved.Sum(s => s.Length), 3_990_000, 4_001_000);
    }
}

