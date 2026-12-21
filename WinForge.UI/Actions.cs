using CommunityToolkit.Mvvm.Input;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public sealed partial class StudioViewModel
{
    private const string ImageFilter = "Imagem do Windows|*.iso;*.wim;*.esd";

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task OpenAsync()
    {
        if (!Idle || dialogs.Open(ImageFilter).FirstOrDefault() is not string path) return;
        bool fromApps = View == 1;
        await RunAsync("Abrir imagem", async token =>
        {
            await OpenImageAsync(path, token);
            if (fromApps)
            {
                Page = 1;
                await ReadAppsAsync(token);
            }
        });
    }

    private async Task OpenImageAsync(string path, CancellationToken token)
    {
        bool replacing = HasSource;
        Log.Report(new("Origem", Path.GetFileName(path)));
        ImageSource result;
        try { result = await Task.Run(() => session.OpenAsync(path, token), token); }
        catch
        {
            // Uma falha ao liberar a cópia anterior pode invalidar a sessão.
            // Se ela continuar aberta, preserve também suas seleções e seu inventário.
            if (replacing && !HasSource) ClearSource();
            throw;
        }
        ClearSource();
        Editions = result.Editions.Select(d => new EditionRow(d)).ToArray();
        foreach (var row in Editions) row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Summary));
        Boots = result.Boot.Select(d => new EditionRow(d)).ToArray();
        Boot = Boots.FirstOrDefault(b => b.Data.Index == 2) ?? Boots.FirstOrDefault();
        Primary = Editions.First();
        Inspector = Guide.Editions;
        Filter();
    }

    private void ClearSource()
    {
        if (Primary != null)
        {
            setup.Password = setup.ConfirmErase = "";
            SetOptions(setup);
            FeatureSource = null;
        }
        scans.Clear();
        Primary = Boot = null;
        Editions = Boots = [];
        Product = null;
        Query = "";
        Page = 0;
    }

    [RelayCommand] private void Payload() => FeatureSource = FeatureSource == null ? dialogs.Folder() : null;

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task LocalAsync()
    {
        if (!Idle) return;
        var paths = dialogs.Open("Instaladores e scripts|*.msi;*.msix;*.exe;*.ps1;*.bat", true);
        if (paths.Length == 0) return;
        await RunAsync("Examinar instaladores", async ct =>
        {
            foreach (var path in paths)
            {
                var app = await Task.Run(() => Provision.LocalAsync(path, ct), ct);
                Enqueue(app);
            }
        });
    }

    [RelayCommand] private void AddApp(AppRow app) => Enqueue(app.App);
    private QueueRow CreateQueueRow(Software app)
    {
        var row = new QueueRow(app, Refresh);
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(QueueRow.Arguments)) Inspector = row.Help; };
        return row;
    }
    private void Enqueue(Software app)
    {
        var row = CreateQueueRow(app);
        Queue.Add(row);
        Inspector = row.Help;
    }
    [RelayCommand] private void RemoveApp(QueueRow item) => Queue.Remove(item);
    [RelayCommand] private void Up(QueueRow item) => Reorder(item, Queue.IndexOf(item) - 1);
    [RelayCommand] private void Down(QueueRow item) => Reorder(item, Queue.IndexOf(item) + 1);
    public void Reorder(QueueRow item, int index)
    {
        if (index >= 0 && index < Queue.Count && Queue.Contains(item) && Idle) Queue.Move(Queue.IndexOf(item), index);
    }
    [RelayCommand]
    private void Drivers()
    {
        if (dialogs.Folder() is string folder)
            Integrations.Add(new(folder, true, false, true, Refresh));
    }
    [RelayCommand]
    private void Updates()
    {
        foreach (var path in dialogs.Open("Atualizações do Windows|*.cab;*.msu", true))
            Integrations.Add(new(path, false, false, true, Refresh));
    }
    [RelayCommand] private void RemoveIntegration(Integration row) => Integrations.Remove(row);

    [RelayCommand]
    private void UsePreset(ProfileRow? row)
    {
        if (!Idle) return;
        if (row != null && !dialogs.Confirm($"Substituir os ajustes e serviços por “{row.Preset.Name}”?\n\n{row.Count}\n{row.Preset.Summary}")) return;
        var ids = row?.Preset.Ids.ToHashSet(StringComparer.Ordinal);
        batch = true;
        try
        {
            foreach (var t in Tweaks.Concat(Services))
            {
                t.Mode = 2;
                t.Selected = ids?.Contains(((TweakDefinition)t.Item).Id) ?? false;
            }
        }
        finally { batch = false; }
        Inspector = row?.Help ?? Guide.Presets;
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task GenerateAsync(string type)
    {
        if (!Idle) return;
        if (Primary == null) { dialogs.Alert("Abra uma imagem e selecione a edição principal."); return; }
        bool iso = type == "iso";
        string ext = iso ? "iso" : type == "esd" ? "esd" : "wim";
        var target = dialogs.Save($"{ext.ToUpperInvariant()}|*.{ext}", "WinForge." + ext);
        if (target == null) return;
        if (!Path.GetExtension(target).Equals("." + ext, StringComparison.OrdinalIgnoreCase))
        {
            dialogs.Alert("A extensão do arquivo deve corresponder ao tipo de saída.");
            return;
        }
        var snapshot = Snapshot();
        string warning = setup.Partition ? $"\n\nATENÇÃO • A mídia APAGARÁ O DISCO {setup.DiskNumber} no computador de destino." : "";
        if (ImageBuild is int build)
        {
            var mismatches = Review.Where(row => row.Help.HasMetadata && !Catalog.SupportsBuild(row.Help, build))
                .Select(row => row.Help.Title).ToList();
            if (mismatches.Count > 0)
                warning += $"\n\nFora da faixa prevista para a build {build}. Estas alterações podem não ter efeito.\n• " +
                    string.Join("\n• ", mismatches);
        }
        if (HasPendingRemovals)
            warning += "\n\n" + PendingNotice + " Se algum pacote estiver ausente, protegido ou com versão diferente, a geração será interrompida. Para conferir antes, use Conferir apps.";
        int signInCount = snapshot.FirstSignInApps.Count + snapshot.FirstSignInFamilies.Count;
        if (signInCount != 0)
            warning += $"\n\nO WinForge verificará {signInCount} aplicativo(s) na imagem e tentará removê-los pelo PowerShell no primeiro acesso de cada nova conta.";
        if (snapshot.Tweaks.ContainsKey("ui-minimal-start-pins"))
            warning += "\n\nOs fixados iniciais serão substituídos nas edições compatíveis do Windows 11 Pro, Enterprise ou Education a partir do 24H2 com KB5062660.";
        if (setup.Password.Length > 0) warning += "\nA senha temporária ficará legível na ISO.";
        if (Queue.Count > 0) warning += "\nOs programas escolhidos serão incorporados e executados no sistema de destino. Confirme a origem e os argumentos.";
        if (!dialogs.Confirm($"{Summary}\n\nDestino\n{target}{warning}\n\nConfirmar a geração?")) return;
        var request = new BuildRequest(snapshot, Primary.Data.Index, Editions.Where(e => e.Keep).Select(e => e.Data.Index).ToArray(),
            Boot?.Data.Index ?? 0, Unlock.Selected, target);
        Product = null;
        await RunAsync("Gerar " + ext.ToUpperInvariant(), async ct =>
        {
            var result = await Task.Run(() => session.BuildAsync(request, ct), ct);
            Product = result.Path + (result.Hash.Length > 0 ? "\nSHA-256   " + result.Hash : "");
            Log.Report(new("Saída gerada", Product, 100));
        });
    }
}
