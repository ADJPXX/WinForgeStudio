using CommunityToolkit.Mvvm.Input;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public sealed partial class StudioViewModel
{
    private StudioProfile Snapshot() => new()
    {
        Image = ProfileImage.Capture(Primary?.Data, Editions.Where(e => e.Keep).Select(e => e.Data), Boot?.Data),
        Setup = setup,
        Tweaks = Tweaks.Concat(Services).Where(c => c.Selected).ToDictionary(
            c => ((TweakDefinition)c.Item).Id, c => c.IsService ? c.Mode + 2 : 0),
        Components = Components.Where(c => c.Selected && c.Available).Select(c => (Component)c.Item)
            .Select(p => new ComponentChange(p.Kind, p.Name, !p.Active)).ToList(),
        FirstSignInApps = firstSignIn.Where(c => c.Selected).Select(c => ((PackageDefinition)c.Item).Id).ToList(),
        FirstSignInFamilies = observedExclusions.Where(c => c.Selected).Select(c => (string)c.Item).ToList(),
        Apps = Queue.Select(q => new AppReference(q.App.Source, q.App.Sha256, q.Arguments)).ToList(),
        Drivers = Integrations.Where(i => i.Driver).Select(i => new DriverFolder(i.Path, i.ToBoot, i.ToInstall)).ToList(),
        Updates = Integrations.Where(i => !i.Driver).Select(i => i.Path).ToList(),
        FeatureSource = FeatureSource, Esd = Compression.Selected, NoPrompt = Prompt.Selected
    };

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task SaveProfileAsync()
    {
        if (!Idle || dialogs.Save("Perfil JSON|*.json", "WinForge.json") is not string path) return;
        await RunAsync("Salvar perfil", async token =>
        {
            var profile = Snapshot();
            await Task.Run(() => session.Recovery.FileAsync(() => profile.SaveAsync(path, token), token), token);
            Log.Report(new("Perfil salvo", path, 100));
            if (!closing) dialogs.Info("Perfil salvo em\n" + path +
                "\n\nGuarde uma cópia fora do disco que será formatado. O JSON guarda referências aos arquivos locais. " +
                "Salve esses arquivos à parte. A senha e as confirmações de segurança não são gravadas.");
        });
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task LoadProfileAsync()
    {
        if (!Idle || dialogs.Open("Perfil JSON|*.json").FirstOrDefault() is not string path) return;
        if (!dialogs.Confirm("Este perfil substituirá as seleções e pode indicar scripts e programas locais. " +
            "Continue apenas se confiar na origem do JSON. Deseja conferir e restaurar as escolhas?")) return;
        await RunAsync("Leitura do perfil", async ct =>
        {
            var profile = await Task.Run(() => session.Recovery.FileAsync(() => StudioProfile.LoadAsync(path, ct), ct), ct);
            Log.Report(new("Perfil lido", $"{profile.Tweaks.Count} ajustes e serviços, {profile.Components.Count} componentes e {profile.FirstSignInApps.Count + profile.FirstSignInFamilies.Count} apps do primeiro acesso."));
            ct.ThrowIfCancellationRequested();
            if (profile.MigratedDiagnostics && !dialogs.Confirm(
                "O perfil antigo usava o nível 1 de diagnóstico. O ajuste atual solicita o nível 0 nas edições que o aceitam. Deseja importar com esse ajuste?"))
                profile.Tweaks.Remove(Catalog.CanonicalId("diagnostics"));
            var queue = await Task.Run(() => profile.MatchAppsAsync(ct), ct);
            ct.ThrowIfCancellationRequested();
            bool needsInventory = profile.Components.Count != 0 || profile.FirstSignInFamilies.Count != 0;
            if (Primary == null && (profile.Image != null || needsInventory))
            {
                if (dialogs.Open(ImageFilter).FirstOrDefault() is not string image) return;
                await OpenImageAsync(image, ct);
            }

            var match = profile.Image?.Match(Editions.Select(e => e.Data), Boots.Select(e => e.Data));
            var target = match?.Primary is { } edition ? Editions.Single(e => e.Data == edition) : Primary;
            var warnings = new List<string>(match?.Warnings ?? []);
            if (match is { Primary: null } && target != null)
                warnings.Add($"A edição principal em uso será {target.Label} ({target.Data.Architecture}).");
            if (match is { Boot: null } && profile.Image?.Boot != null && Boot != null)
                warnings.Add("O índice de inicialização em uso será " + Boot.Label + ".");

            // A prévia da edição de destino é independente da seleção atual até a confirmação.
            var scan = target == Primary ? inventory : null;
            bool advanced = profile.Components.Any(c => c.Kind != "Appx");
            if (needsInventory && target != null && (scan == null || (advanced && scan.Other == null)))
                scan = await ScanAsync(target, advanced, ct);
            var availableFamilies = scan == null ? [] : AppExclusions.ObservedFamilies(scan.Apps);
            foreach (var missing in profile.FirstSignInFamilies.Except(availableFamilies, StringComparer.OrdinalIgnoreCase))
                warnings.Add("Família de aplicativo não localizada e ignorada no primeiro acesso. " + missing);
            var plan = profile.MatchComponents(scan?.Components ?? [], target == Primary && Unlock.Selected);
            warnings.AddRange(plan.Warnings);
            warnings.AddRange(queue.Warnings);
            if (profile.Tweaks.ContainsKey(oneDrive.Help.Id) && scan?.Apps.OneDriveInstallers.Count == 0)
                warnings.Add("O instalador do OneDrive não foi localizado. O bloqueio de sincronização do perfil continuará selecionado.");
            if (profile.Setup.Partition) warnings.Add("Confirme novamente o apagamento do disco em Instalação antes de gerar a mídia.");
            if (profile.Setup.UserName.Length != 0) warnings.Add("Confira a senha da conta local em Instalação. Senhas ficam fora do perfil.");

            var (drivers, updates, payload) = await Task.Run(() =>
                (profile.Drivers.Where(d => Directory.Exists(d.Path)).ToArray(),
                 profile.Updates.Where(File.Exists).ToArray(),
                 Directory.Exists(profile.FeatureSource) ? profile.FeatureSource : null), ct);
            foreach (var item in profile.Drivers.Except(drivers)) warnings.Add("Pasta de drivers indisponível e ignorada. " + item.Path);
            foreach (var item in profile.Updates.Except(updates)) warnings.Add("Atualização indisponível e ignorada. " + item);
            if (profile.FeatureSource != null && payload == null)
                warnings.Add("Pasta de recursos indisponível e ignorada. " + profile.FeatureSource);
            ct.ThrowIfCancellationRequested();
            if (warnings.Count != 0)
            {
                foreach (var warning in warnings) Log.Report(new("Conferir perfil", warning));
                var report = string.Join("\n\n", warnings.Take(6));
                if (report.Length > 1450) report = report[..1450] + "\nConsulte os detalhes no log.";
                if (warnings.Count > 6) report += $"\n\nHá mais {warnings.Count - 6} aviso(s) no log.";
                if (!dialogs.Confirm("Confira as diferenças antes de restaurar o perfil.\n\n" + report +
                    "\n\nDeseja carregar as escolhas disponíveis e revisar o resultado?"))
                {
                    Log.Report(new("Perfil", "Importação recusada. Nenhuma seleção do perfil foi aplicada."));
                    return;
                }
            }
            ct.ThrowIfCancellationRequested();
            batch = true;
            try
            {
                Product = null;
                Primary = target;
                if (match != null)
                {
                    foreach (var row in Editions) row.Keep = row == target || match.Retained.Contains(row.Data);
                    if (match.Boot != null) Boot = Boots.Single(b => b.Data == match.Boot);
                }
                if (scan != null && scan != inventory) SetInventory(scan);
                var selected = plan.Selected.ToHashSet();
                foreach (var row in Tweaks.Concat(Services))
                {
                    row.Selected = profile.Tweaks.TryGetValue(row.Help.Id, out int mode);
                    row.Mode = mode > 0 ? mode - 2 : 2;
                }
                foreach (var row in Components) row.Selected = row.Available && selected.Contains((Component)row.Item);
                var excluded = profile.FirstSignInApps.ToHashSet(StringComparer.Ordinal);
                foreach (var row in firstSignIn) row.Selected = excluded.Contains(((PackageDefinition)row.Item).Id);
                var families = profile.FirstSignInFamilies.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var row in observedExclusions) row.Selected = families.Contains((string)row.Item);
                SetOptions(profile.Setup);
                Queue.Clear();
                foreach (var app in queue.Apps) Enqueue(app);
                Integrations.Clear();
                foreach (var d in drivers) Integrations.Add(new(d.Path, true, d.Boot, d.Install, Refresh));
                foreach (var u in updates) Integrations.Add(new(u, false, false, true, Refresh));
                Compression.Selected = profile.Esd;
                Prompt.Selected = profile.NoPrompt;
                FeatureSource = payload;
                Query = "";
                ResetAppFilters();
                Page = 8;
                Inspector = Guide.Presets;
            }
            finally { batch = false; review = null; }
            Log.Report(new("Perfil restaurado", $"{path} • {Review.Count} alterações para revisar.", 100));
        });
    }
}
