using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public sealed partial class StudioViewModel
{
    // Esta lista pertence à edição principal. Nunca a expor como resultado do DISM.
    private Choice[] profileApps = [];
    public bool HasProfileApps => profileApps.Length != 0;
    public string ScanAppsLabel => HasProfileApps ? "Conferir apps" : "Atualizar apps";
    public string PendingNotice => PendingCount == 1
        ? "1 remoção do JSON será conferida na geração."
        : $"{PendingCount} remoções do JSON serão conferidas na geração.";
    private int PendingCount => profileApps.Count(c => c.Selected);
    public bool HasPendingRemovals => PendingCount > 0;

    private IEnumerable<ComponentChange> SelectedProfileApps() =>
        profileApps.Where(row => row.Selected).Select(row => (ComponentChange)row.Item);

    private void SetProfileApps(IReadOnlyList<ComponentChange> changes)
    {
        if (!HasProfileApps && changes.Count == 0) return;
        // Preparar as linhas antes de publicar a seleção. A categoria e a descrição
        // precisam distinguir o pedido do perfil de uma evidência observada na mídia.
        var choices = new List<Choice>(changes.Count);
        foreach (var change in changes)
        {
            string name = change.Name.Split('_', 2)[0];
            string technical = $"Identidade no JSON • {change.Name}\n" +
                "Somente após confirmação da identidade completa e do estado pelo DISM\n" +
                $"dism /Image:<montagem> /Remove-ProvisionedAppxPackage /PackageName:{change.Name}";
            var help = Catalog.Package("Appx", change.Name, technical);
            help = help with
            {
                Title = help.HasMetadata ? help.Title : name,
                Category = "Perfil • a conferir",
                Description = "O perfil solicita retirar este pacote das novas contas. Sua presença na imagem ainda será verificada." +
                    (help.HasMetadata ? "\n\n" + help.Description : ""),
                Risks = help.Risks + "\n\nSe o pacote estiver ausente, protegido ou em outra versão, a geração será interrompida. Use Conferir apps para revisar as diferenças antes."
            };
            choices.Add(new Choice(change, help, "ProfileApp", "Do JSON  •  Remover após conferência", Changed)
            {
                Selected = true,
                SignInOption = firstSignInById.GetValueOrDefault(help.Id)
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

    private bool AcceptInspection(EditionInventory scan, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!HasProfileApps)
        {
            SetInventory(scan);
            return true;
        }

        // Uma edição com o mesmo nome e build pode conter versões Appx diferentes.
        // Mudar ou descartar pedidos exige consentimento antes de substituir a prévia.
        var requested = new StudioProfile { Components = SelectedProfileApps().ToList() };
        var plan = requested.MatchComponents(scan.Apps.Apps, allowPackages: false);
        if (plan.Warnings.Length > 0)
        {
            foreach (var warning in plan.Warnings) Log.Report(new("Conferir apps", warning));
            if (!dialogs.Confirm("Há diferenças entre a imagem e o JSON.\n\n" + DifferenceSummary(plan.Warnings) +
                "\n\nAplicar as substituições indicadas e ignorar itens indisponíveis? Se recusar, os pedidos do perfil serão preservados."))
            {
                Log.Report(new("Conferir apps", "Escolhas do perfil preservadas. Nenhuma substituição aplicada."));
                return false;
            }
        }

        ct.ThrowIfCancellationRequested();
        SetInventory(scan, plan.Selected);
        return true;
    }
}
