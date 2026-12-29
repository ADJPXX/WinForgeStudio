using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace WinForge.Core;

public sealed partial class MediaEngine
{
    private sealed class Session
    {
        public Dictionary<string, Component>? Inventory { get; set; }
        private readonly OperationGate gate = new();
        public Exception? Error { get; private set; }

        public Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken ct) =>
            gate.RunAsync(async () =>
            {
                if (Error != null) throw new IOException("Uma operação anterior invalidou esta montagem.", Error);
                try { return await work().ConfigureAwait(false); }
                catch (Exception ex) { Error = ex; throw; }
            }, ct);

        public Task DrainAsync() => gate.CloseAsync(_ => Task.CompletedTask);
    }

    private readonly ConcurrentDictionary<string, Session> _active = new(Paths);

    internal void RequireActiveMount(string mount) => _ = RequireSession(mount);

    // Remover a sessão do índice impede novas entradas. A barreira também aguarda
    // operações que um callback de manutenção tenha iniciado sem aguardar.
    internal async Task RunMountedWorkAsync(string mountDir, Func<string, CancellationToken, Task> work, CancellationToken ct)
    {
        mountDir = Normalize(mountDir);
        var session = new Session();
        if (!_active.TryAdd(mountDir, session))
            throw new InvalidOperationException("Já há uma operação nesta pasta.");
        Exception? failure = null;
        try { await work(mountDir, ct).ConfigureAwait(false); }
        catch (Exception e) { failure = e; throw; }
        finally
        {
            _active.TryRemove(mountDir, out _);
            await session.DrainAsync().ConfigureAwait(false);
            if (session.Error is { } error && !ReferenceEquals(failure, error))
            {
                if (failure != null) throw new AggregateException(failure, error);
                ExceptionDispatchInfo.Capture(error).Throw();
            }
        }
    }

    private Session RequireSession(string mount)
    {
        if (!_active.TryGetValue(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mount)), out var session))
            throw new InvalidOperationException("Selecione uma imagem montada pelo WinForge nesta sessão.");
        return session;
    }

    internal Task WithMountedImageAsync(string mount, Func<Task> work, CancellationToken ct) =>
        RequireSession(mount).RunAsync(async () => { await work().ConfigureAwait(false); return true; }, ct);

    public async Task<IReadOnlyList<Edition>> EditionsAsync(string image, CancellationToken ct)
    {
        image = ExistingFile(image, ".wim", ".esd");
        var summary = await DismAsync("Listar índices", ct, "/Get-ImageInfo", "/ImageFile:" + image).ConfigureAwait(false);
        List<Edition> editions = [];
        foreach (int index in DismFormat.Indexes(summary))
        {
            var detail = await DismAsync($"Edição {index}", ct, "/Get-ImageInfo",
                "/ImageFile:" + image, "/Index:" + index).ConfigureAwait(false);
            var edition = DismFormat.Detail(detail);
            if (edition.Index != index) throw new InvalidDataException("Índice diferente do solicitado.");
            editions.Add(edition);
        }
        return editions;
    }

    internal static FileStream OpenExternalImage(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            MediaPathLease.VerifyHandle(stream.SafeFileHandle, path);
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    internal async Task<(IReadOnlyList<Edition> Editions, string Hash)> ReadExternalImageAsync(
        string image, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        image = ExistingFile(image, ".wim", ".esd");
        using var parent = MediaPathLease.Parent(image);
        await using var file = OpenExternalImage(image);
        string hash = await HashAsync(file, ct).ConfigureAwait(false);
        var editions = await EditionsAsync(image, ct).ConfigureAwait(false);
        return (editions, hash);
    }

    // Manter o mesmo bloqueio de leitura da conferência dos bytes até o fim da exportação.
    internal async Task VerifyExternalImageAsync(ImageSource source, FileStream file,
        Func<string, CancellationToken, Task<IReadOnlyList<Edition>>> read, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(source.SourceHash) || !SamePath(source.Install, file.Name) ||
            await HashAsync(file, ct).ConfigureAwait(false) != source.SourceHash)
            throw new InvalidDataException("O conteúdo da imagem de origem mudou. Reabra o WIM ou ESD e confira as edições.");
        var current = await read(source.Install, ct).ConfigureAwait(false);
        if (current.Count == 0 || !current.SequenceEqual(source.Editions))
            throw new InvalidDataException("A edição, o índice, a versão, a arquitetura ou o tamanho da origem mudou. Reabra a imagem.");
    }

    internal static void VerifyExportedEditions(IReadOnlyList<Edition> expected, IReadOnlyList<Edition> actual)
    {
        if (actual.Count != expected.Count)
            throw new InvalidDataException("Quantidade de edições diferente da seleção.");
        for (int n = 0; n < expected.Count; n++)
        {
            var (index, name, version, architecture, _) = actual[n];
            var selected = expected[n];
            if (index != n + 1 || name != selected.Name || version != selected.Version || architecture != selected.Architecture)
                throw new InvalidDataException($"A edição exportada no índice {n + 1} diverge da seleção. Confira {selected.Name}.");
        }
    }

    public Task ExportAsync(string source, string destination, IEnumerable<int> indexes, CancellationToken ct) =>
        ExportCoreAsync(source, destination, indexes, null, ct);

    internal Task ExportAsync(ImageSource source, string destination, IEnumerable<int> indexes, CancellationToken ct) =>
        ExportCoreAsync(source.Install, destination, indexes, source, ct);

    internal Task<string> ExportProductAsync(string source, string destination, IEnumerable<int> indexes,
        ImageSource? expected, CancellationToken ct) =>
        ExportCoreAsync(source, destination, indexes, expected, ct, computeHash: true);

    private async Task<string> ExportCoreAsync(string source, string destination, IEnumerable<int> indexes,
        ImageSource? expected, CancellationToken ct, bool computeHash = false)
    {
        ct.ThrowIfCancellationRequested();
        RequireAdmin();
        source = ExistingFile(source, ".wim", ".esd");
        var ids = indexes.ToArray();
        if (ids.Length == 0 || ids.Any(i => i < 1) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Selecione um ou mais índices positivos, sem repetições.", nameof(indexes));
        using var inputPath = MediaPathLease.Parent(source);
        await using var locked = expected is { Media: null } ? OpenExternalImage(source) : null;
        if (locked != null)
            await VerifyExternalImageAsync(expected!, locked, EditionsAsync, ct).ConfigureAwait(false);
        var selected = expected == null ? null : ids.Select(id => expected.Editions.SingleOrDefault(e => e.Index == id)
            ?? throw new InvalidDataException($"Índice de origem ausente. {id}")).ToArray();
        destination = Vacant(destination);
        using var outputPath = MediaPathLease.Parent(destination);
        long bytes = new FileInfo(source).Length;
        CheckOutputSpace(destination, checked(bytes + GiB), bytes);
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, $".wf-{Guid.NewGuid():N}{Path.GetExtension(destination)}");
        Exception? failure = null;
        try
        {
            for (int n = 0; n < ids.Length; n++)
            {
                if (n == 0) ValidateDestination(temp);
                else ExistingFile(temp, ".wim", ".esd");
                await DismAsync($"Exportar índice {ids[n]} • {n + 1}/{ids.Length}", ct,
                    DismCommands.Export(source, temp, ids[n], n == 0)).ConfigureAwait(false);
            }
            if (selected != null)
                VerifyExportedEditions(selected, await EditionsAsync(temp, ct).ConfigureAwait(false));
            else
            {
                var actual = DismFormat.Indexes(await DismAsync("Verificar índices", ct,
                    "/Get-ImageInfo", "/ImageFile:" + temp).ConfigureAwait(false));
                if (!actual.SequenceEqual(Enumerable.Range(1, ids.Length)))
                    throw new InvalidDataException("A imagem exportada não contém os índices esperados.");
            }
            string digest = "";
            if (computeHash)
            {
                await using var file = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read,
                    131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
                digest = await HashAsync(file, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            PublishFile(temp, destination);
            return digest;
        }
        catch (Exception e) { failure = e; throw; }
        finally
        {
            if (failure != null)
                await Failure.CleanupAsync(failure, () => Failure.RetrySharingAsync(() => DeleteTemporaryFile(temp))).ConfigureAwait(false);
        }
    }

    private static readonly (string Kind, string Query, string Title)[] InventoryQueries =
    [
        ("Appx", "/Get-ProvisionedAppxPackages", "Aplicativos provisionados"),
        ("Capability", "/Get-Capabilities", "Recursos sob demanda"),
        ("Feature", "/Get-Features", "Recursos opcionais"),
        ("Package", "/Get-Packages", "Pacotes do sistema")
    ];

    // O perfil escolhe quais categorias reler. Os argumentos vêm exclusivamente da lista acima.
    internal static (string Kind, string Query, string Title)[] QueriesFor(IEnumerable<string> kinds)
    {
        var requested = kinds.ToHashSet(StringComparer.Ordinal);
        var queries = InventoryQueries.Where(q => requested.Contains(q.Kind)).ToArray();
        if (queries.Length == 0 || queries.Length != requested.Count)
            throw new InvalidDataException("Selecione uma ou mais categorias válidas do inventário.");
        return queries;
    }

    public Task<IReadOnlyList<Component>> InventoryAsync(string mount, CancellationToken ct) =>
        InventoryAsync(mount, InventoryQueries.Select(q => q.Kind), ct);

    internal async Task<IReadOnlyList<Component>> InventoryAsync(string mount, IEnumerable<string> kinds, CancellationToken ct)
    {
        Session session = RequireSession(mount);
        var queries = QueriesFor(kinds);
        return await session.RunAsync(() => ReadInventoryAsync(session, mount, queries, ct), ct).ConfigureAwait(false);
    }

    public Task<ImageAppInventory> AppsAsync(string mount, CancellationToken ct) => AppsAsync(mount, ct, null);

    internal async Task<ImageAppInventory> AppsAsync(string mount, CancellationToken ct, AutomaticRecovery? recovery)
    {
        var session = RequireSession(mount);
        return await session.RunAsync(async () =>
        {
            var (_, query, title) = QueriesFor(["Appx"]).Single();
            Task<string> List(CancellationToken token) => ListAsync(mount, title, query, token);
            var inventory = await ImageAppInventory.InspectAsync(mount,
                token => recovery == null ? List(token) : recovery.AppxQueryAsync(List, token), ct).ConfigureAwait(false);
            Report(title, $"{inventory.Apps.Count} provisionados, {inventory.OneDriveInstallers.Count} " +
                $"instaladores do OneDrive, {inventory.StagedApps.Count} em WindowsApps, " +
                $"{inventory.SystemApps.Count} em SystemApps, {inventory.DesktopApps.Count} registros de programas de desktop " +
                $"e {inventory.StartEntries.Count} entradas do Iniciar.", 100);
            return inventory;
        }, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Component>> OtherComponentsAsync(string mount, CancellationToken ct)
    {
        var session = RequireSession(mount);
        var queries = QueriesFor(["Capability", "Feature", "Package"]);
        return await session.RunAsync(() => ReadInventoryAsync(null, mount, queries, ct), ct).ConfigureAwait(false);
    }

    private Task<string> ListAsync(string mount, string title, string query, CancellationToken ct)
    {
        string image = "/Image:" + Path.GetFullPath(mount);
        return query == "/Get-ProvisionedAppxPackages"
            ? DismAsync(title, ct, image, query)
            : DismAsync(title, ct, image, query, "/Format:List");
    }

    private async Task<IReadOnlyList<Component>> ReadInventoryAsync(Session? session, string mount,
        (string Kind, string Query, string Title)[] queries, CancellationToken ct)
    {
        List<Component> all = [];
        foreach ((string kind, string query, string title) in queries)
        {
            string listing = await ListAsync(mount, title, query, ct).ConfigureAwait(false);
            var items = DismFormat.Components(kind, listing, requireComplete: true).ToArray();
            if (items.Length == 0 && kind is "Feature" or "Package")
                throw new InvalidDataException($"A lista de {title.ToLowerInvariant()} não foi reconhecida.");
            Report(title, $"{items.Length} itens encontrados.", 100);
            all.AddRange(items);
        }
        if (session != null)
            session.Inventory = all.ToDictionary(i => i.Kind + ":" + i.Name, StringComparer.OrdinalIgnoreCase);
        return all;
    }

    public Task RemoveAsync(string mount, Component item, bool advanced, CancellationToken ct) =>
        ChangeAsync(mount, item, false, advanced, null, ct);

    public Task EnableAsync(string mount, Component item, CancellationToken ct, string? source = null) =>
        ChangeAsync(mount, item, true, false, source, ct);

    private async Task ChangeAsync(string mount, Component item, bool enable, bool advanced,
        string? source, CancellationToken ct)
    {
        Session session = RequireSession(mount);
        await session.RunAsync(() => ChangeCoreAsync(session, mount, item, enable, advanced, source, ct), ct).ConfigureAwait(false);
    }

    private async Task<bool> ChangeCoreAsync(Session session, string mount, Component item, bool enable, bool advanced,
        string? source, CancellationToken ct)
    {
        if (session.Inventory is null)
            await ReadInventoryAsync(session, mount, InventoryQueries, ct).ConfigureAwait(false);
        string key = item.Kind + ":" + item.Name;
        if (!session.Inventory!.TryGetValue(key, out var live) || live.State != item.State)
            throw new InvalidOperationException($"Atualize o inventário. O estado de {item.Name} diverge da imagem.");
        using var sourcePath = string.IsNullOrWhiteSpace(source) ? null : MediaPathLease.Folder(source);
        if (sourcePath != null)
            await Task.Run(() => MeasureFeatures(source!, mount, ct), ct).ConfigureAwait(false);
        string[] args = DismCommands.Change(Path.GetFullPath(mount), live, enable, advanced, source);
        await ExecuteAsync(Path.Combine(Environment.SystemDirectory, "dism.exe"), args,
            $"{(enable ? "Ativar" : "Desativar ou remover")} • {item.Name}", ct)
            .ConfigureAwait(false);
        session.Inventory.Remove(key);
        return true;
    }

    public async Task DriversAsync(string mount, string folder, CancellationToken ct)
    {
        await WithMountedImageAsync(mount, () => DriversCoreAsync(mount, folder, ct), ct).ConfigureAwait(false);
    }

    private static string SeparateFolder(string path, string mount, bool drivers = false)
    {
        string folder = Path.GetFullPath(path);
        if (IsInside(folder, mount) || IsInside(mount, folder))
            throw new IOException(drivers
                ? "A pasta de drivers e a pasta de montagem não podem conter uma à outra."
                : "A fonte de recursos e a pasta de montagem não podem conter uma à outra.");
        if (drivers) StudioSession.RequireExternalPath(folder);
        folder = ValidateMediaPath(folder);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"Fonte de integração não encontrada. {folder}");
        return folder;
    }

    internal static (int Count, long Bytes) MeasureDrivers(string folder, string mount, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return ReadDrivers(SeparateFolder(folder, mount, drivers: true), ct);
    }

    private static (int Count, long Bytes) ReadDrivers(string folder, CancellationToken ct)
    {
        int count = 0;
        long bytes = 0;
        foreach (var file in SafeFiles(folder, ct))
        {
            bytes = checked(bytes + file.Length);
            if (Paths.Equals(file.Extension, ".inf") && file.Length > 0) count++;
        }
        if (count == 0) throw new FileNotFoundException($"A pasta não contém drivers .inf válidos. {folder}");
        return (count, bytes);
    }

    internal static long MeasureFeatures(string folder, string mount, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return SafeFiles(SeparateFolder(folder, mount), ct).Sum(file => file.Length);
    }

    internal static string PackagePath(string path, string mount)
    {
        StudioSession.RequireExternalPath(path);
        path = ExistingFile(path, ".msu", ".cab");
        if (IsInside(mount, path)) throw new IOException("O pacote não pode estar na pasta de trabalho.");
        if (new FileInfo(path).Length == 0) throw new InvalidDataException($"Pacote de atualização vazio. {path}");
        return path;
    }

    private async Task DriversCoreAsync(string mount, string folder, CancellationToken ct)
    {
        folder = SeparateFolder(folder, mount, drivers: true);
        using var parent = MediaPathLease.Folder(folder);
        var (count, _) = await Task.Run(() => ReadDrivers(folder, ct), ct).ConfigureAwait(false);
        await DismAsync($"Integrar drivers • {count} INF", ct, "/Image:" + Path.GetFullPath(mount), "/NoRestart",
            "/Add-Driver", "/Driver:" + folder, "/Recurse").ConfigureAwait(false);
    }

    public async Task UpdateAsync(string mount, string path, CancellationToken ct)
    {
        Session session = RequireSession(mount);
        await session.RunAsync(async () =>
        {
            path = PackagePath(path, mount);
            using var parent = MediaPathLease.Parent(path);
            using var package = File.OpenRead(path);
            MediaPathLease.VerifyHandle(package.SafeFileHandle, path);
            await DismAsync($"Integrar {Path.GetFileName(path)}", ct, "/Image:" + Path.GetFullPath(mount), "/NoRestart",
                "/Add-Package", "/PackagePath:" + path).ConfigureAwait(false);
            session.Inventory = null;
            return true;
        }, ct).ConfigureAwait(false);
    }

    // O enumerador padrão inclui arquivos ocultos e de sistema, necessários para a mídia de instalação.
    // Aproveitar tamanho, atributos e datas que a enumeração já devolve. Não reabrir
    // milhares de arquivos da ISO só para somar os tamanhos antes de copiá-los.
    private static IEnumerable<FileInfo> SafeFiles(string root, CancellationToken ct, List<DirectoryInfo>? folders = null)
    {
        using var lease = MediaPathLease.Folder(root);
        Stack<DirectoryInfo> pending = new();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var parent))
        {
            ct.ThrowIfCancellationRequested();
            RejectLink(parent.FullName);
            folders?.Add(parent);
            foreach (var entry in parent.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                RejectLink(entry.FullName, entry.Attributes);
                if (entry is DirectoryInfo directory) pending.Push(directory);
                else yield return (FileInfo)entry;
            }
        }
    }

    private static void RejectLink(string path) => RejectLink(path, File.GetAttributes(path));

    private static void RejectLink(string path, FileAttributes attributes) => MediaPathLease.CheckEntry(path, attributes);
}
