using System.Collections.ObjectModel;
using System.Diagnostics;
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

public sealed partial class ConsoleModel : ObservableObject, IProgress<MediaProgress>, IAsyncDisposable
{
    private SessionLog? disk;
    private string? openError;
    internal string? LogFile => disk?.FileName;
    internal string? FileError => openError ?? disk?.Error;

    internal static ConsoleModel StartSession(string? directory = null)
    {
        var model = new ConsoleModel();
        try { model.disk = new SessionLog(directory ?? SessionLog.Folder); }
        catch (Exception ex)
        {
            model.openError = ex.Message;
            model.Report(new("Aviso", "Não foi possível abrir o log automático. " + ex.Message));
        }
        return model;
    }

    internal void RecordError(Exception ex)
    {
        // Não serializar argumentos, XML, perfil ou o conteúdo dos objetos de exceção.
        disk?.Write($"{DateTime.Now:HH:mm:ss.fff}    {ex.GetType().Name} • 0x{ex.HResult:X8}    {ex.StackTrace}");
        if (ex is AggregateException errors)
            foreach (var error in errors.InnerExceptions) RecordError(error);
        else if (ex.InnerException is { } inner) RecordError(inner);
    }

    public ValueTask DisposeAsync() => disk?.DisposeAsync() ?? ValueTask.CompletedTask;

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
            var line = $"{DateTime.Now:HH:mm:ss.fff}    {value.Stage}    {value.Message}";
            disk?.Write(line);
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
    private readonly IRecoveryPreferences recoveryPreferences;
    public bool AutomaticRecoveryEnabled => session.Recovery.Enabled;
    public string RecoveryState => AutomaticRecoveryEnabled ? "Ativada" : "Desativada";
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
        SelectPromotionsCommand.NotifyCanExecuteChanged();
        SelectFilteredAppsCommand.NotifyCanExecuteChanged();
        GenerateCommand.NotifyCanExecuteChanged();
        LocalCommand.NotifyCanExecuteChanged();
        LoadProfileCommand.NotifyCanExecuteChanged();
        SaveProfileCommand.NotifyCanExecuteChanged();
        SaveLogCommand.NotifyCanExecuteChanged();
        RecoverOrphansCommand.NotifyCanExecuteChanged();
        ToggleRecoveryCommand.NotifyCanExecuteChanged();
    }

    private void ApplyRecoveryPreference(bool enabled)
    {
        session.Recovery.Enabled = enabled;
        OnPropertyChanged(nameof(AutomaticRecoveryEnabled));
        OnPropertyChanged(nameof(RecoveryState));
        Log.Report(new("Recuperação automática", RecoveryState));
    }

    public Task InitializeAsync() => RunAsync("Verificando sessões", async token =>
    {
        try { ApplyRecoveryPreference(await Task.Run(recoveryPreferences.Load, token)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ApplyRecoveryPreference(false);
            Log.RecordError(ex);
            Log.Report(new("Aviso", "Preferência de recuperação indisponível. " + ex.Message));
            Log.Expanded = true;
        }
        await Task.Run(() => session.InitializeAsync(token), token);
    });

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task ToggleRecoveryAsync()
    {
        if (!Idle) return Task.CompletedTask;
        Inspector = Guide.AutoRecovery;
        bool next = !AutomaticRecoveryEnabled;
        return RunAsync("Salvar preferência de recuperação", async token =>
        {
            token.ThrowIfCancellationRequested();
            await recoveryPreferences.SaveAsync(next);
            ApplyRecoveryPreference(next);
        });
    }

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
        await RunAsync("Exportar log", ct => Task.Run(() =>
            session.Recovery.FileAsync(() => UserFiles.ExportLogAsync(path, lines, ct), ct), ct));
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
            var timer = Stopwatch.StartNew();
            Log.Report(new(title, "Iniciando"));
            try
            {
                await work(source.Token);
                Log.Report(new("Pronto", $"{title} • concluído em {timer.Elapsed.TotalSeconds:N1} s", 100));
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                Log.Report(new("Cancelado", "Operação interrompida. Consulte o log se houver pendências de liberação.", 0));
            }
            catch (Exception ex)
            {
                string message = ex.Message;
                if (setup.Password.Length > 0) message = message.Replace(setup.Password, "[oculto]");
                Log.RecordError(ex);
                if (ex is AggregateException group)
                    foreach (var cause in group.Flatten().InnerExceptions)
                        Log.Report(new("Detalhe da falha", setup.Password.Length == 0 ? cause.Message :
                            cause.Message.Replace(setup.Password, "[oculto]"), 0));
                Log.Report(new("Falha", $"{title} após {timer.Elapsed.TotalSeconds:N1} s • {message}", 0));
                Log.Expanded = true;
                if (!closing) dialogs.Alert(message + LogLocation());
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
        catch (ObjectDisposedException) when (!ReferenceEquals(current, active)) { }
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
            Log.Report(new("Encerrado", "Sessão liberada."));
        }
        catch (Exception e)
        {
            Log.Report(new("Recuperação pendente", e.Message));
            dialogs.Alert("A recuperação continuará na próxima abertura.\n" + e.Message);
        }
        finally
        {
            operation.Dispose();
            await Log.DisposeAsync();
        }
    }

    private string LogLocation() => Log.FileError != null
        ? "\n\nLog automático indisponível. Use Exportar log antes de fechar.\n" + Log.FileError
        : Log.LogFile == null ? "" : "\n\nLog da sessão\n" + Log.LogFile;

    [RelayCommand]
    private void OpenLogs()
    {
        if (Log.FileError != null) dialogs.Alert(LogLocation().Trim());
        try { using var folder = Process.Start(new ProcessStartInfo(SessionLog.Folder) { UseShellExecute = true }); }
        catch (Exception ex) { dialogs.Alert(ex.Message); }
    }
}
