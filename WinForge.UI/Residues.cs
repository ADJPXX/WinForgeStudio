using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public sealed record ResidueRow(IsolatedResidue Item) : IGuide
{
    public string Detail => string.Join("   •   ", new[]
    {
        Item.SizeBytes is long bytes ? Size(bytes) : "Tamanho indisponível",
        Item.Entries > 0 ? $"{Item.Entries:N0} entradas lidas" : null,
        Item.IsolatedAtUtc?.ToLocalTime().ToString("g"), Item.BlockReason
    }.Where(s => !string.IsNullOrEmpty(s)));
    internal static string Size(decimal bytes) => bytes switch
    {
        < 1048576 => $"{bytes:N0} bytes",
        < 1073741824 => $"{bytes / 1048576m:N1} MiB",
        _ => $"{bytes / 1073741824m:N1} GiB"
    };
    public Help Help => Guide.Residues with
    {
        Technical = Guide.Residues.Technical + "\n\n" + Item.Path + "\n" + Detail +
            (Item.Origin is null ? "" : "\nOrigem • " + Item.Origin)
    };
}

public sealed partial class StudioViewModel
{
    [ObservableProperty] private bool showingResidues;
    [ObservableProperty] private string residueStatus = "";
    [ObservableProperty] private ResidueRow[] residues = [];

    private void HideResidues()
    {
        ShowingResidues = false;
        Residues = [];
    }

    private static string SummarizeResidues(IReadOnlyList<IsolatedResidue> items)
    {
        if (items.Count == 0) return "Nenhuma pasta isolada.";
        var volumes = items.GroupBy(i => Path.GetPathRoot(i.Path), StringComparer.OrdinalIgnoreCase);
        return string.Join("\n", volumes.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            string name = string.IsNullOrEmpty(group.Key) ? "Volume não identificado" : group.Key;
            int unknown = group.Count(item => item.SizeBytes == null);
            string measured = unknown == group.Count() ? "Tamanho indisponível" :
                $"{ResidueRow.Size(group.Sum(item => (decimal)(item.SizeBytes ?? 0)))} medidos";
            return $"{name}  •  {group.Count()} pasta(s)  •  {measured}" +
                (unknown == 0 ? "" : $"  •  Total incompleto, {unknown} sem medição segura");
        }));
    }

    private Task UpdateResiduesAsync(IResidueSession source, IsolatedResidue? confirmed = null) =>
        RunAsync(confirmed == null ? "Medir pastas isoladas" : "Excluir resíduo confirmado", async ct =>
        {
            // A sessão invalida as autorizações anteriores assim que inicia uma nova consulta.
            // Em caso de cancelamento ou falha, não ofereça botões para essas linhas antigas.
            Residues = [];
            ShowingResidues = true;
            bool updated = false;
            try
            {
                if (confirmed != null)
                {
                    ResidueStatus = "Conferindo a origem e as montagens antes da exclusão…";
                    await Task.Run(() => source.DeleteResidueAsync(confirmed, ct), ct);
                    Log.Report(new("Resíduos", "Cópia isolada excluída • " + confirmed.Path));
                }
                ResidueStatus = "Medindo as pastas isoladas por volume…";
                Log.Report(new("Resíduos", ResidueStatus) { ResetPercent = true });
                var items = await Task.Run(() => source.ListResiduesAsync(ct), ct);
                ct.ThrowIfCancellationRequested();
                ResidueStatus = SummarizeResidues(items);
                Residues = items.Select(item => new ResidueRow(item)).ToArray();
                updated = true;
            }
            finally
            {
                if (!updated) ResidueStatus = "Lista desatualizada. Use Atualizar para conferir as pastas restantes.";
            }
        });

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task RefreshResiduesAsync()
    {
        if (!Idle || !ShowingResidues || session is not IResidueSession source) return;
        Inspector = Guide.Residues;
        await UpdateResiduesAsync(source);
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private void CopyResidueDiagnostic()
    {
        if (!Idle || !ShowingResidues) return;
        Inspector = Guide.Residues;
        try
        {
            dialogs.CopyText(Guide.ResidueDiagnostic);
            Log.Report(new("Resíduos", "Comando copiado para o PowerShell. A consulta apenas lista as montagens do DISM."));
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.ExternalException
            or InvalidOperationException or System.Threading.ThreadStateException or System.Security.SecurityException)
        {
            Log.RecordError(error);
            dialogs.Alert("Não foi possível copiar o comando. Confira a área de transferência e tente novamente.\n\n" +
                Guide.ResidueDiagnostic);
        }
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task ShowResiduesAsync()
    {
        if (!Idle || session is not IResidueSession source) return;
        if (ShowingResidues) { HideResidues(); return; }
        Inspector = Guide.Residues;
        await UpdateResiduesAsync(source);
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task DeleteResidueAsync(ResidueRow? row)
    {
        if (!Idle || session is not IResidueSession source || row?.Item.CanDelete != true ||
            !ShowingResidues || !Residues.Any(r => ReferenceEquals(row, r))) return;
        if (!dialogs.Confirm("Excluir definitivamente esta cópia de trabalho isolada?\n\n" +
            row.Item.Path + "\n" + row.Detail + "\n\nOrigem • " + row.Item.Origin +
            "\n\nO WinForge verificará a pasta e consultará o DISM duas vezes. A exclusão não usa a Lixeira. " +
            "Cancelar depois do início da exclusão não restaura arquivos já removidos.")) return;
        await UpdateResiduesAsync(source, row.Item);
    }
}
