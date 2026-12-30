using System.Text;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

public interface IPreviewSession
{
    Task<string> PreviewAsync(StudioProfile profile, int primary, int[] retain, int bootIndex, bool advanced, CancellationToken ct);
}

public sealed partial class StudioSession
{
    public Task<string> PreviewAsync(StudioProfile profile, int primary, int[] retain, int bootIndex, bool advanced, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        profile = profile.CaptureOperation();
        retain = [.. retain];
        return RunImageAsync(ImageOperation.Inspect, async () =>
        {
            EnsureReady();
            var source = Current;
            var selected = Order(source.Editions, primary, retain)
                .Select(i => source.Editions.Single(e => e.Index == i)).ToArray();
            var text = new StringBuilder("Prévia da mídia • sem gravação de alterações\n");
            if (selected.Length > 1)
                text.AppendLine("Atenção • várias edições na saída")
                    .AppendLine(EditionScope(selected, source.Media != null, profile.Setup.Partition));
            foreach (var edition in selected)
                text.AppendLine($"{edition.Name} • {edition.Version} • {edition.Architecture}" +
                    (edition.Index == primary ? " • principal" : " • preservada"));
            var tweaks = profile.ResolveForEdition(selected[0], out bool skipPins);
            if (skipPins) text.AppendLine(StudioProfile.PinsSkipped);
            var conditional = AppExclusions.Resolve(profile.FirstSignInApps);
            bool signIn = conditional.Length != 0 || profile.FirstSignInFamilies.Count != 0;
            bool queue = profile.Apps.Count > 0 || tweaks.Any(t => t.Command != null);
            var boot = Provision.BootEdits(profile.Setup);
            var edits = tweaks.SelectMany(t => t.Edits).Concat(Provision.InstallEdits(profile.Setup))
                .Concat(signIn ? new[] { AppExclusions.RunOnce } : []).ToArray();
            if (source.Media != null)
            {
                text.AppendLine($"ISO • {profile.Iso.Writer} • {profile.Iso.Label} • BIOS + UEFI" +
                    (profile.NoPrompt ? " sem prompt" : "") + (profile.SplitWim ? " • divisão FAT32" : profile.Esd ? " • ESD" : " • WIM"));
                if (Provision.CanPartition(profile.Setup))
                    text.AppendLine($"boot.wim #{bootIndex} • preparar o script de particionamento do Windows PE");
                foreach (var warning in SetupCompatibility.Validate(profile, selected, source.Boot, bootIndex, queue))
                    text.AppendLine("Aviso • " + warning);
            }
            else text.AppendLine("Imagem avulsa. Boot, XML e fila exigem uma ISO completa.");
            if (profile.Updates.Count > 0)
                text.AppendLine("A prévia lê a imagem original. As atualizações podem mudar os valores antes dos ajustes.");
            foreach (var update in profile.Updates)
                text.AppendLine($"install • DISM /Add-Package /PackagePath:{update}");
            foreach (var folder in profile.Drivers)
                text.AppendLine($"{(folder.Boot ? "boot #" + bootIndex : "")} {(folder.Install ? "install" : "")} • DISM /Add-Driver /Driver:{folder.Path} /Recurse");
            if (boot.Length != 0 && source.Media != null)
            {
                text.AppendLine($"\nboot.wim #{bootIndex} • Registro offline");
                await engine.MountAsync(Path.Combine(source.Media, "sources", "boot.wim"), bootIndex, MountPath(), false,
                    (dir, token) => ReadRegistry(dir, boot, token), ct);
            }
            if (edits.Length != 0 || profile.Components.Count != 0 || signIn)
                await InspectCoreAsync<string>(primary, async (dir, token) =>
                {
                    text.AppendLine("\nEdição principal • Registro offline e DISM");
                    await ReadRegistry(dir, edits, token);
                    foreach (var file in tweaks.SelectMany(t => t.TechnicalImplementation.RemoveFiles ?? []))
                        text.AppendLine((File.Exists(OfflineRegistry.VerifiedPath(dir, file)) ? "Remover • " : "Ausente • ") + file);
                    if (profile.Components.Count != 0 || signIn)
                    {
                        var kinds = profile.Components.Select(c => c.Kind);
                        var inventory = await engine.InventoryAsync(dir, signIn ? kinds.Append("Appx") : kinds, token);
                        string[] families = [];
                        if (profile.FirstSignInFamilies.Count != 0)
                        {
                            var warnings = new List<string>();
                            var observed = ImageAppInventory.ReadManifests(dir, inventory.Where(c => c.Kind == "Appx").ToArray(), warnings, token);
                            foreach (var warning in warnings) text.AppendLine("Aviso • " + warning);
                            families = AppExclusions.MatchFamilies(profile.FirstSignInFamilies, observed);
                        }
                        var plan = AppExclusions.Plan(profile.Components, conditional, inventory, families);
                        foreach (var (change, item) in ValidateBatch(plan, inventory, advanced))
                        {
                            string? payload = profile.FeatureSource;
                            if (payload == null && item.Kind == "Feature" && source.Media != null &&
                                Directory.Exists(Path.Combine(source.Media, "sources", "sxs")))
                                payload = Path.Combine(source.Media, "sources", "sxs");
                            text.AppendLine(item.State + " → DISM " +
                                string.Join(" ", DismCommands.Change("<montagem>", item, change.Enable, advanced, payload)));
                        }
                    }
                    return dir;
                }, ct);
            text.AppendLine(AutomationPreview(profile, selected[0].Architecture, tweaks));
            return text.ToString();

            Task ReadRegistry(string mount, Edit[] changes, CancellationToken token) =>
                engine.WithMountedImageAsync(mount, () =>
                {
                    foreach (var line in DesktopInventory.Compare(mount, changes, token)) text.AppendLine(line);
                    return Task.CompletedTask;
                }, token);
        }, ct);
    }

    internal static string AutomationPreview(StudioProfile profile, string arch, TweakDefinition[]? effective = null)
    {
        var text = new StringBuilder();
        if (profile.Setup.Partition)
        {
            if (Provision.CanPartition(profile.Setup))
            {
                text.AppendLine($"ATENÇÃO • A instalação da ISO em UEFI apagará todas as partições do disco {profile.Setup.DiskNumber} no destino.")
                    .AppendLine(Provision.RecoveryLayout)
                    .AppendLine("O ID da partição do Windows depende da ordem de criação. Confira InstallTo no XML.")
                    .AppendLine("Depois da instalação, confirme a ativação do WinRE com reagentc /info.")
                    .AppendLine(@"Windows PE • X:\Windows\System32\WinForge-Partition.cmd • comandos DiskPart")
                    .AppendLine(Provision.DiskPlan(profile.Setup));
            }
            else text.AppendLine("Particionamento automático pendente. Confirme o número do disco em Instalação para revisar o plano.");
        }
        var tweaks = effective ?? profile.Resolve();
        if (tweaks.SingleOrDefault(t => t.Id == Catalog.PinsId) is { } pins)
            text.AppendLine("Iniciar • Pro/Edu/Ent 24H2+ com KB5062660 • substitui todos os fixados")
                .AppendLine(Catalog.StartLayoutPath).AppendLine(pins.TechnicalImplementation.WriteFiles![Catalog.StartLayoutPath]);
        var conditional = AppExclusions.Resolve(profile.FirstSignInApps);
        if (conditional.Length + profile.FirstSignInFamilies.Count > 0)
            text.AppendLine("\nRunOnce • primeiro acesso de cada conta").AppendLine(
                AppExclusions.Script(conditional, profile.FirstSignInFamilies.ToArray()));
        var power = tweaks.Where(t => t.Command != null).ToArray();
        bool queue = power.Length + profile.Apps.Count > 0;
        if (queue)
        {
            text.AppendLine(profile.Setup.SetupComplete ? "\nSetupComplete.cmd • SYSTEM" : "\nFirstLogonCommands • usuário");
            text.AppendLine(@"%SystemRoot%\Setup\Scripts\WinForge.ps1 • %SystemRoot%\Temp\WinForge_Setup.log");
            foreach (var tweak in power) text.AppendLine(tweak.Command);
            int i = 0;
            foreach (var app in profile.Apps)
            {
                var known = Provision.Catalog.FirstOrDefault(item => item.Source == app.Source);
                var arguments = string.IsNullOrEmpty(app.Arguments) ? "sem argumentos" :
                    known?.Arguments == app.Arguments ? known.Arguments : "argumentos personalizados ocultos • confira em Programas";
                text.AppendLine($"{++i:D3} • {app.Source} • {arguments} • " +
                    (app.Sha256.Length == 0 ? "SHA-256 a conferir no download" : app.Sha256));
            }
            if (profile.Apps.Any(app => app.Source.StartsWith("winget:", StringComparison.Ordinal)))
                text.AppendLine("WinGet • sem versão fixada • --skip-dependencies • para MSI com opções padrão, /qn /norestart.");
            text.AppendLine("Prazo por item • " + (profile.Setup.InstallerTimeoutMinutes.Length == 0 ? "60" : profile.Setup.InstallerTimeoutMinutes) +
                " min • Limpeza após sucesso de toda a fila • " + (profile.Setup.CleanupInstallers ? "sim" : "não"));
        }
        var xml = Provision.Xml(profile.Setup, arch, queue, preview: true);
        if (profile.Setup.Password.Length > 0 && profile.Setup.UserName.Length > 0 && !profile.Setup.OmitLocalPassword)
            text.AppendLine("ATENÇÃO • O XML da ISO contém a senha local em texto claro. Use uma senha temporária e controle o acesso à mídia.");
        if (xml.Length != 0) text.AppendLine("\nautounattend.xml • senha mascarada").AppendLine(xml);
        return text.ToString();
    }
}
