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

    public virtual string? WorkspaceFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Escolha uma pasta local NTFS para os trabalhos do WinForge" };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public virtual string? Save(string filter, string name)
    {
        var dlg = new SaveFileDialog { Filter = filter, FileName = name, AddExtension = true, OverwritePrompt = true };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public virtual string? SaveDiagnostic()
    {
        // A publicação exige um arquivo novo. Não oferecer a substituição de um ZIP existente.
        var dialog = new SaveFileDialog
        {
            Title = "Escolha um novo arquivo para o diagnóstico",
            FileName = $"WinForge-Diagnostico-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            Filter = "Diagnóstico do WinForge|*.zip", DefaultExt = ".zip",
            AddExtension = true, CheckPathExists = true, OverwritePrompt = false
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public virtual bool Confirm(string text) => MessageBox.Show(text, "WinForge Studio", MessageBoxButton.YesNo,
        MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    public virtual void Alert(string text) => MessageBox.Show(text, "WinForge Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
    public virtual void Info(string text) => MessageBox.Show(text, "WinForge Studio", MessageBoxButton.OK, MessageBoxImage.Information);
    public virtual void CopyText(string text) => Clipboard.SetText(text);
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

    private volatile string[] passwordMasks = [];
    internal void SetPasswordMask(string password)
    {
        // Cobrir o texto original e as duas representações comuns em mensagens de erro do XML.
        passwordMasks = password.Length == 0 ? [] : new[]
        {
            System.Security.SecurityElement.Escape(password)!,
            password.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;"),
            password
        }.Distinct(StringComparer.Ordinal).ToArray();
    }

    internal string Redact(string text)
    {
        foreach (var mask in passwordMasks) text = text.Replace(mask, "[oculto]", StringComparison.Ordinal);
        return text;
    }

    public ValueTask DisposeAsync()
    {
        passwordMasks = [];
        return disk?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    public ConsoleModel() : this(Application.Current?.Dispatcher) { }
    internal ConsoleModel(System.Windows.Threading.Dispatcher? dispatcher) => this.dispatcher = dispatcher;
    private readonly System.Windows.Threading.Dispatcher? dispatcher;
    private const int DisplayLimit = 600;
    private readonly object sync = new();
    private readonly Queue<string> pending = new();
    private MediaProgress? latest;
    private bool pendingUnknown;
    private double pendingPercent;
    private readonly Queue<string> entries = new();
    private int characters;
    private long omitted;
    private bool scheduled;
    private readonly BatchCollection<string> lines = [];
    public ObservableCollection<string> Lines => lines;
    [ObservableProperty] private string stage = "Pronto";
    [ObservableProperty] private string message = "Nenhuma operação em andamento";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Percentage))] private double percent;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Percentage))] private bool unknown;
    public string Percentage => Unknown ? "" : $"{Percent:0}%";
    [ObservableProperty] private bool expanded;

    public void Report(MediaProgress value)
    {
        // Mensagens do motor podem chegar diretamente, sem passar pelo tratamento de exceções.
        // Filtrar antes de abreviar para não deixar o início da senha na fronteira do corte.
        if (passwordMasks.Length != 0)
            value = value with { Stage = Redact(value.Stage), Message = Redact(value.Message) };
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
            // Manter a última porcentagem da etapa mesmo quando o início do lote
            // já saiu da janela visível de 600 linhas.
            if (value.ResetPercent)
            {
                pendingPercent = 0;
                pendingUnknown = true;
            }
            if (value.Stage != latest?.Stage || value.Percent.HasValue) pendingUnknown = !value.Percent.HasValue;
            if (value.Percent is double percentage) pendingPercent = percentage;
            latest = value;
            if (dispatcher == null)
            {
                Publish(value, pendingUnknown, pendingPercent);
                Lines.Add(line);
                if (Lines.Count > DisplayLimit) Lines.RemoveAt(0);
                return;
            }
            if (dispatcher.HasShutdownStarted) return;
            if (pending.Count == DisplayLimit) pending.Dequeue();
            pending.Enqueue(line);
            if (scheduled) return;
            scheduled = true;
        }
        dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, Drain);
    }

    private void Drain()
    {
        string[] batch;
        MediaProgress item;
        bool indeterminate;
        double percentage;
        lock (sync)
        {
            batch = pending.ToArray();
            pending.Clear();
            item = latest!;
            indeterminate = pendingUnknown;
            percentage = pendingPercent;
            scheduled = false;
        }
        Publish(item, indeterminate, percentage);
        lines.AppendLast(batch, DisplayLimit);
    }

    private void Publish(MediaProgress item, bool indeterminate, double percentage)
    {
        Unknown = indeterminate;
        Stage = item.Stage;
        Percent = percentage;
        Message = item.Message;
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
    private bool checkingMounts;
    public bool CleanupPending => !checkingMounts && session.Recovery.LastCheck == MountCheck.Pending;
    public string CleanupStatus => checkingMounts ? "Verificando montagens…" : session.Recovery.LastCheck switch
    {
        MountCheck.Pending => "Verificação pendente. Consulte o log.",
        MountCheck.Isolated => "Resíduos isolados. Caminho no log.",
        MountCheck.Recovered => "Montagens recuperadas.",
        MountCheck.Clear => "Nenhuma montagem pendente.",
        _ => "Montagens ainda não verificadas."
    };

    private void NotifyCleanup()
    {
        OnPropertyChanged(nameof(CleanupStatus));
        OnPropertyChanged(nameof(CleanupPending));
    }

    private async Task CheckMountsAsync(bool manual, CancellationToken token)
    {
        HideResidues();
        checkingMounts = true;
        NotifyCleanup();
        try
        {
            await Task.Run(() => manual ? session.RecoverOrphansAsync(token) : session.InitializeAsync(token), token);
        }
        finally
        {
            checkingMounts = false;
            NotifyCleanup();
        }
    }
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
        LoadInstalledAppsCommand.NotifyCanExecuteChanged();
        SaveInventoryScriptCommand.NotifyCanExecuteChanged();
        SelectPromotionsCommand.NotifyCanExecuteChanged();
        SelectFilteredAppsCommand.NotifyCanExecuteChanged();
        GenerateCommand.NotifyCanExecuteChanged();
        PreviewPlanCommand.NotifyCanExecuteChanged();
        LocalCommand.NotifyCanExecuteChanged();
        LoadProfileCommand.NotifyCanExecuteChanged();
        SaveProfileCommand.NotifyCanExecuteChanged();
        SaveLogCommand.NotifyCanExecuteChanged();
        ExportDiagnosticCommand.NotifyCanExecuteChanged();
        SelectOneDriveCommand.NotifyCanExecuteChanged();
        RecoverOrphansCommand.NotifyCanExecuteChanged();
        ShowResiduesCommand.NotifyCanExecuteChanged();
        RefreshResiduesCommand.NotifyCanExecuteChanged();
        CopyResidueDiagnosticCommand.NotifyCanExecuteChanged();
        DeleteResidueCommand.NotifyCanExecuteChanged();
        ChooseWorkspaceCommand.NotifyCanExecuteChanged();
        RestoreWorkspaceCommand.NotifyCanExecuteChanged();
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
        WorkspaceSettings workspace = new(null, []);
        try
        {
            var settings = await Task.Run(recoveryPreferences.LoadSettings, token);
            ApplyRecoveryPreference(settings.AutomaticRecovery);
            workspace = settings.Workspace;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ApplyRecoveryPreference(false);
            Log.RecordError(ex);
            Log.Report(new("Aviso", "Preferência de recuperação indisponível. " + ex.Message));
            Log.Expanded = true;
        }
        await LoadWorkspaceAsync(workspace, token);
        await CheckMountsAsync(false, token);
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
            if (next && session.Recovery.LastCheck == MountCheck.Pending)
                await CheckMountsAsync(false, token);
        });
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task RecoverOrphansAsync()
    {
        if (!Idle) return Task.CompletedTask;
        Inspector = Guide.Recovery;
        return RunAsync("Limpar montagens", async token =>
        {
            await CheckMountsAsync(true, token);
            if (session.Recovery.LastCheck == MountCheck.Isolated) Log.Expanded = true;
        });
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task SaveLogAsync()
    {
        if (!Idle || dialogs.Save("Log UTF-8|*.log", "WinForge.log") is not string path) return;
        var lines = Log.Snapshot();
        await RunAsync("Exportar log", ct => Task.Run(() =>
            session.Recovery.FileAsync(() => UserFiles.ExportLogAsync(path, lines, ct), ct), ct));
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task ExportDiagnosticAsync()
    {
        if (!Idle) return;
        Inspector = Guide.Diagnostic;
        if (dialogs.SaveDiagnostic() is not string path) return;
        await RunAsync("Exportar diagnóstico", async ct =>
        {
            var profile = Snapshot();
            var lines = Log.Snapshot();
            string? current = Log.LogFile;
            await Task.Run(() => DiagnosticBundle.ExportAsync(path, profile, lines, current, SessionLog.Folder,
                session as IDiagnosticSession, ct), ct);
            if (!closing) dialogs.Info("Diagnóstico salvo em\n" + path +
                "\n\nO ZIP contém resumos técnicos. Algumas fontes podem estar indisponíveis. " +
                "O WinForge.json do diagnóstico não restaura perfis. Confira os dados antes de compartilhar. Nada foi enviado.");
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
                string message = Log.Redact(ex.Message);
                Log.RecordError(ex);
                if (ex is AggregateException group)
                {
                    var causes = group.Flatten().InnerExceptions;
                    var details = causes.Select(cause => Log.Redact(cause.Message)).Distinct().ToArray();
                    foreach (string detail in details) Log.Report(new("Detalhe da falha", detail, 0));
                    if (details.Length < causes.Count || session.Recovery.LastCheck == MountCheck.Pending)
                        message = string.Join("\n\n", details.Take(3));
                }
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
            NotifyCleanup();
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
        Log.Report(new("Cancelando", Log.Stage == "Gerar ISO" && Log.Message.Contains("IMAPI2")
            ? "O Windows precisa concluir a chamada IMAPI2 em andamento para liberar a mídia. Aguarde."
            : "Aguardando o encerramento das ferramentas e a liberação da imagem."));
        try { current.Cancel(); }
        catch (ObjectDisposedException ex) when (!ReferenceEquals(current, active))
        {
            Trace.TraceInformation("Operação já concluída ao cancelar. {0}", ex.Message);
        }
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
            dialogs.Alert("A recuperação continuará na próxima abertura.\n" + Log.Redact(e.Message));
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
