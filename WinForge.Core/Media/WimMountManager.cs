using System.Text.Json;

namespace WinForge.Core;

internal delegate Task<string> MountCommand(string stage, CancellationToken ct, params string[] arguments);
internal sealed record MountRecord(string Image, int Index, string Mount);

/// <summary>
/// Uma montagem por área de trabalho. O bloqueio de .winforge fica fora da árvore montada.
/// O diário sobrevive ao processo, inclusive quando o DISM falha antes de devolver o controle.
/// </summary>
internal sealed class WimMountManager(MountCommand run, Action<string> log)
{
    internal const string JournalName = "active_mounts.json";
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly OrphanCleanupService cleanup = new(run, log);

    private static IEnumerable<string> Journals(string workspace) =>
        Directory.EnumerateFileSystemEntries(workspace, JournalName)
            .Concat(Directory.EnumerateFileSystemEntries(workspace, ".wf-*.json"));

    internal static bool HasPending(string workspace) => Journals(workspace).Any();

    private static void RequirePlainPath(string path)
    {
        // Não tratar acesso negado como ausência. Na recuperação podem faltar a imagem ou a pasta.
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Link ou redirecionamento inválido na área de trabalho. " + path);
    }

    internal static FileStream Acquire(string workspace)
    {
        string id = Path.GetFileName(workspace);
        if (!Guid.TryParseExact(id, "N", out _) || !Path.IsPathFullyQualified(workspace) ||
            workspace.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("Área de trabalho inválida para a montagem.");
        for (var dir = new DirectoryInfo(workspace); dir != null; dir = dir.Parent)
            RequirePlainPath(dir.FullName);
        string path = Path.Combine(workspace, ".winforge");
        RequirePlainPath(path);
        var lease = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            using var reader = new StreamReader(lease, leaveOpen: true);
            if (lease.Length != 32 || !Paths.Equals(reader.ReadToEnd(), id))
                throw new InvalidDataException("A identificação da sessão não corresponde à pasta.");
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    internal static void ValidateMount(string workspace, string mount)
    {
        string name = Path.GetFileName(mount);
        if (!Paths.Equals(Path.GetDirectoryName(mount), workspace) ||
            !name.StartsWith("mount-", StringComparison.OrdinalIgnoreCase) ||
            name.Length is not (14 or 38) || !name[6..].All(char.IsAsciiHexDigit))
            throw new InvalidDataException("O caminho de montagem não pertence à sessão. " + mount);
        RequirePlainPath(mount);
    }

    internal static void Validate(string workspace, MountRecord record)
    {
        static bool Canonical(string? path) => !string.IsNullOrWhiteSpace(path) &&
            Path.IsPathFullyQualified(path) && Paths.Equals(path, Path.GetFullPath(path));

        if (record.Index <= 0 || !Canonical(record.Mount) || !Canonical(record.Image) ||
            !MediaEngine.IsInside(workspace, record.Image) ||
            Path.GetExtension(record.Image).ToLowerInvariant() is not (".wim" or ".esd"))
            throw new InvalidDataException("Caminho de imagem, pasta ou índice inválido no diário de montagem.");
        ValidateMount(workspace, record.Mount);
        string relative = Path.GetRelativePath(workspace, record.Image);
        if (relative.StartsWith("mount-", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A imagem não pode estar em uma pasta de montagem.");
        string current = workspace;
        foreach (string part in relative.Split(Path.DirectorySeparatorChar))
        {
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.EndsWith('.') || part.EndsWith(' '))
                throw new InvalidDataException("Nome inválido no caminho da imagem.");
            current = Path.Combine(current, part);
            RequirePlainPath(current);
        }
    }

    internal static void EnsureUnloaded(string workspace)
    {
        if (Directory.EnumerateFileSystemEntries(workspace, ".hive-*.lock").Any())
            throw new IOException("Uma hive ainda aguarda liberação. A montagem e o diário foram preservados.");
    }

    private static async Task PersistAsync(string path, MountRecord record, CancellationToken ct)
    {
        // A troca de nome ocorre no mesmo volume e somente após a gravação integral em disco.
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, record, cancellationToken: ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: false);
        }
        finally { File.Delete(temporary); }
    }

    private static async Task<MountRecord> ReadAsync(string workspace, string path, CancellationToken ct)
    {
        if (!Paths.Equals(Path.GetFileName(path), JournalName) &&
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path)[4..], "N", out _))
            throw new InvalidDataException("Nome inválido para um diário legado. " + path);
        RequirePlainPath(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 4096, true);
        if (stream.Length is 0 or > 524288) throw new InvalidDataException("Tamanho inválido do diário. " + path);
        MountRecord record;
        try
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                document.RootElement.EnumerateObject().Any(property => !fields.Add(property.Name)))
                throw new InvalidDataException("Diário de montagem ambíguo. " + path);
            record = document.RootElement.Deserialize<MountRecord>()
                ?? throw new InvalidDataException("Diário de montagem vazio. " + path);
        }
        catch (JsonException e) { throw new InvalidDataException("Diário de montagem corrompido. " + path, e); }
        Validate(workspace, record);
        return record;
    }

    internal async Task MountAsync(MountRecord record, bool commit, Func<string, CancellationToken, Task> work, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string workspace = Path.GetDirectoryName(record.Mount) ?? throw new InvalidDataException("Caminho de montagem inválido.");
        using var lease = Acquire(workspace);
        Validate(workspace, record);
        EnsureUnloaded(workspace);
        if (HasPending(workspace) || Directory.EnumerateFileSystemEntries(workspace, "mount-*").Any())
            throw new IOException("Recupere a montagem anterior antes de iniciar uma nova.");
        string path = Path.Combine(workspace, JournalName);
        MediaEngine.CreateExclusiveDirectory(record.Mount);
        try { await PersistAsync(path, record, ct).ConfigureAwait(false); }
        catch (Exception primary)
        {
            try { MediaEngine.DeleteEmptyDirectory(record.Mount); }
            catch (Exception e) { throw new AggregateException("Não foi possível reservar a montagem.", primary, e); }
            throw;
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            // O DISM materializa subpastas sob demanda. A inspeção não pode editar a origem.
            string[] mountFlags = commit ? ["/Optimize", "/CheckIntegrity"] : ["/Optimize", "/ReadOnly", "/CheckIntegrity"];
            await run($"Montar {Path.GetFileName(record.Image)} • {record.Index}", ct, ["/Mount-Image",
                "/ImageFile:" + record.Image, "/Index:" + record.Index, "/MountDir:" + record.Mount, .. mountFlags])
                .ConfigureAwait(false);
            await cleanup.RequireReadyAsync(workspace, record, ct).ConfigureAwait(false);
            await work(record.Mount, ct).ConfigureAwait(false);
            await cleanup.RequireReadyAsync(workspace, record, ct).ConfigureAwait(false);
            string[] args = commit ? ["/Commit", "/CheckIntegrity"] : ["/Discard"];
            await run(commit ? "Salvar e desmontar" : "Desmontar sem salvar", ct,
                ["/Unmount-Image", "/MountDir:" + record.Mount, ..args]).ConfigureAwait(false);
            await cleanup.ConfirmAbsentAsync(record).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            log($"Falha em {record.Mount} • {failure.Message}");
            if (Failure.HasUnconfirmedProcess(failure)) throw;
            try
            {
                // Uma falha em /Mount-Image também pode deixar uma montagem registrada.
                await cleanup.RecoverOneAsync(workspace, record, CancellationToken.None).ConfigureAwait(false);
                await ForgetAsync(workspace, path, record).ConfigureAwait(false);
            }
            catch (Exception release)
            {
                log($"Recuperação pendente • {release.Message}");
                throw new AggregateException($"Falha na operação e na liberação de {record.Mount}.", failure, release);
            }
            throw;
        }
        await ForgetAsync(workspace, path, record).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    // A remoção é sempre não recursiva. Uma montagem cancelada pode deixar a árvore
    // parcialmente projetada mesmo quando o DISM já não reconhece a montagem.
    private async Task ForgetAsync(string workspace, string path, MountRecord record)
    {
        try
        {
            await Failure.RetrySharingAsync(() =>
            {
                EnsureUnloaded(workspace);
                Validate(workspace, record);
                MediaEngine.DeleteEmptyDirectory(record.Mount);
            }).ConfigureAwait(false);
        }
        catch (IOException error) when (error.HResult == unchecked((int)0x80070091))
        {
            await IsolateResidueAsync(workspace, path, record).ConfigureAwait(false);
        }

        await Failure.RetrySharingAsync(() =>
        {
            EnsureUnloaded(workspace);
            Validate(workspace, record);
            if (Path.Exists(record.Mount))
                throw new IOException("A pasta de montagem reapareceu durante a liberação. Diário preservado.");
            File.Delete(path);
        }).ConfigureAwait(false);
    }

    private async Task IsolateResidueAsync(string workspace, string journal, MountRecord record)
    {
        // O chamador ainda possui o bloqueio exclusivo de .winforge. A primeira
        // consulta já confirmou a ausência do alvo. Exigir uma segunda leitura
        // após as tentativas de remover a pasta vazia, inclusive no cancelamento.
        log("Pasta não vazia após a liberação. Conferindo novamente a sessão com o DISM.");
        await cleanup.RequireWorkspaceIdleAsync(workspace, CancellationToken.None).ConfigureAwait(false);
        EnsureUnloaded(workspace);
        if (await ReadAsync(workspace, journal, CancellationToken.None).ConfigureAwait(false) != record)
            throw new InvalidDataException("O diário mudou durante a recuperação. A pasta foi preservada.");
        EnsureUnloaded(workspace);
        Validate(workspace, record);
        // Uma pasta irmã com nome que não é GUID fica fora da exclusão do projeto.
        // Mover no mesmo volume preserva o conteúdo, sem abrir arquivos, alterar
        // permissões ou seguir pontos de nova análise deixados pelo WIM.
        string parent = Path.GetDirectoryName(workspace)!;
        RequirePlainPath(parent);
        RequirePlainPath(workspace);
        string isolated = Path.Combine(parent, $"residuos-{Guid.NewGuid():N}");
        try
        {
            Directory.Move(record.Mount, isolated);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Não foi possível isolar a pasta residual. Feche os programas que acessam " +
                $"a pasta e use Limpar agora. O diário foi mantido.\n{record.Mount}", e);
        }
        log($"Resíduos da montagem isolados sem apagar arquivos. Origem • {record.Mount}\nDestino • {isolated}");
    }

    internal async Task RecoverAsync(string workspace, CancellationToken ct, bool allowGlobalCleanup = true)
    {
        ct.ThrowIfCancellationRequested();
        using var lease = Acquire(workspace);
        EnsureUnloaded(workspace);
        // Materializar antes do primeiro await para não reter enumeradores durante o descarte.
        foreach (var path in Journals(workspace).ToArray())
        {
            ct.ThrowIfCancellationRequested();
            var record = await ReadAsync(workspace, path, ct).ConfigureAwait(false);
            await cleanup.RecoverOneAsync(workspace, record, ct, allowGlobalCleanup).ConfigureAwait(false);
            await ForgetAsync(workspace, path, record).ConfigureAwait(false);
        }

        // Uma queda entre a reserva da pasta e a publicação do diário deixa só uma pasta vazia.
        var leftover = Directory.GetDirectories(workspace, "mount-*");
        // Um WIM de trabalho pode estar em uso em outro diretório, inclusive
        // quando o diário original foi removido. Validar antes da limpeza das cópias.
        if (leftover.Length == 0 && !Directory.EnumerateDirectories(workspace, "Original").Any() &&
            !Directory.EnumerateDirectories(workspace, "build-*").Any() &&
            !Directory.EnumerateFiles(workspace, "scan-*.wim").Any()) return;
        foreach (string mount in leftover) ValidateMount(workspace, mount);
        await cleanup.RequireWorkspaceIdleAsync(workspace, ct).ConfigureAwait(false);
        foreach (string mount in leftover)
        {
            ct.ThrowIfCancellationRequested();
            EnsureUnloaded(workspace);
            ValidateMount(workspace, mount);
            try { MediaEngine.DeleteEmptyDirectory(mount); }
            catch (IOException ex) when (ex.HResult == unchecked((int)0x80070091))
            {
                throw new IOException($"Pasta de montagem com arquivos e sem diário válido. " +
                    $"O WinForge preservou a pasta por não conseguir confirmar sua origem.\n{mount}", ex);
            }
        }
    }
}
