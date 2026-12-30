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
            if (fromApps && !HasProfileApps)
            {
                Page = 1;
                await ReadAppsAsync(token);
            }
        });
    }

    private async Task OpenImageAsync(string path, CancellationToken token)
    {
        bool replacing = HasSource;
        var pending = !replacing ? SelectedProfileApps().ToArray() : [];
        var families = !replacing ? pendingFamilies.Where(row => row.Selected).Select(row => (string)row.Item).ToArray() : [];
        var requestedImage = waitingForMedia;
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
        foreach (var row in Editions) row.PropertyChanged += (_, _) =>
        {
            PreviewText = null;
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(HasEditionNotice));
            OnPropertyChanged(nameof(EditionNotice));
        };
        Boots = result.Boot.Select(d => new EditionRow(d)).ToArray();
        Boot = Boots.FirstOrDefault(b => b.Data.WimBootable == true) ??
            Boots.FirstOrDefault(b => b.Data.Index == 2) ?? Boots.FirstOrDefault();
        var match = requestedImage?.Match(result.Editions, result.Boot);
        Primary = Editions.FirstOrDefault(row => row.Data == match?.Primary) ?? Editions.First();
        if (match != null)
        {
            foreach (var row in Editions) row.Keep = row == Primary || match.Retained.Contains(row.Data);
            if (match.Boot != null) Boot = Boots.Single(b => b.Data == match.Boot);
            if (match.Warnings.Length > 0)
            {
                foreach (var warning in match.Warnings) Log.Report(new("Perfil", warning));
                dialogs.Info("A mídia difere do perfil. Confira a edição e as seleções antes de gerar.\n\n" +
                    DifferenceSummary(match.Warnings));
            }
        }
        if (pending.Length > 0 || families.Length > 0)
        {
            batch = true;
            try { SetProfileApps(pending, families); }
            finally { batch = false; }
        }
        Inspector = Guide.Editions;
        Filter();
    }

    private void ClearSource()
    {
        if (Primary != null)
        {
            setup.Password = setup.ConfirmErase = "";
            setup.OmitLocalPassword = false;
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
    [RelayCommand] private void Earlier(Integration row) => MoveIntegration(row, -1);
    [RelayCommand] private void Later(Integration row) => MoveIntegration(row, 1);

    private void MoveIntegration(Integration row, int step)
    {
        if (!Idle) return;
        int from = Integrations.IndexOf(row);
        if (from < 0) return;
        for (int i = from + step; i >= 0 && i < Integrations.Count; i += step)
        {
            if (row.Driver != Integrations[i].Driver) continue;
            Integrations.Move(from, i);
            return;
        }
    }

    [RelayCommand]
    private void UsePreset(ProfileRow? row)
    {
        if (!Idle) return;
        var ids = row?.Preset.Ids.ToHashSet(StringComparer.Ordinal);
        var active = Tweaks.Concat(Services).Where(c => c.Selected).ToArray();
        if (row != null)
        {
            int retained = active.Count(c => ids!.Contains(c.Help.Id));
            int reset = active.Count(c => ids!.Contains(c.Help.Id) && c.IsService && c.Mode != 2);
            string delta = $"Adicionar {ids!.Count - retained}   •   Manter {retained - reset}   •   Remover {active.Length - retained}";
            if (reset > 0) delta += $"\nMudar {reset} serviço(s) para Desativado.";
            if (!dialogs.Confirm($"Substituir os ajustes e serviços por “{row.Preset.Name}”?\n\n" +
                $"{row.Count}\n{row.Preset.Summary}\n\n{delta}\n\nOs ajustes incluem políticas do Iniciar e do OneDrive. " +
                "Seleções de pacotes, primeiro acesso e fila de programas continuam como estão.")) return;
        }
        else if (active.Length != 0 && !dialogs.Confirm($"Desmarcar {active.Length} ajuste(s) e serviço(s) do projeto?")) return;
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
    private async Task PreviewPlanAsync()
    {
        if (!Idle || Primary == null || session is not IPreviewSession reader) return;
        var snapshot = Snapshot();
        int primary = Primary.Data.Index, boot = Boot?.Data.Index ?? 0;
        var retain = Editions.Where(e => e.Keep).Select(e => e.Data.Index).ToArray();
        bool advanced = Unlock.Selected;
        PreviewText = null;
        string? checkedPlan = null;
        await RunAsync("Conferir plano na imagem", async ct =>
        {
            var preview = await Task.Run(() => reader.PreviewAsync(snapshot, primary, retain, boot, advanced, ct), ct);
            ct.ThrowIfCancellationRequested();
            checkedPlan = preview;
        });
        // O encerramento da operação atualiza os bindings e invalida a prévia anterior.
        if (!closing) PreviewText = checkedPlan;
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task GenerateAsync(string type)
    {
        if (!Idle) return;
        if (Primary == null) { dialogs.Alert("Abra uma imagem e selecione a edição principal."); return; }
        bool iso = type == "iso";
        if (setup.Partition && !iso)
        {
            dialogs.Alert("O particionamento automático exige uma ISO com boot.wim e autounattend.xml. Para exportar uma imagem avulsa, desative o particionamento em Instalação.");
            return;
        }
        if (setup.Partition && !Provision.CanPartition(setup))
        {
            dialogs.Alert("Em Instalação, informe o número do disco de 0 a 255 e confirme com APAGAR seguido de espaço e do mesmo número.");
            return;
        }
        if (Split.Selected && (!iso || Compression.Selected))
        {
            dialogs.Alert("Para dividir o WIM, escolha Gerar ISO e desmarque a compressão ESD.");
            return;
        }
        string ext = iso ? "iso" : type == "esd" ? "esd" : "wim";
        var target = dialogs.Save($"{ext.ToUpperInvariant()}|*.{ext}", "WinForge." + ext);
        if (target == null) return;
        if (!Path.GetExtension(target).Equals("." + ext, StringComparison.OrdinalIgnoreCase))
        {
            dialogs.Alert("A extensão do arquivo deve corresponder ao tipo de saída.");
            return;
        }
        var snapshot = Snapshot();
        var ordered = OrderedEditions();
        string[] setupWarnings;
        try
        {
            snapshot.Iso.Validate();
            setupWarnings = iso ? SetupCompatibility.Validate(snapshot, ordered,
                Boots.Select(b => b.Data).ToArray(), Boot?.Data.Index ?? 0,
                Queue.Count != 0 || snapshot.Resolve().Any(t => t.Command != null)) : [];
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            dialogs.Alert(Log.Redact(error.Message));
            return;
        }
        string warning = setup.Partition ? $"\n\nATENÇÃO • A mídia APAGARÁ O DISCO {setup.DiskNumber} no computador de destino." : "";
        if (iso) warning += $"\nGravador • {Writers[WriterIndex]}   Rótulo • {snapshot.Iso.Label}";
        foreach (var detail in setupWarnings) warning += "\n\n" + detail;
        if (ImageBuild is int build)
        {
            var mismatches = Review.Where(row => row.Help.HasMetadata && !Compatible(row.Help))
                .Select(row => row.Help.Title).ToList();
            if (mismatches.Count > 0)
                warning += $"\n\nSuporte não confirmado nesta edição da build {build}. Estas alterações podem não ter efeito.\n• " +
                    string.Join("\n• ", mismatches);
        }
        if (HasPendingRemovals)
            warning += "\n\n" + PendingNotice + " Se algum pacote estiver ausente, protegido ou com versão diferente, a geração será interrompida. Para conferir antes, use Conferir apps.";
        int signInCount = snapshot.FirstSignInApps.Count + snapshot.FirstSignInFamilies.Count;
        if (signInCount != 0)
            warning += $"\n\nO WinForge verificará {signInCount} aplicativo(s) na imagem e tentará removê-los pelo PowerShell no primeiro acesso de cada nova conta.";
        if (snapshot.Tweaks.ContainsKey(Catalog.PinsId))
            warning += Compatible(Catalog.FindTweak(Catalog.PinsId).Help)
                ? "\n\nTodos os fixados da edição principal serão substituídos no primeiro acesso. Aplicativos ausentes podem ficar sem ícone."
                : "\n\nA edição principal não tem suporte confirmado ao layout. O WinForge preservará seus fixados.";
        if (iso && !setup.OmitLocalPassword && setup.Password.Length > 0) warning += "\n\n" + PasswordNotice;
        if (Queue.Count > 0) warning += "\nOs programas escolhidos serão incorporados e executados no sistema de destino. Confirme a origem e os argumentos.";
        string scope = StudioSession.EditionScope(ordered, iso, snapshot.Setup.Partition);
        string editionWarning = scope.Length == 0 ? "" : "\n\n" + scope;
        // Os dois diálogos e a execução usam a mesma seleção de disco, edições e permissões.
        var request = new BuildRequest(snapshot, Primary.Data.Index, Editions.Where(e => e.Keep).Select(e => e.Data.Index).ToArray(),
            Boot?.Data.Index ?? 0, Unlock.Selected, target);
        string summary = Summary;
        if (iso && snapshot.Setup.Partition &&
            !dialogs.Confirm($"A instalação automática apagará todas as partições do disco {snapshot.Setup.DiskNumber} no computador de destino. " +
                "Isso pode acontecer em qualquer computador iniciado em UEFI com esta mídia.\n\n" +
                Provision.RecoveryLayout + editionWarning + "\n\nVerifique a numeração dos discos e o backup antes de prosseguir. " +
                "A ativação do WinRE deve ser conferida após a instalação.\n\nConfirma a criação de uma mídia com apagamento automático?")) return;
        if (!dialogs.Confirm($"{summary}{editionWarning}\n\nDestino\n{target}{warning}\n\nConfirmar a geração?")) return;
        Product = null;
        await RunAsync("Gerar " + ext.ToUpperInvariant(), async ct =>
        {
            var result = await Task.Run(() => session.BuildAsync(request, ct), ct);
            Product = result.Path + (result.Hash.Length > 0 ? "\nSHA-256   " + result.Hash : "");
            if (result.ReportPath != null) Product += "\nRelatório   " + result.ReportPath;
            Log.Report(new("Saída gerada", Product, 100));
        });
    }
}
