using System.Diagnostics;
using System.Text.Json;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

/// <summary>Uma instância por tentativa. Só documenta a cópia publicada, sem inferir o que o Setup executou.</summary>
internal sealed class BuildReport
{
    private readonly Stopwatch timer = Stopwatch.StartNew();
    private readonly Dictionary<string, long> stages = new();
    private long previous;
    internal string[] SetupWarnings { get; set; } = [];
    internal bool PinsSkipped { get; set; }
    internal IsoTelemetry Mastering { get; } = new();
    internal Dictionary<ComponentChange, string> FeatureStates { get; set; } = [];
    internal ComponentChange[] Applied { get; set; } = [];
    internal string[] VerifiedFamilies { get; set; } = [];

    internal void EndStage(string name)
    {
        long elapsed = timer.ElapsedMilliseconds;
        stages[name] = elapsed - previous;
        previous = elapsed;
    }

    // Não copiar o texto livre do DISM, nomes personalizados de WIM ou mensagens do log.
    private static string SetupWarning(string warning) => warning switch
    {
        _ when warning.Contains("OOBE não homologado") => "OOBE não homologado para a edição e as opções selecionadas.",
        _ when warning.Contains("LabConfig") => "O Setup pode ignorar LabConfig.",
        _ when warning.Contains("SetupComplete") => "Uma chave OEM pode impedir a execução da fila.",
        _ when warning.Contains("idiomas") => "Idiomas da imagem sem confirmação.",
        _ when warning.Contains("boot.wim") => "Índice ou inventário de boot sem confirmação.",
        _ when warning.Contains("Administrador local") => "Confira a política de credenciais da conta local.",
        _ => "Confira a compatibilidade das opções de instalação."
    };

    private static object RegistryTarget(Edit e) => new
    {
        Hive = e.Hive.ToString(), e.Key, e.Name, Type = e.DataType.ToString()
    };

    private sealed record Job(string Kind, string Id, string? Sha256);

    private static IEnumerable<Job> Queue(TweakDefinition[] tweaks, Software[] apps)
    {
        // A fila de Provision.WriteAsync desdobra powercfg antes dos instaladores.
        foreach (var tweak in tweaks.Where(t => t.Command != null))
            foreach (var _ in tweak.Command!.Split(" && ", StringSplitOptions.None))
                yield return new("PowerCfg", tweak.Id, null);
        for (int i = 0; i < apps.Length; i++)
        {
            var app = apps[i];
            var known = Provision.Catalog.FirstOrDefault(c => c.Source == app.Source);
            yield return new("Installer", known?.Name ?? $"Local-{i + 1:D3}",
                app.Sha256.Length == 64 && app.Sha256.All(char.IsAsciiHexDigit) ? app.Sha256 : null);
        }
    }

    internal async Task<Product> PublishAsync(Product product, ImageSource source, Edition[] selected,
        BuildRequest request, TweakDefinition[] tweaks, Edit[] edits, Edit[] boot, Software[] apps,
        PackageDefinition[] exclusions, IsoWriter? writer, Action<string> notify)
    {
        try
        {
            using var parent = MediaPathLease.Parent(product.Path);
            string output = MediaEngine.ValidateMediaPath(product.Path);
            string path = MediaEngine.ValidateDestination(output + ".report.json");
            var profile = request.Profile;
            var edition = selected[0];
            var removed = Applied.Where(c => c.Kind == "Appx" && DismCommands.IsAppxId(c.Name))
                .Select(c => c.Name[..c.Name.IndexOf('_')] + c.Name[c.Name.LastIndexOf('_')..])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var families = exclusions.Select(app => AppExclusions.CatalogFamily(app)!).Concat(VerifiedFamilies);
            var components = Applied.Select(c => Catalog.Package(c.Kind, c.Name, "")).ToArray();
            var targets = tweaks.Select(t => t.Help).Concat(exclusions.Select(p => p.ReferenceHelp)).Concat(components);
            bool knownVersion = Version.TryParse(edition.Version, out var version);
            string sku = string.IsNullOrWhiteSpace(edition.EditionId) ? edition.Name : edition.EditionId;
            var warnings = targets.Where(h => h.HasMetadata && (!knownVersion || !Catalog.SupportsBuild(h, version!, sku)))
                .Select(h => $"Suporte sem confirmação na edição principal • {h.Id}");
            var jobs = Queue(tweaks, apps).ToArray();

            // Lista explícita. Não serializar o perfil, a edição inteira, o XML, comandos nem valores do Registro.
            var data = new
            {
                Format = "WinForge.BuildReport/1", PublishedUtc = DateTimeOffset.UtcNow,
                Source = new { Format = Path.GetExtension(source.Original), Bytes = source.OriginalBytes },
                Output = new { Format = Path.GetExtension(output), Bytes = new FileInfo(output).Length,
                    Sha256 = product.Hash, Writer = writer?.ToString(), profile.SplitWim },
                DurationMs = previous, StagesMs = stages,
                IsoMastering = writer == null ? null : new
                {
                    Writer = writer.ToString(), Mastering.PhasesMs, Retry0xC0AAB138 = Mastering.StashRetry,
                    Mastering.WrittenBytes, Mastering.ExpectedBytes
                },
                Editions = selected.Select((e, i) => new
                {
                    SourceIndex = e.Index, OutputIndex = i + 1, Primary = i == 0,
                    e.EditionId, e.Architecture, SourceVersion = Version.TryParse(e.Version, out var v) ? v.ToString() : null
                }),
                CompatibilityWarnings = SetupWarnings.Select(SetupWarning).Concat(warnings)
                    .Concat(PinsSkipped ? [StudioProfile.PinsSkipped] : Array.Empty<string>()).Distinct(),
                Plan = new { Tweaks = tweaks.Select(t => t.Id), ExplicitComponents = profile.Components.Count,
                    ConditionalFamilies = exclusions.Length + VerifiedFamilies.Length },
                Applied = new
                {
                    StartPins = tweaks.Any(t => t.Id == Catalog.PinsId) ? profile.StartPins ?? ["settings", "explorer"] : null,
                    InstallIndex = 1, BootIndex = profile.Setup.Partition || boot.Length > 0 || profile.Drivers.Any(d => d.Boot) ? request.BootIndex : (int?)null,
                    Partitioning = profile.Setup.Partition ? "UEFI-GPT-WinRE-1536-MiB-Scheduled" : "Manual",
                    Components = Applied.Select((c, i) => new
                    {
                        c.Kind, c.Name, c.Enable, CatalogId = components[i].Id, Conditional = i >= profile.Components.Count,
                        FinalState = FeatureStates.GetValueOrDefault(c),
                        Result = c.Kind == "Appx" ? "RemovalVerified" :
                            !FeatureStates.TryGetValue(c, out var state) ? "DismCompleted" :
                            state.EndsWith(" Pending", StringComparison.Ordinal) ? "PendingBoot" : "StateVerified"
                    }),
                    Registry = new { Install = edits.Select(RegistryTarget), Boot = boot.Select(RegistryTarget) },
                    Services = tweaks.Where(t => t.Service != null).Select(t => new { t.Service, Start = (int)t.Edits.Single().Value }),
                    Updates = profile.Updates.Select((p, i) => new { Order = i + 1, Type = Path.GetExtension(p) }),
                    Drivers = profile.Drivers.Select((d, i) => new { Order = i + 1, d.Boot, d.Install })
                },
                FirstSignIn = families.Select(f => new
                {
                    Family = f, Offline = removed.Contains(f) ? "RemovalVerified" : "NotProvisioned", RunOnce = "Scheduled"
                }),
                Queue = jobs.Select((job, i) => new
                {
                    Order = i + 1, job.Kind, job.Id, job.Sha256, Status = "Scheduled",
                    Trigger = profile.Setup.SetupComplete ? "SetupComplete" : "FirstLogonCommands"
                })
            };
            await WriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(data, new JsonSerializerOptions { WriteIndented = true }))
                .ConfigureAwait(false);
            return product with { ReportPath = path };
        }
        catch (Exception error)
        {
            // A saída já foi publicada. Não repetir a geração nem imprimir caminhos ou dados do perfil.
            notify($"Mídia gerada. Relatório não gravado (0x{error.HResult:X8}). Confira o destino e se já existe um relatório.");
            return product;
        }
    }

    private static async Task WriteAsync(string path, byte[] data)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $".wf-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                created = true;
                await file.WriteAsync(data).ConfigureAwait(false);
            }
            MediaEngine.PublishFile(temp, path);
        }
        catch when (created)
        {
            MediaEngine.DeleteTemporaryFile(temp);
            throw;
        }
    }
}
