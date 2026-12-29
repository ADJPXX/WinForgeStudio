using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinForge.Core;

namespace WinForge.UI;

public sealed partial class StudioViewModel
{
    [ObservableProperty] private bool workspaceExpanded;
    [ObservableProperty] private string currentWorkspace = "Verificando a pasta de trabalho…";
    [ObservableProperty] private string nextWorkspace = "";
    [ObservableProperty] private string workspaceWarning = "";

    private static string DescribeWorkspace(WorkspaceStatus status) =>
        $"{status.Path}  •  {status.FreeBytes / 1073741824m:N1} GiB livres";

    private async Task LoadWorkspaceAsync(WorkspaceSettings settings, CancellationToken token)
    {
        if (session is not IWorkspaceSession storage) return;
        try
        {
            var current = await Task.Run(() => storage.LoadWorkspace(settings), token);
            CurrentWorkspace = DescribeWorkspace(current);
            Log.Report(new("Pasta de trabalho", CurrentWorkspace));
            WorkspaceWarning = string.Join(Environment.NewLine, current.Warnings);
            if (current.Warnings.Length > 0)
            {
                WorkspaceExpanded = true;
                foreach (string warning in current.Warnings) Log.Report(new("Aviso", warning));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            CurrentWorkspace = "Pasta de trabalho indisponível";
            WorkspaceWarning = "Não foi possível aplicar a preferência. Confira a pasta e o log. " + error.Message;
            WorkspaceExpanded = true;
            Log.RecordError(error);
            Log.Report(new("Aviso", WorkspaceWarning));
            Log.Expanded = true;
        }
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task ChooseWorkspaceAsync()
    {
        if (!Idle || dialogs.WorkspaceFolder() is not string parent) return Task.CompletedTask;
        return SaveWorkspaceAsync(parent);
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task RestoreWorkspaceAsync() => Idle ? SaveWorkspaceAsync(null) : Task.CompletedTask;

    private Task SaveWorkspaceAsync(string? parent)
    {
        Inspector = Guide.Workspace;
        return RunAsync("Salvar pasta de trabalho", async token =>
        {
            if (session is not IWorkspaceSession storage)
                throw new InvalidOperationException("A sessão não aceita troca da pasta de trabalho.");
            // Uma vez criada a raiz, persista também a referência para a recuperação posterior.
            var selected = await Task.Run(() => storage.ChooseWorkspace(parent), token);
            await recoveryPreferences.SaveWorkspaceAsync(selected.Settings);
            NextWorkspace = "Ao reabrir o WinForge • " + DescribeWorkspace(selected);
            Log.Report(new("Pasta de trabalho", NextWorkspace));
        });
    }
}
