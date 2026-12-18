using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using WinForge.Core;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WinForge.Tests")]

namespace WinForge.UI;

public class Dialogs
{
    public virtual string[] Open(string filter, bool many = false)
    {
        var dlg = new OpenFileDialog { Filter = filter, Multiselect = many, CheckFileExists = true };
        return dlg.ShowDialog() == true ? dlg.FileNames : [];
    }

    public virtual string? Folder()
    {
        var dlg = new OpenFolderDialog { Title = "Selecione a pasta de drivers ou recursos" };
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    public virtual string? Save(string filter, string name)
    {
        var dlg = new SaveFileDialog { Filter = filter, FileName = name, AddExtension = true, OverwritePrompt = true };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public virtual bool Confirm(string text) => MessageBox.Show(text, "WinForge Studio", MessageBoxButton.YesNo,
        MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    public virtual void Alert(string text) => MessageBox.Show(text, "WinForge Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
    public virtual void Info(string text) => MessageBox.Show(text, "WinForge Studio", MessageBoxButton.OK, MessageBoxImage.Information);
}

public sealed partial class ConsoleModel : ObservableObject, IProgress<MediaProgress>
{
    private readonly System.Windows.Threading.Dispatcher? dispatcher = Application.Current?.Dispatcher;
    private readonly object sync = new();
    private readonly Queue<(MediaProgress Item, string Line)> pending = new();
    private readonly Queue<string> entries = new();
    private int characters;
    private long omitted;
    private bool scheduled;
    public ObservableCollection<string> Lines { get; } = [];
    [ObservableProperty] private string stage = "Pronto";
    [ObservableProperty] private string message = "Nenhuma operação em andamento";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Percentage))] private double percent;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Percentage))] private bool unknown;
    public string Percentage => Unknown ? "" : $"{Percent:0}%";
    [ObservableProperty] private bool expanded;

    public void Report(MediaProgress value)
    {
        // O Dispatcher recebe no máximo uma solicitação pendente por vez. A saída de um
        // processo não precisa aguardar a renderização para o leitor continuar drenando.
        lock (sync)
        {
            if (value.Message.Length > 8192)
                value = value with { Message = value.Message[..8192] + " [linha abreviada]" };
            var line = $"{DateTime.Now:HH:mm:ss}    {value.Stage}    {value.Message}";
            entries.Enqueue(line);
            characters += line.Length;
            while (characters > 4_000_000 || entries.Count > 25_000)
            {
                characters -= entries.Dequeue().Length;
                omitted++;
            }
            if (dispatcher == null) { Append(value, line); return; }
            if (dispatcher.HasShutdownStarted) return;
            if (pending.Count == 600) pending.Dequeue();
            pending.Enqueue((value, line));
            if (scheduled) return;
            scheduled = true;
        }
        dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, Drain);
    }

    private void Drain()
    {
        for (int count = 0; count < 64; count++)
        {
            (MediaProgress Item, string Line) next;
            lock (sync)
            {
                if (!pending.TryDequeue(out next)) { scheduled = false; return; }
            }
            Append(next.Item, next.Line);
        }
        dispatcher!.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, Drain);
    }

    private void Append(MediaProgress item, string line)
    {
        if (item.Stage != Stage || item.Percent.HasValue) Unknown = !item.Percent.HasValue;
        Stage = item.Stage;
        if (item.Percent is double p) Percent = p;
        Message = item.Message;
        Lines.Add(line);
        if (Lines.Count > 600) Lines.RemoveAt(0);
    }

    internal string[] Snapshot()
    {
        lock (sync) return omitted == 0 ? entries.ToArray() :
            [$"O limite do histórico foi atingido. {omitted} linhas antigas omitidas.", ..entries];
    }
}

public sealed partial class StudioViewModel
{
    private readonly SemaphoreSlim operation = new(1, 1);
    private CancellationTokenSource? active;
    private Task? shutdown;
    private volatile bool closing;
    private bool busy;
    public bool IsBusy => busy;
    public bool Idle => !IsBusy && !closing;
    public bool CanCancel => !closing && IsBusy && active is { IsCancellationRequested: false };

    private void NotifyOperations()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(Idle));
        OnPropertyChanged(nameof(CanCancel));
        CancelCommand.NotifyCanExecuteChanged();
        OpenCommand.NotifyCanExecuteChanged();
        InspectCommand.NotifyCanExecuteChanged();
        ScanAppsCommand.NotifyCanExecuteChanged();
        GenerateCommand.NotifyCanExecuteChanged();
        LocalCommand.NotifyCanExecuteChanged();
        LoadProfileCommand.NotifyCanExecuteChanged();
        SaveProfileCommand.NotifyCanExecuteChanged();
        SaveLogCommand.NotifyCanExecuteChanged();
        RecoverOrphansCommand.NotifyCanExecuteChanged();
    }

    public Task InitializeAsync() => RunAsync("Verificando sessões", token => Task.Run(() => session.InitializeAsync(token), token));

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task RecoverOrphansAsync()
    {
        if (!Idle) return Task.CompletedTask;
        Inspector = Guide.Recovery;
        Log.Expanded = true;
        return RunAsync("Recuperar montagens", token => Task.Run(() => session.RecoverOrphansAsync(token), token));
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task SaveLogAsync()
    {
        if (!Idle || dialogs.Save("Log UTF-8|*.log", "WinForge.log") is not string path) return;
        var lines = Log.Snapshot();
        await RunAsync("Exportar log", ct =>
        {
            StudioSession.RequireExternalPath(path);
            return File.WriteAllLinesAsync(path, lines, Encoding.UTF8, ct);
        });
    }

    internal async Task RunAsync(string title, Func<CancellationToken, Task> work)
    {
        if (closing || !operation.Wait(0)) return;
        try
        {
            if (closing) return;
            using var source = new CancellationTokenSource();
            active = source;
            busy = true;
            NotifyOperations();
            Log.Report(new(title, "Iniciando"));
            try
            {
                await work(source.Token);
                Log.Report(new("Pronto", title + " • concluído", 100));
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                Log.Report(new("Cancelado", "Operação interrompida. Etapas de liberação concluídas.", 0));
            }
            catch (Exception ex)
            {
                Log.Report(new("Falha", ex.Message, 0));
                if (ex is AggregateException group)
                    foreach (var cause in group.Flatten().InnerExceptions)
                        Log.Report(new("Detalhe da falha", cause.Message, 0));
                Log.Expanded = true;
                if (!closing) dialogs.Alert(ex.Message);
            }
        }
        finally
        {
            active = null;
            busy = closing;
            operation.Release();
            NotifyOperations();
            if (!closing) Refresh();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (!CanCancel) return;
        RequestStop();
        NotifyOperations();
    }

    internal void RequestStop()
    {
        if (active is not { IsCancellationRequested: false } current) return;
        Log.Report(new("Cancelando", "Aguardando o encerramento das ferramentas e a liberação da imagem."));
        try { current.Cancel(); }
        catch (AggregateException e) { Log.Report(new("Aviso de cancelamento", e.Message)); }
    }

    public Task CloseAsync() => shutdown ??= StopAsync();

    private async Task StopAsync()
    {
        closing = true;
        RequestStop();
        busy = true;
        NotifyOperations();
        await operation.WaitAsync();
        try
        {
            Log.Report(new("Encerrando", "Liberando montagens e cópias temporárias."));
            await session.DisposeAsync();
        }
        catch (Exception e)
        {
            Log.Report(new("Recuperação pendente", e.Message));
            dialogs.Alert("A recuperação continuará na próxima abertura.\n" + e.Message);
        }
        finally { operation.Dispose(); }
    }

    [RelayCommand]
    private void Adk()
    {
        // A página é aberta pelo navegador padrão do usuário. Não vincular o navegador ao job das ferramentas.
        try { using var browser = Process.Start(new ProcessStartInfo("https://learn.microsoft.com/pt-br/windows-hardware/get-started/adk-install") { UseShellExecute = true }); }
        catch (Exception ex) { dialogs.Alert(ex.Message); }
    }
}
