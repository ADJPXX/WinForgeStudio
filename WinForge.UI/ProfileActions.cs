using CommunityToolkit.Mvvm.Input;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public sealed partial class StudioViewModel
{
    private StudioProfile Snapshot() => new()
    {
        Image = waitingForMedia ?? ProfileImage.Capture(Primary?.Data, Editions.Where(e => e.Keep).Select(e => e.Data), Boot?.Data),
        Setup = setup.Copy(),
        StartPins = appSettings.SingleOrDefault(row => row.HasPins && row.Selected)?.CustomPins(),
        Tweaks = Tweaks.Concat(Services).Where(c => c.Selected).ToDictionary(
            c => ((TweakDefinition)c.Item).Id, c => c.IsService ? c.Mode + 2 : 0),
        Components = RequestedComponents(),
        FirstSignInApps = firstSignIn.Where(c => c.Selected).Select(c => ((PackageDefinition)c.Item).Id).ToList(),
        FirstSignInFamilies = RequestedFamilies(),
        Apps = Queue.Select(q => new AppReference(q.App.Source, q.App.Sha256, q.Arguments)).ToList(),
        Drivers = Integrations.Where(i => i.Driver).Select(i => new DriverFolder(i.Path, i.ToBoot, i.ToInstall)).ToList(),
        Updates = Integrations.Where(i => !i.Driver).Select(i => i.Path).ToList(),
        FeatureSource = FeatureSource, Esd = Compression.Selected, SplitWim = Split.Selected, NoPrompt = Prompt.Selected,
        Iso = new((IsoWriter)WriterIndex, VolumeLabel.Trim())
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
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var profile = await Task.Run(() => session.Recovery.FileAsync(() => StudioProfile.LoadAsync(path, ct), ct), ct);
            Log.Report(new("Perfil lido", $"JSON em {timer.ElapsedMilliseconds} ms • {profile.Tweaks.Count} ajustes e serviços, {profile.Components.Count} componentes e {profile.FirstSignInApps.Count + profile.FirstSignInFamilies.Count} apps do primeiro acesso."));
            ct.ThrowIfCancellationRequested();
            if (profile.MigratedDiagnostics && !dialogs.Confirm(
                "O perfil antigo usava o nível 1 de diagnóstico. O ajuste atual solicita o nível 0 nas edições que o aceitam. Deseja importar com esse ajuste?"))
                profile.Tweaks.Remove(Catalog.CanonicalId("diagnostics"));
            var queue = await Task.Run(() => profile.PreviewApps(ct), ct);
            ct.ThrowIfCancellationRequested();
            bool needsInventory = profile.Components.Count != 0 || profile.FirstSignInFamilies.Count != 0;
            // Abrir JSON nunca escolhe, extrai ou monta uma mídia. A origem será escolhida explicitamente.
            var match = Primary == null ? null : profile.Image?.Match(Editions.Select(e => e.Data), Boots.Select(e => e.Data));
            var target = match?.Primary is { } edition ? Editions.Single(e => e.Data == edition) : Primary;
            var warnings = new List<string>(match?.Warnings ?? []);
            if (match is { Primary: null } && target != null)
                warnings.Add($"A edição principal em uso será {target.Label} ({target.Data.Architecture}).");
            if (match is { Boot: null } && profile.Image?.Boot != null && Boot != null)
                warnings.Add("O índice de inicialização em uso será " + Boot.Label + ".");

            // A prévia da edição de destino é independente da seleção atual até a confirmação.
            var scan = target == Primary ? inventory : null;
            if (target != null && scans.TryGetValue(target, out var cached)) scan ??= cached;
            bool advanced = profile.Components.Any(c => c.Kind != "Appx");
            var availableFamilies = scan == null || profile.FirstSignInFamilies.Count == 0
                ? [] : AppExclusions.ObservedFamilies(scan.Apps);
            var missingFamilies = profile.FirstSignInFamilies.Except(availableFamilies, StringComparer.OrdinalIgnoreCase).ToArray();
            bool defer = needsInventory && (scan == null || (advanced && scan.Other == null) ||
                MissingEvidence(scan.Apps, profile.Components, missingFamilies));
            if (!defer)
                foreach (var missing in missingFamilies)
                    warnings.Add("Família de aplicativo não localizada e ignorada no primeiro acesso. " + missing);

            // Uma identidade já lida tem uma única linha editável. Só as demais ficam
            // pendentes. Uma versão diferente continua exigindo revisão explícita.
            var pending = new List<ComponentChange>();
            var known = profile;
            if (defer)
            {
                var ids = (scan?.Components ?? []).Select(c => c.Kind + ":" + c.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                known = new StudioProfile();
                foreach (var change in profile.Components)
                    (ids.Contains(change.Kind + ":" + change.Name) ? known.Components : pending).Add(change);
            }
            var plan = known.MatchComponents(scan?.Components ?? [], target == Primary && Unlock.Selected);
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
                if (!dialogs.Confirm("Confira as diferenças antes de restaurar o perfil.\n\n" + DifferenceSummary(warnings) +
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
                waitingForMedia = target == null ? profile.Image : null;
                SetProfileApps(pending, defer ? missingFamilies : []);
                var selected = plan.Selected.ToHashSet();
                foreach (var row in Tweaks.Concat(Services))
                {
                    row.Selected = profile.Tweaks.TryGetValue(row.Help.Id, out int mode);
                    if (row.HasPins) row.RestorePins(profile.StartPins);
                    row.Mode = mode > 0 ? mode - 2 : 2;
                }
                foreach (var row in Components) row.Selected = row.Available && selected.Contains((Component)row.Item);
                var excluded = profile.FirstSignInApps.ToHashSet(StringComparer.Ordinal);
                foreach (var row in firstSignIn) row.Selected = excluded.Contains(((PackageDefinition)row.Item).Id);
                var families = profile.FirstSignInFamilies.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var row in observedExclusions) row.Selected = families.Contains((string)row.Item);
                SetOptions(profile.Setup);
                programRows.ReplaceAll(queue.Apps.Select(CreateQueueRow).ToArray());
                integrationRows.ReplaceAll([
                    .. drivers.Select(d => new Integration(d.Path, true, d.Boot, d.Install, Refresh)),
                    .. updates.Select(u => new Integration(u, false, false, true, Refresh))
                ]);
                Compression.Selected = profile.Esd;
                Split.Selected = profile.SplitWim;
                Prompt.Selected = profile.NoPrompt;
                WriterIndex = (int)profile.Iso.Writer;
                VolumeLabel = profile.Iso.Label;
                FeatureSource = payload;
                Query = "";
                ResetAppFilters();
                Page = 8;
                Inspector = Guide.Presets;
            }
            finally { batch = false; review = null; }
            if (defer) Log.Report(new("Importação rápida",
                $"{profile.Components.Count} componentes do perfil, sem montar a imagem. Conferência obrigatória na geração."));
            Log.Report(new("Perfil restaurado", $"{path} • {Review.Count} alterações para revisar.", 100));
        });
    }
}
