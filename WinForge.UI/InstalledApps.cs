using CommunityToolkit.Mvvm.Input;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public sealed partial class StudioViewModel
{
    private const int InstalledWindows = 12;
    private Choice[] installedRows = [];
    private string? reportName;
    private int reportWarnings;
    public bool ShowInstalled => KindIndex == InstalledWindows;
    public bool ShowImageTools => !ShowInstalled;

    private string InstalledSummary => reportName is null
        ? "Nenhum relatório aberto. A consulta é opcional e não altera a ISO."
        : $"{ComponentList.Count()} de {installedRows.Length} entradas  •  {reportName}" +
          (reportWarnings == 0 ? "" : $"  •  Leitura parcial. {reportWarnings} aviso(s) no inspetor.");

    [RelayCommand]
    private void ToggleInstalled()
    {
        RiskIndex = 0;
        AppFilter = "";
        KindIndex = ShowInstalled ? 0 : InstalledWindows;
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task SaveInventoryScriptAsync()
    {
        if (!Idle || dialogs.Save("Script do PowerShell|*.ps1", "Export-WinForgeApps.ps1") is not string path) return;
        await RunAsync("Salvar script de inventário", token => Task.Run(() =>
            UserFiles.SaveInventoryScriptAsync(path, token), token));
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task LoadInstalledAppsAsync()
    {
        if (!Idle || dialogs.Open("Relatório de aplicativos|*.apps.json;*.json").FirstOrDefault() is not string path) return;
        await RunAsync("Abrir relatório de aplicativos", async token =>
        {
            var (rows, warnings) = await Task.Run(async () =>
            {
                var report = await InstalledAppReport.LoadAsync(path, token).ConfigureAwait(false);
                var entries = new List<Choice>(report.Entries.Count);
                foreach (var app in report.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    entries.Add(InstalledRow(app));
                }
                return (entries.OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase).ToArray(), report.Warnings);
            }, token);
            token.ThrowIfCancellationRequested();
            installedRows = rows;
            reportWarnings = warnings.Count;
            reportName = Path.GetFileName(path);
            installedGuide = warnings.Count == 0 ? Guide.InstalledApps : Guide.InstalledApps with
            {
                Risks = Guide.InstalledApps.Risks + "\n\nAvisos do relatório importado\n" + string.Join("\n", warnings)
            };
            searchRows = null;
            AppFilter = "";
            KindIndex = InstalledWindows;
            Inspector = installedGuide;
            OnPropertyChanged(nameof(InstalledGuide));
            Filter();
            Log.Report(new("Relatório de aplicativos", $"{rows.Length} entradas de consulta e {warnings.Count} avisos.", 100));
        });
    }

    private Help installedGuide = Guide.InstalledApps;
    public Help InstalledGuide => installedGuide;

    private IEnumerable<Choice> FilterInstalledApps()
    {
        string text = SearchIndex.Normalize(AppFilter.Trim());
        return text.Length == 0 ? installedRows :
            installedRows.Where(row => SearchIndex.For(row.Help).Contains(text));
    }

    private Choice InstalledRow(InstalledAppEntry entry)
    {
        var (kind, description) = entry.Kind switch
        {
            "Appx" => ("Appx da conta", "O Windows registrou o pacote para a conta que gerou o relatório."),
            "Provisioned" => ("Appx provisionado", "O Windows consultado indicou este pacote no provisionamento para novas contas."),
            "Start" => ("Menu Iniciar", "O Iniciar da conta informou esta entrada. Um atalho pode abrir um site ou oferecer um download."),
            "Win32" => ("Programa Win32", "A instalação consultada tem um registro de desinstalação. Esse registro pode ser residual."),
            _ => throw new InvalidDataException("Origem inválida no relatório de aplicativos.")
        };
        string package = entry.Kind == "Start" && entry.Identity.Contains('!')
            ? entry.Identity.Split('_', 2)[0] : entry.Identity;
        var known = entry.Kind != "Win32" ? KnownAppNames.GetValueOrDefault(package) : null;
        string title = known?.Title ?? entry.Name;
        string details = string.Join("  •  ", new[] { "Windows instalado", kind, entry.Version, entry.Publisher }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var help = new Help(title, "Windows instalado • " + kind, description +
            (known is null ? "" : "\n\n" + known.Description),
            "Compare esta entrada com os aplicativos da edição para investigar o que apareceu após a instalação.",
            "O relatório é externo e pode vir de outra máquina ou conta. O WinForge nunca usa esses dados para remover pacotes ou executar comandos.",
            Risk.Safe, $"{kind}\nNome • {entry.Name}\nIdentificador • {entry.Identity}\nVersão • {entry.Version}\nPublicador • {entry.Publisher}\nSomente leitura.")
            { SearchKeywords = known?.SearchKeywords ?? [] };
        return new Choice(entry, help, "Installed", details, Changed) { Available = false };
    }
}
