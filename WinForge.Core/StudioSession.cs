using System.Security.AccessControl;
using System.Security.Principal;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

public sealed record ImageSource(string Original, string Install, string? Media, IReadOnlyList<Edition> Editions,
    IReadOnlyList<Edition> Boot);
public sealed record BuildRequest(StudioProfile Profile, int Primary, int[] Retain, int BootIndex,
    bool AllowPackages, string Output);
public sealed record Product(string Path, string Hash);
public sealed record EditionInventory(ImageAppInventory Apps, IReadOnlyList<Component>? Other = null)
{
    public IEnumerable<Component> Components => Apps.Apps.Concat(Other ?? []);
}

public interface IStudioSession : IAsyncDisposable
{
    AutomaticRecovery Recovery { get; }
    ImageSource? Source { get; }
    Task InitializeAsync(CancellationToken ct);
    Task RecoverOrphansAsync(CancellationToken ct);
    Task<ImageSource> OpenAsync(string path, CancellationToken ct);
    Task<EditionInventory> InspectEditionAsync(int index, bool includeOther, CancellationToken ct);
    Task<Product> BuildAsync(BuildRequest request, CancellationToken ct);
}

/// <summary>Uma sessão é usada sequencialmente. Nenhuma imagem de entrada é montada para escrita.</summary>
public sealed class StudioSession(IProgress<MediaProgress> progress) : IStudioSession
{
    public AutomaticRecovery Recovery { get; } = new(progress);
    private const long GiB = 1L << 30;
    private readonly MediaEngine engine = new(progress);
    private OfflineRegistry Registry => new(engine, progress);
    private static readonly string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinForge Studio", "Jobs");
    private readonly OperationGate gate = new();
    private bool initialized;
    private FileStream? lease;
    private string? job;
    private string Job => job ?? throw new InvalidOperationException("Abra uma imagem.");
    public ImageSource? Source { get; private set; }
    private ImageSource Current => Source ?? throw new InvalidOperationException("Abra uma ISO, um WIM ou um ESD primeiro.");
    private void Report(string text)
    {
        try { progress.Report(new("Projeto", text)); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
    }

    public Task InitializeAsync(CancellationToken ct) => RunImageAsync(ImageOperation.Startup, async () =>
    {
        await InitializeCoreAsync(ct).ConfigureAwait(false);
        return true;
    }, ct);
    public Task RecoverOrphansAsync(CancellationToken ct) => gate.RunAsync(() => InitializeCoreAsync(ct, true), ct);
    public Task<ImageSource> OpenAsync(string path, CancellationToken ct) =>
        RunImageAsync(ImageOperation.Open, () => OpenCoreAsync(path, ct), ct);
    public Task<IReadOnlyList<Component>> InspectAsync(int index, CancellationToken ct) =>
        RunImageAsync(ImageOperation.Inspect, () => InspectCoreAsync<IReadOnlyList<Component>>(index, engine.InventoryAsync, ct), ct);
    public Task<EditionInventory> InspectEditionAsync(int index, bool includeOther, CancellationToken ct) =>
        RunImageAsync(ImageOperation.Inspect, () => InspectCoreAsync<EditionInventory>(index, async (dir, token) =>
        {
            var applications = await engine.AppsAsync(dir, token, Recovery).ConfigureAwait(false);
            var other = includeOther ? await engine.OtherComponentsAsync(dir, token).ConfigureAwait(false) : null;
            return new EditionInventory(applications, other);
        }, ct), ct);
    public Task<Product> BuildAsync(BuildRequest request, CancellationToken ct) =>
        RunImageAsync(ImageOperation.Build, () => BuildCoreAsync(request, ct), ct);

    private Task<T> RunImageAsync<T>(ImageOperation operation, Func<Task<T>> work, CancellationToken ct) =>
        gate.RunAsync(() => Recovery.ImageAsync(operation, work, () => NeedsRecovery(operation),
            token => InitializeCoreAsync(token, manual: true, automatic: true), ct), ct);

    internal static bool HasInterruptedWork(string folder) => HasMount(folder) ||
        Directory.EnumerateDirectories(folder, "build-*").Any() || Directory.EnumerateFiles(folder, "scan-*.wim").Any();

    private bool NeedsRecovery(ImageOperation operation)
    {
        if (lease == null) return false;
        if (!initialized) return true;
        if (job != null && OwnedWorkspace(job) && (Source == null || HasInterruptedWork(job))) return true;
        // Ao trocar a ISO pode sobrar uma cópia candidata que não chegou a ser a sessão ativa.
        return operation == ImageOperation.Open && Directory.EnumerateDirectories(root).Any(folder =>
            !string.Equals(job, folder, StringComparison.OrdinalIgnoreCase) && OwnedWorkspace(folder));
    }

    public static void RequireExternalPath(string path)
    {
        if (MediaEngine.IsInside(root, path))
            throw new IOException("Escolha um caminho fora da área de trabalho reservada ao WinForge.");
    }

    private async Task InitializeCoreAsync(CancellationToken ct, bool manual = false, bool automatic = false)
    {
        if (initialized && !manual) return;
        initialized = false;
        MediaEngine.RequireAdmin();
        Directory.CreateDirectory(root);
        if (new DirectoryInfo(root).Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            Directory.GetParent(root)!.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("A área temporária não pode ser um link.");
        lease ??= new FileStream(Path.Combine(root, ".exclusive"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var failures = new List<Exception>();
        foreach (string folder in Directory.GetDirectories(root))
        {
            ct.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out _)) continue;
            bool current = Source != null && string.Equals(job, folder, StringComparison.OrdinalIgnoreCase);
            try
            {
                if (!OwnedWorkspace(folder)) continue;
                if (current && !HasInterruptedWork(folder)) continue;
                Report("Verificando sessão " + folder);
                // Não apagar a mídia original extraída do projeto ainda aberto.
                await CleanAsync(folder, keepWorkspace: current, allowGlobalCleanup: !automatic).ConfigureAwait(false);
            }
            catch (Exception e) when (!Failure.HasUnconfirmedProcess(e))
            {
                Report($"Sessão preservada em {folder}. {e.Message}");
                failures.Add(e);
            }
        }
        if (failures.Count > 0)
            throw new AggregateException("Há sessões pendentes. Feche os programas que usam a mídia e tente Limpar Montagens Órfãs.", failures);
        initialized = true;
        Report("Verificação concluída. Nenhuma montagem pendente do WinForge.");
    }

    internal static bool OwnedWorkspace(string folder)
    {
        string id = Path.GetFileName(folder);
        if (!Guid.TryParseExact(id, "N", out _) || !Directory.Exists(folder)) return false;
        if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Área de trabalho redirecionada. Limpeza bloqueada.");
        var marker = new FileInfo(Path.Combine(folder, ".winforge"));
        if (!marker.Exists) return false;
        if (marker.Attributes.HasFlag(FileAttributes.ReparsePoint) || marker.Length != 32 ||
            !string.Equals(File.ReadAllText(marker.FullName), id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Marcador de sessão inconsistente. Limpeza bloqueada.");
        return true;
    }

    private async Task CleanAsync(string folder, bool keepWorkspace = false, bool allowGlobalCleanup = true)
    {
        if (!Directory.Exists(folder)) return;
        if (!OwnedWorkspace(folder)) throw new IOException("Não foi possível validar a pasta do projeto.");
        await Registry.RecoverAsync(folder).ConfigureAwait(false);
        await engine.RecoverAsync(folder, CancellationToken.None, allowGlobalCleanup).ConfigureAwait(false);
        if (HasMount(folder))
            throw new IOException("Há uma montagem pendente. Pasta preservada para recuperação: " + folder);
        if (keepWorkspace)
            await ReleaseInterruptedCopiesAsync(folder).ConfigureAwait(false);
        else await Failure.RetrySharingAsync(() => TemporaryTree.Delete(root, folder, workspace: true)).ConfigureAwait(false);
    }

    internal static async Task ReleaseInterruptedCopiesAsync(string folder)
    {
        using var lease = WimMountManager.Acquire(folder);
        if (HasMount(folder)) throw new IOException("Há uma montagem pendente nesta sessão.");
        // Somente artefatos de tentativas anteriores. Original contém a mídia em uso.
        foreach (string file in Directory.GetFiles(folder, "scan-*.wim"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file)[5..], "N", out _)) continue;
            OfflineRegistry.RejectLink(file);
            await Failure.RetrySharingAsync(() => File.Delete(file)).ConfigureAwait(false);
        }
        foreach (string path in Directory.GetDirectories(folder, "build-*"))
        {
            var name = Path.GetFileName(path)[6..];
            if (name.Length is not (8 or 32) || !name.All(char.IsAsciiHexDigit)) continue;
            await Failure.RetrySharingAsync(() => TemporaryTree.Delete(folder, path)).ConfigureAwait(false);
        }
    }

    private async Task ResetAsync()
    {
        Source = null;
        if (job != null) await CleanAsync(job);
        job = null;
    }

    public ValueTask DisposeAsync() => new(gate.CloseAsync(CloseCoreAsync));

    private async Task CloseCoreAsync(bool safe)
    {
        if (lease == null) return;
        try
        {
            if (safe) await ResetAsync().ConfigureAwait(false);
            else Report("Saída de processo não confirmada. A sessão será recuperada na próxima abertura.");
        }
        finally
        {
            // Se a limpeza falhar, o marcador persistido fica para a próxima sessão com acesso exclusivo.
            job = null;
            Source = null;
            lease.Dispose();
            lease = null;
        }
    }

    private async Task<ImageSource> OpenCoreAsync(string path, CancellationToken ct)
    {
        path = Path.GetFullPath(path);
        if (Path.GetExtension(path).ToLowerInvariant() is not (".iso" or ".wim" or ".esd") ||
            !File.Exists(path) || MediaEngine.IsInside(root, path))
            throw new IOException("Escolha uma ISO, WIM ou ESD existente fora da área temporária.");
        await InitializeCoreAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        string id = Guid.NewGuid().ToString("N");
        string candidate = Path.Combine(root, id);
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        foreach (var identity in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(identity, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(candidate).Create(acl);
        try
        {
            using var marker = File.Open(Path.Combine(candidate, ".winforge"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            marker.Write(System.Text.Encoding.ASCII.GetBytes(id));
            marker.Flush(true);
        }
        catch (Exception error)
        {
            await Failure.CleanupAsync(error, () =>
            {
                File.Delete(Path.Combine(candidate, ".winforge"));
                Directory.Delete(candidate, recursive: false);
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            throw;
        }

        // O projeto anterior só é liberado depois que todos os índices novos foram lidos.
        try
        {
            var next = await ReadSourceAsync(path, candidate, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await ResetAsync().ConfigureAwait(false);
            job = candidate;
            return Source = next;
        }
        catch (Exception error)
        {
            await Failure.CleanupAsync(error, () => CleanAsync(candidate)).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<ImageSource> ReadSourceAsync(string path, string workspace, CancellationToken ct)
    {
        string? media = null;
        string install = path;
        IReadOnlyList<Edition> boot = [];
        if (Path.GetExtension(path).Equals(".iso", StringComparison.OrdinalIgnoreCase))
        {
            media = Path.Combine(workspace, "Original");
            await engine.ExtractAsync(path, media, ct);
            string sources = Path.Combine(media, "sources");
            var images = new[] { "install.wim", "install.esd" }.Select(n => Path.Combine(sources, n)).Where(File.Exists).ToList();
            if (images.Count != 1) throw new InvalidDataException("É esperado um único sources\\install.wim ou install.esd. Mídia SWM dividida não suportada.");
            install = images.Single();
            boot = await engine.EditionsAsync(Path.Combine(sources, "boot.wim"), ct);
        }
        var editions = await engine.EditionsAsync(install, ct);
        return new(path, install, media, editions, boot);
    }

    public static int[] Order(IEnumerable<Edition> editions, int primary, IEnumerable<int> retain)
    {
        var valid = editions.Select(e => e.Index).ToHashSet();
        int[] result = retain.Prepend(primary).Distinct().ToArray();
        if (result.Any(i => !valid.Contains(i))) throw new InvalidDataException("Índice de imagem inválido.");
        return result;
    }

    private async Task<T> InspectCoreAsync<T>(int index, Func<string, CancellationToken, Task<T>> read, CancellationToken ct)
        where T : class
    {
        EnsureReady();
        var source = Current;
        int selected = Order(source.Editions, index, [])[0];
        // A extração de ISO já está dentro da área exclusiva e pode ser protegida
        // pelo diário. Não criar outro WIM só para consultar um índice.
        if (CanInspectInPlace(source, Job))
        {
            T? snapshot = null;
            await engine.MountAsync(source.Install, selected, MountPath(), false,
                async (dir, token) => snapshot = await read(dir, token), ct).ConfigureAwait(false);
            return snapshot ?? throw new InvalidDataException("A inspeção da edição não retornou dados.");
        }
        string temp = Path.Combine(Job, $"scan-{Guid.NewGuid():N}.wim");
        T? result = null;
        Exception? failure = null;
        try
        {
            await engine.ExportAsync(source.Install, temp, [selected], ct);
            await engine.MountAsync(temp, 1, MountPath(), false,
                async (dir, token) => result = await read(dir, token), ct);
            return result ?? throw new InvalidDataException("A inspeção da edição não retornou dados.");
        }
        catch (Exception ex) { failure = ex; throw; }
        finally { await FinishAttemptAsync(failure, () => File.Delete(temp)).ConfigureAwait(false); }
    }

    internal static bool CanInspectInPlace(ImageSource source, string workspace) =>
        source.Media != null && Path.GetFullPath(source.Install).Equals(
            Path.Combine(workspace, "Original", "sources", "install.wim"), StringComparison.OrdinalIgnoreCase);

    internal static bool HasMount(string folder) => WimMountManager.HasPending(folder) ||
        Directory.EnumerateFiles(folder, ".hive-*.lock").Any() ||
        Directory.EnumerateDirectories(folder, "mount-*").Any();
    private void EnsureReady()
    {
        if (!initialized || !OwnedWorkspace(Job) || HasMount(Job))
            throw new IOException("Verifique o projeto com Limpar Montagens Órfãs antes de continuar.");
    }

    private Task FinishAttemptAsync(Exception? error, Action cleanup) =>
        Failure.CleanupAsync(error, () =>
        {
            if (!HasMount(Job)) return Failure.RetrySharingAsync(cleanup);
            Report("Dados preservados para recuperação. Use Limpar Montagens Órfãs na seção Imagem.");
            return Task.CompletedTask;
        });

    private string MountPath() => Path.Combine(Job, "mount-" + Guid.NewGuid().ToString("N"));

    public static Component Match(ComponentChange change, IReadOnlyList<Component> inventory, bool advanced)
    {
        var item = inventory.SingleOrDefault(i => i.Kind == change.Kind && i.Name == change.Name);
        return VerifyChange(change, item, advanced);
    }

    private static Component VerifyChange(ComponentChange change, Component? item, bool advanced)
    {
        if (item == null || item.Locked || item.Active == change.Enable || (item.Kind == "Package" && !advanced) ||
            (change.Enable && item.Kind is not ("Feature" or "Capability")))
            throw new InvalidDataException($"Operação indisponível ou protegida. Atualize o inventário e confira {change.Name}.");
        return item;
    }

    internal static bool NeedsInstallMount(StudioProfile profile, int registryEdits) =>
        registryEdits != 0 || profile.Components.Count > 0 || profile.FirstSignInApps.Count > 0 ||
        profile.FirstSignInFamilies.Count > 0 || profile.Drivers.Any(d => d.Install) ||
        profile.Updates.Count > 0;

    private async Task<Product> BuildCoreAsync(BuildRequest request, CancellationToken ct)
    {
        EnsureReady();
        var source = Current;
        var profile = request.Profile;
        var tweaks = profile.Resolve();
        var exclusions = AppExclusions.Resolve(profile.FirstSignInApps);
        var requestedFamilies = profile.FirstSignInFamilies.ToArray();
        bool checkOnSignIn = exclusions.Length > 0 || requestedFamilies.Length > 0;
        bool minimalPins = tweaks.Any(t => t.Id == "ui-minimal-start-pins");
        var commands = tweaks.Where(t => t.Command != null).Select(t => t.Command!).ToArray();
        var output = Path.GetFullPath(request.Output);
        var ext = Path.GetExtension(output).ToLowerInvariant();
        var iso = ext == ".iso";
        if (ext is not (".iso" or ".wim" or ".esd") || Path.Exists(output) || MediaEngine.IsInside(root, output))
            throw new IOException("Escolha um novo destino ISO, WIM ou ESD fora do espaço temporário.");
        int[] indexes = Order(source.Editions, request.Primary, request.Retain);
        var edition = source.Editions.Single(e => e.Index == request.Primary);
        var arch = edition.Architecture;
        bool esd = iso ? profile.Esd : ext == ".esd";
        var boot = Provision.BootEdits(profile.Setup);
        var setupEdits = Provision.InstallEdits(profile.Setup).ToArray();
        var edits = tweaks.SelectMany(t => t.Edits).Concat(setupEdits)
            .Concat(checkOnSignIn ? new[] { AppExclusions.RunOnce } : []).ToArray();
        var bootDrivers = profile.Drivers.Where(d => d.Boot).ToArray();
        foreach (var path in profile.Drivers.Select(d => d.Path).Concat(profile.Updates)) RequireExternalPath(path);
        if (profile.FeatureSource != null) RequireExternalPath(profile.FeatureSource);
        if (iso && source.Media == null) throw new InvalidDataException("A ISO de origem é necessária para os arquivos de boot.");
        if (iso) _ = MediaEngine.BootFiles(source.Media!, profile.NoPrompt);
        if (!iso && (commands.Length > 0 || profile.Apps.Count > 0 || bootDrivers.Length > 0 || boot.Length > 0 ||
            setupEdits.Length > 0 || Provision.Xml(profile.Setup, arch, false).Length > 0))
            throw new InvalidOperationException("O arquivo avulso não inclui boot, comandos, programas ou autounattend.xml. Use a saída ISO ou retire essas opções.");
        var apps = await profile.ResolveAppsAsync(ct);
        Provision.Validate(profile.Setup, apps, commands);
        if (iso) Provision.ValidateMedia(source.Media!, arch, apps, apps.Length > 0 || commands.Length > 0);
        if (profile.Setup.Partition && profile.NoPrompt)
            throw new InvalidOperationException("Mantenha a confirmação de boot UEFI ao usar o apagamento automático de disco.");
        if (profile.Drivers.Any(d => !Directory.Exists(d.Path)) || profile.Updates.Any(p => !File.Exists(p)))
            throw new FileNotFoundException("Confira as pastas de drivers e os pacotes de atualização.");
        if (profile.FeatureSource != null && profile.Components.Any(c => c.Enable) && !Directory.Exists(profile.FeatureSource))
            throw new DirectoryNotFoundException("A pasta de recursos selecionada não está mais disponível.");
        if (iso && (boot.Length != 0 || bootDrivers.Length != 0) && !source.Boot.Any(b => b.Index == request.BootIndex))
            throw new InvalidDataException("Selecione o índice do Windows Setup.");
        bool serviceInstall = NeedsInstallMount(profile, edits.Length);
        // ExportAsync já usa um temporário no volume de destino, verifica os índices e publica por renomeação.
        if (!iso && !serviceInstall)
        {
            Report("Exportando os índices selecionados diretamente para o formato de saída.");
            await engine.ExportAsync(source.Install, output, indexes, ct).ConfigureAwait(false);
            return new(output, "");
        }
        MediaEngine.CheckSpace(Job, Math.Max(6 * GiB, new FileInfo(source.Install).Length * (esd && serviceInstall ? 3 : 2)));
        string temp = Path.Combine(Job, "build-" + Guid.NewGuid().ToString("N"));
        MediaEngine.CreateExclusiveDirectory(temp);
        Exception? failure = null;
        try
        {
            string media = Path.Combine(temp, "DVD");
            string work = Path.Combine(temp, "edit.wim");
            string final = iso ? Path.Combine(media, "sources", esd ? "install.esd" : "install.wim") : output;
            if (iso)
            {
                await CopyMediaAsync(source.Media!, media, source.Install, ct);
                if (boot.Length != 0 || bootDrivers.Length != 0)
                {
                    await engine.MountAsync(Path.Combine(media, "sources", "boot.wim"), request.BootIndex, MountPath(), true,
                        async (dir, token) =>
                        {
                            foreach (var driver in bootDrivers) await engine.DriversAsync(dir, driver.Path, token);
                            await engine.WithMountedImageAsync(dir, () => Registry.ApplyAsync(dir, boot, false, token), token);
                        }, ct);
                }
            }
            await engine.ExportAsync(source.Install, serviceInstall ? work : final, indexes, ct);
            if (serviceInstall)
            {
                await engine.MountAsync(work, 1, MountPath(), true, async (dir, token) =>
                {
                    foreach (var update in profile.Updates) await engine.UpdateAsync(dir, update, token);
                    foreach (var driver in profile.Drivers.Where(d => d.Install)) await engine.DriversAsync(dir, driver.Path, token);
                    string[] verifiedFamilies = [];
                    if (profile.Components.Count > 0 || checkOnSignIn)
                    {
                        var kinds = profile.Components.Select(c => c.Kind);
                        var inventory = await engine.InventoryAsync(dir, checkOnSignIn ? kinds.Append("Appx") : kinds, token);
                        if (requestedFamilies.Length > 0)
                        {
                            var warnings = new List<string>();
                            var observed = ImageAppInventory.ReadManifests(dir, inventory.Where(i => i.Kind == "Appx").ToArray(), warnings, token);
                            foreach (var warning in warnings) Report(warning);
                            verifiedFamilies = AppExclusions.MatchFamilies(requestedFamilies, observed);
                        }
                        var lookup = inventory.ToDictionary(item => (item.Kind, item.Name));
                        // Validar o lote inteiro contra a leitura atual antes da primeira remoção.
                        var planned = AppExclusions.Plan(profile.Components, exclusions, inventory, verifiedFamilies);
                        var changes = planned.Select(change => (Change: change,
                            Item: VerifyChange(change, lookup.GetValueOrDefault((change.Kind, change.Name)), request.AllowPackages))).ToArray();
                        if (checkOnSignIn)
                            Report($"Apps do primeiro acesso • {planned.Count - profile.Components.Count} remoções adicionais na imagem. " +
                                $"Verificação por nova conta • {exclusions.Length + verifiedFamilies.Length} aplicativo(s).");
                        foreach (var (change, item) in changes)
                        {
                            if (change.Enable)
                            {
                                var payload = profile.FeatureSource;
                                if (payload == null && source.Media != null && item.Kind == "Feature")
                                {
                                    var sxs = Path.Combine(source.Media, "sources", "sxs");
                                    if (Directory.Exists(sxs)) payload = sxs;
                                }
                                await engine.EnableAsync(dir, item, token, payload);
                            }
                            else await engine.RemoveAsync(dir, item, request.AllowPackages, token);
                        }
                        if (planned.Any(c => c.Kind == "Appx"))
                        {
                            Report("Conferindo novamente os pacotes Appx antes de salvar a edição.");
                            var remaining = await engine.InventoryAsync(dir, ["Appx"], token);
                            AppExclusions.VerifyRemoved(planned, exclusions, remaining, verifiedFamilies);
                            Report($"Remoção confirmada pelo DISM • {planned.Count(c => c.Kind == "Appx")} pacote(s).");
                        }
                    }
                    var removeFiles = tweaks.Any(t => t.TechnicalImplementation.RemoveFiles is { Length: > 0 });
                    await engine.WithMountedImageAsync(dir, async () =>
                    {
                        if (minimalPins || checkOnSignIn)
                        {
                            Report("Preparando o menu Iniciar e as opções do primeiro acesso na imagem.");
                            await AppExclusions.WriteAsync(dir, minimalPins, exclusions, token, verifiedFamilies).ConfigureAwait(false);
                        }
                        await Registry.ApplyAsync(dir, edits, removeFiles, token).ConfigureAwait(false);
                    }, token);
                }, ct);
                // Reexportar após o commit remove do contêiner os dados que perderam referência.
                await engine.ExportAsync(work, final, Enumerable.Range(1, indexes.Length), ct);
            }
            if (!iso) return new(output, "");
            await Provision.WriteAsync(media, profile.Setup, arch, apps, commands, new Forwarder(Report), ct);
            return new(output, await engine.BuildIsoAsync(media, output, profile.NoPrompt, ct));
        }
        catch (Exception ex) { failure = ex; throw; }
        finally { await FinishAttemptAsync(failure, () => TemporaryTree.Delete(Job, temp)).ConfigureAwait(false); }
    }

    private sealed class Forwarder(Action<string> action) : IProgress<string>
    {
        public void Report(string value) => action(value);
    }

    private async Task CopyMediaAsync(string source, string target, string exclude, CancellationToken ct)
    {
        Directory.CreateDirectory(target);
        foreach (var path in Directory.EnumerateFileSystemEntries(source))
        {
            ct.ThrowIfCancellationRequested();
            if (path.Equals(exclude, StringComparison.OrdinalIgnoreCase)) continue;
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("A mídia contém links incompatíveis com uma cópia segura.");
            string next = Path.Combine(target, Path.GetFileName(path));
            if (Directory.Exists(path)) await CopyMediaAsync(path, next, exclude, ct);
            else
            {
                if (new FileInfo(path).Length > 16_000_000) Report("Copiando " + Path.GetFileName(path));
                await using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
                await using var dst = new FileStream(next, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
                await src.CopyToAsync(dst, ct);
            }
        }
    }
}
