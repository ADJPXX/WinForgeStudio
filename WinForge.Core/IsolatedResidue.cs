namespace WinForge.Core;

public sealed record IsolatedResidue(string Path, string? Origin, DateTimeOffset? IsolatedAtUtc,
    long? SizeBytes, string? BlockReason)
{
    public int Entries { get; init; }
    public bool CanDelete => BlockReason == null && Origin != null && IsolatedAtUtc != null && SizeBytes != null;
}

public interface IResidueSession
{
    Task<IReadOnlyList<IsolatedResidue>> ListResiduesAsync(CancellationToken ct);
    Task DeleteResidueAsync(IsolatedResidue residue, CancellationToken ct);
}

public sealed partial class StudioSession : IResidueSession
{
    // Somente a instância oferecida pela última listagem pode ser confirmada.
    // Uma cópia do registro ou um caminho fornecido pelo chamador não é autorização.
    private readonly Dictionary<IsolatedResidue, (ResidueOrigin Origin, ResidueSnapshot Snapshot)> candidates =
        new(ReferenceEqualityComparer.Instance);

    public Task<IReadOnlyList<IsolatedResidue>> ListResiduesAsync(CancellationToken ct) =>
        gate.RunAsync<IReadOnlyList<IsolatedResidue>>(async () =>
        {
            candidates.Clear();
            if (lease == null) throw new InvalidOperationException("Verifique as sessões antes de consultar os resíduos.");
            Cleanup.RequireAccess();
            var result = new List<IsolatedResidue>();
            foreach (string rootPath in previousRoots.Prepend(Cleanup.Jobs))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var jobs = OpenRoot(rootPath);
                    using var exclusive = RootNames.Equals(rootPath, Cleanup.Jobs) ? null : LockRoot(rootPath);
                    const int maxRoots = 16_384;
                    string[] paths = IsolatedFolders(rootPath).Take(maxRoots + 1).ToArray();
                    if (paths.Length > maxRoots)
                        throw new IOException($"Foram encontradas {paths.Length:N0} pastas isoladas. Limite de {maxRoots:N0} pastas por raiz.");
                    if (paths.Length == 0) continue;
                    Array.Sort(paths, StringComparer.Ordinal);
                    try { await RequireIdleAsync(rootPath, ct).ConfigureAwait(false); }
                    catch (Exception error) when (error is not OperationCanceledException && !Failure.HasUnconfirmedProcess(error))
                    {
                        result.AddRange(paths.Select(path => new IsolatedResidue(path, null, null, null,
                            "Não foi possível confirmar a liberação. " + error.Message)));
                        continue;
                    }
                    foreach (string path in paths)
                    {
                        ct.ThrowIfCancellationRequested();
                        result.Add(InspectResidue(path, ct));
                    }
                }
                catch (Exception error) when (Unavailable(error) && !Failure.HasUnconfirmedProcess(error))
                {
                    if (MissingDefault(rootPath, error))
                        Report("Pasta padrão ainda ausente • " + rootPath);
                    else result.Add(new(rootPath, null, null, null, "Exclusão bloqueada. " + error.Message));
                }
            }
            return result;
        }, ct);

    private Action<int, long> ResidueProgress(string phase, int total = 0) => (count, bytes) =>
    {
        try
        {
            progress.Report(new("Resíduos", $"{phase} • {count:N0} entradas • {bytes:N0} bytes",
                total > 0 ? Math.Min(100, count * 100d / total) : null) { ResetPercent = total == 0 });
        }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Falha ao informar a varredura. {0}", error); }
    };

    private IsolatedResidue InspectResidue(string path, CancellationToken ct)
    {
        ResidueOrigin? origin = null;
        string? original = null;
        try
        {
            string file = ResidueOrigin.Marker(path);
            if (File.Exists(file))
            {
                using var marker = new ResidueEntry(file);
                origin = ResidueOrigin.Read(path, marker);
                original = Path.Combine(Path.GetDirectoryName(path)!, origin.Session, origin.Mount);
            }
            using var tree = new ResidueTree();
            var snapshot = tree.Inspect(path, origin, delete: false, ct, progress: ResidueProgress("Medindo " + Path.GetFileName(path)));
            if (origin == null)
                return new(path, null, null, snapshot.Bytes, "Sem registro de procedência. Exclusão bloqueada.") { Entries = snapshot.Count };
            var row = new IsolatedResidue(path, original, origin.IsolatedAtUtc, snapshot.Bytes, null) { Entries = snapshot.Count };
            candidates.Add(row, (origin, snapshot));
            return row;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or System.Text.Json.JsonException or OverflowException or ArgumentException)
        {
            return new(path, original, origin?.IsolatedAtUtc, null, "Exclusão bloqueada. " + error.Message);
        }
    }

    public Task DeleteResidueAsync(IsolatedResidue residue, CancellationToken ct) =>
        gate.RunAsync(async () =>
        {
            if (!residue.CanDelete || !candidates.TryGetValue(residue, out var confirmed))
                throw new InvalidOperationException("Selecione e confirme um resíduo da listagem atual.");
            candidates.Clear();
            if (lease == null) throw new InvalidOperationException("Verifique as sessões antes de excluir resíduos.");
            Cleanup.RequireAccess();
            string rootPath = Path.GetDirectoryName(residue.Path)!;
            if (!RootNames.Equals(rootPath, Cleanup.Jobs) && !previousRoots.Contains(rootPath, RootNames))
                throw new IOException("A raiz não faz parte desta sessão.");
            using var jobs = OpenRoot(rootPath);
            using var exclusive = RootNames.Equals(rootPath, Cleanup.Jobs) ? null : LockRoot(rootPath);
            await RequireIdleAsync(rootPath, ct).ConfigureAwait(false);
            using var marker = new ResidueEntry(ResidueOrigin.Marker(residue.Path), delete: true);
            if (ResidueOrigin.Read(residue.Path, marker) != confirmed.Origin)
                throw new InvalidDataException("O registro de isolamento mudou. Atualize a lista de resíduos.");
            using var tree = new ResidueTree();
            int count = confirmed.Snapshot.Count;
            if (tree.Inspect(residue.Path, confirmed.Origin, delete: true, ct,
                progress: ResidueProgress("Preparando manifesto", count)) != confirmed.Snapshot)
                throw new IOException("O conteúdo do resíduo mudou. Atualize a lista antes de confirmar.");
            await RequireIdleAsync(rootPath, ct).ConfigureAwait(false);
            tree.Delete(ct, progress: ResidueProgress("Excluindo itens confirmados", count),
                verifying: ResidueProgress("Revalidando após consulta DISM", count));
            marker.Delete();
            Recovery.LastCheck = IsolatedFolders(rootPath).Any() || IsolatedFolders(Cleanup.Jobs).Any()
                ? MountCheck.Isolated : previousRoots.Length == 0 ? MountCheck.Clear : MountCheck.NotRun;
            Report("Pasta residual excluída após confirmação • " + residue.Path);
        }, ct);

    private async Task RequireIdleAsync(string rootPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var cleanup = Cleanup;
        ResidueOrigin.RequireIdentitySupport(rootPath);
        if (!initialized || cleanup.RequireIdle == null)
            throw new InvalidOperationException("Verificação de montagens pendente. Use Limpar agora.");
        // O inventário cobre o diretório isolado, a sessão de origem (que pode
        // já ter sido removida) e imagens em uso por ferramentas externas.
        try { await cleanup.RequireIdle(rootPath, ct).ConfigureAwait(false); }
        catch (Exception error) when (Failure.HasUnconfirmedProcess(error))
        {
            MarkPending();
            throw;
        }
        ct.ThrowIfCancellationRequested();
        ResidueTree.RequireNoMarkers(rootPath);
        foreach (string folder in Directory.EnumerateDirectories(rootPath))
        {
            ct.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out _)) continue;
            using var workspace = MediaPathLease.Folder(folder);
            ResidueTree.RequireNoMarkers(folder);
        }
        ct.ThrowIfCancellationRequested();
    }
}
