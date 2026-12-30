using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public sealed partial class StudioViewModel
{
    // Esta lista pertence à edição principal. Nunca a expor como resultado do DISM.
    private Choice[] profileApps = [];
    private ProfileImage? waitingForMedia;
    private Choice[] pendingFamilies = [];
    public bool HasProfileApps => profileApps.Length != 0 || pendingFamilies.Length != 0;
    private bool NeedsFullInventory => SelectedProfileApps().Any(change => change.Kind != "Appx");
    public string ScanAppsLabel => HasProfileApps ? "Conferir apps" : "Atualizar apps";
    public string PendingNotice => !HasSource ? "Escolha uma imagem para conferir o perfil. As escolhas do JSON estão preservadas." :
        $"{PendingCount} pedido(s) do JSON serão verificados antes de salvar a imagem.";
    private int PendingCount => profileApps.Count(c => c.Selected) + pendingFamilies.Count(c => c.Selected);
    public bool HasPendingRemovals => PendingCount > 0;

    private IEnumerable<ComponentChange> SelectedProfileApps() =>
        profileApps.Where(row => row.Selected).Select(row => (ComponentChange)row.Item);

    private List<ComponentChange> RequestedComponents() =>
        Components.Where(row => row.Selected && row.Available).Select(row => (Component)row.Item)
            .Select(item => new ComponentChange(item.Kind, item.Name, !item.Active))
            .Concat(SelectedProfileApps()).ToList();

    private List<string> RequestedFamilies() =>
        observedExclusions.Concat(pendingFamilies).Where(row => row.Selected).Select(row => (string)row.Item).ToList();

    private void SetProfileApps(IReadOnlyList<ComponentChange> changes, IReadOnlyList<string> families)
    {
        if (!HasProfileApps && changes.Count == 0 && families.Count == 0) return;
        pendingFamilies = families.Select(family =>
        {
            var row = ObservedExclusion(family, pending: true);
            row.Selected = true;
            return row;
        }).ToArray();
        // Preparar as linhas antes de publicar a seleção. A categoria e a descrição
        // precisam distinguir o pedido do perfil de uma evidência observada na mídia.
        var choices = new List<Choice>(changes.Count);
        foreach (var change in changes)
        {
            string name = change.Kind == "Appx" ? change.Name.Split('_', 2)[0] : change.Name;
            string action = change.Enable ? "Ativar" : change.Kind == "Feature" ? "Desativar" : "Remover";
            string technical = $"Identidade no JSON • {change.Name}\n" +
                $"DISM offline • {change.Kind} • {action}\nSomente após confirmação da identidade e do estado na edição selecionada.";
            var help = Catalog.Package(change.Kind, change.Name, technical, change.Enable);
            help = help with
            {
                Title = help.HasMetadata ? help.Title : name,
                Category = "Perfil • a conferir",
                Description = "O perfil solicita a ação " + action + ". A disponibilidade na edição ainda será conferida." +
                    (help.HasMetadata ? "\n\n" + help.Description : ""),
                Risks = help.Risks + "\n\nSe o pacote estiver ausente, protegido ou em outra versão, a geração será interrompida. Use Conferir apps para revisar as diferenças antes."
            };
            choices.Add(new Choice(change, help, "ProfileApp", $"Do JSON  •  {action} após conferência", Changed)
            {
                Selected = true,
                SignInOption = change.Kind == "Appx" ? VerifiedLink(help.Id, change.Name) : null
            });
        }
        profileApps = choices.ToArray();
        NotifyInventory();
        Filter();
    }

    private static string DifferenceSummary(IReadOnlyList<string> warnings)
    {
        var report = string.Join("\n\n", warnings.Take(6));
        if (report.Length > 1450) report = report[..1450] + "\nConsulte os detalhes no log.";
        if (warnings.Count > 6) report += $"\n\nHá mais {warnings.Count - 6} aviso(s) no log.";
        return report;
    }

    private static bool MissingEvidence(ImageAppInventory scan, IEnumerable<ComponentChange> changes,
        IEnumerable<string> missingFamilies) =>
        ((scan.AppxIncomplete || scan.StagedIncomplete) && missingFamilies.Any()) ||
        (scan.AppxIncomplete && changes.Where(c => c.Kind == "Appx").Select(c => c.Name)
            .Except(scan.Apps.Select(c => c.Name), StringComparer.Ordinal).Any());

    private bool AcceptInspection(EditionInventory scan, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Não oferecer descarte ou troca de versão se a fonte não confirmou a ausência.
        var requested = RequestedComponents();
        var families = RequestedFamilies();
        var missingFamilies = families.Count == 0 ? [] :
            families.Except(AppExclusions.ObservedFamilies(scan.Apps), StringComparer.OrdinalIgnoreCase).ToArray();
        if (MissingEvidence(scan.Apps, requested, missingFamilies))
        {
            Log.Report(new("Aviso do inventário", scan.Apps.Warning ?? "Consulta incompleta."));
            throw new InvalidDataException("Leitura incompleta dos aplicativos. A lista anterior e suas escolhas foram preservadas. " +
                "Consulte o log e repita a conferência antes de gerar a imagem.");
        }
        if (requested.Count == 0 && families.Count == 0)
        {
            SetInventory(scan);
            return true;
        }

        // Uma edição com o mesmo nome e build pode conter versões Appx diferentes.
        // Mudar ou descartar pedidos exige consentimento antes de substituir a prévia.
        var plan = new StudioProfile { Components = requested }.MatchComponents(scan.Components, Unlock.Selected);
        var warnings = plan.Warnings.Concat(missingFamilies
            .Select(f => "Família não confirmada na imagem. " + f)).ToArray();
        if (warnings.Length > 0)
        {
            foreach (var warning in warnings) Log.Report(new("Conferir apps", warning));
            if (!dialogs.Confirm("A leitura da imagem difere das suas escolhas.\n\n" + DifferenceSummary(warnings) +
                "\n\nAplicar as substituições indicadas e ignorar itens indisponíveis? Se recusar, a lista e as escolhas anteriores serão preservadas."))
            {
                Log.Report(new("Conferir apps", "Escolhas anteriores preservadas. Nenhuma substituição aplicada."));
                return false;
            }
        }

        ct.ThrowIfCancellationRequested();
        SetInventory(scan, plan.Selected, families.Except(missingFamilies, StringComparer.OrdinalIgnoreCase));
        return true;
    }
}
