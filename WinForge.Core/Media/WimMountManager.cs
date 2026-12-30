using System.Text.Json;

namespace WinForge.Core;

internal delegate Task<string> MountCommand(string stage, CancellationToken ct, params string[] arguments);
internal sealed record MountRecord(string Image, int Index, string Mount);

/// <summary>
/// Uma montagem por área de trabalho. O bloqueio de .winforge fica fora da árvore montada.
/// O diário sobrevive ao processo, inclusive quando o DISM falha antes de devolver o controle.
/// </summary>
internal sealed class WimMountManager(MountCommand run, Action<string> log, Func<ValueTask>? releaseServers = null)
{
    internal const string JournalName = "active_mounts.json";
    internal const int JournalLimit = 524288;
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

    internal static bool IsMountName(string name) => name.Length is 14 or 38 &&
        name.StartsWith("mount-", StringComparison.OrdinalIgnoreCase) && name[6..].All(char.IsAsciiHexDigit);

    internal static void ValidateMount(string workspace, string mount)
    {
        ValidateMountName(workspace, mount);
        RequirePlainPath(mount);
    }

    private static void ValidateMountName(string workspace, string mount)
    {
        if (!Paths.Equals(Path.GetDirectoryName(mount), workspace) || !IsMountName(Path.GetFileName(mount)))
            throw new InvalidDataException("O caminho de montagem não pertence à sessão. " + mount);
    }

    internal static void Validate(string workspace, MountRecord record)
    {
        string[] parts = ValidateJournalNames(workspace, record);
        RequirePlainPath(record.Mount);
        string current = workspace;
        foreach (string part in parts)
        {
            current = Path.Combine(current, part);
            RequirePlainPath(current);
        }
    }

    // O diagnóstico lê os identificadores, sem abrir os caminhos mencionados pelo diário.
    private static string[] ValidateJournalNames(string workspace, MountRecord record)
    {
        static bool Canonical(string? path) => !string.IsNullOrWhiteSpace(path) &&
            Path.IsPathFullyQualified(path) && Paths.Equals(path, Path.GetFullPath(path));

        if (record.Index <= 0 || !Canonical(record.Mount) || !Canonical(record.Image) ||
            !MediaEngine.IsInside(workspace, record.Image) ||
            Path.GetExtension(record.Image).ToLowerInvariant() is not (".wim" or ".esd"))
            throw new InvalidDataException("Caminho de imagem, pasta ou índice inválido no diário de montagem.");
        ValidateMountName(workspace, record.Mount);
        string relative = Path.GetRelativePath(workspace, record.Image);
        if (relative.StartsWith("mount-", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A imagem não pode estar em uma pasta de montagem.");
        string[] parts = relative.Split(Path.DirectorySeparatorChar);
        foreach (string part in parts)
        {
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.EndsWith('.') || part.EndsWith(' '))
                throw new InvalidDataException("Nome inválido no caminho da imagem.");
        }
        return parts;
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

    private static FileStream OpenJournal(string path)
    {
        if (!Paths.Equals(Path.GetFileName(path), JournalName) &&
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path)[4..], "N", out _))
            throw new InvalidDataException("Nome inválido para um diário legado. " + path);
        RequirePlainPath(path);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 4096, true);
    }

    private static byte[] JournalBuffer(FileStream stream)
    {
        long length = stream.Length;
        if (length is 0 or > JournalLimit) throw new InvalidDataException("Tamanho inválido do diário. " + stream.Name);
        return new byte[length];
    }

    private static MountRecord ParseJournal(string workspace, string path, byte[] data)
    {
        var record = DecodeJournal(path, data);
        Validate(workspace, record);
        return record;
    }

    internal static MountRecord ReadDiagnosticRecord(string workspace, ResidueEntry journal)
    {
        var record = DecodeJournal(journal.Path, journal.ReadBounded(JournalLimit));
        ValidateJournalNames(workspace, record);
        return record;
    }

    private static MountRecord DecodeJournal(string path, byte[] data)
    {
        MountRecord record;
        try
        {
            using var input = new MemoryStream(data, writable: false);
            using var document = JsonDocument.Parse(input);
            var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                document.RootElement.EnumerateObject().Any(property => !fields.Add(property.Name)))
                throw new InvalidDataException("Diário de montagem ambíguo. " + path);
            record = document.RootElement.Deserialize<MountRecord>()
                ?? throw new InvalidDataException("Diário de montagem vazio. " + path);
        }
        catch (JsonException e) { throw new InvalidDataException("Diário de montagem corrompido. " + path, e); }
        return record;
    }

    private static async Task<MountRecord> ReadAsync(string workspace, string path, CancellationToken ct)
    {
        await using var stream = OpenJournal(path);
        var data = JournalBuffer(stream);
        await stream.ReadExactlyAsync(data, ct).ConfigureAwait(false);
        return ParseJournal(workspace, path, data);
    }

    // Cada tentativa de alteração, inclusive após uma espera por compartilhamento,
    // precisa de nova prova de titularidade. O arquivo é pequeno e de tamanho limitado.
    internal static void RequireCurrent(string workspace, string path, MountRecord expected)
    {
        using var stream = OpenJournal(path);
        var data = JournalBuffer(stream);
        stream.ReadExactly(data);
        if (ParseJournal(workspace, path, data) != expected)
            throw new InvalidDataException("O diário mudou durante a operação. A pasta foi preservada.");
        EnsureUnloaded(workspace);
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
        await RunJournalAsync(workspace, path, record, async () =>
        {
            RequireCurrent(workspace, path, record);
            ct.ThrowIfCancellationRequested();
            // O DISM materializa subpastas sob demanda. A inspeção não pode editar a origem.
            string[] mountFlags = commit ? ["/Optimize", "/CheckIntegrity"] : ["/Optimize", "/ReadOnly", "/CheckIntegrity"];
            await run($"Montar {Path.GetFileName(record.Image)} • {record.Index}", ct, ["/Mount-Image",
                "/ImageFile:" + record.Image, "/Index:" + record.Index, "/MountDir:" + record.Mount, .. mountFlags])
                .ConfigureAwait(false);
            await cleanup.RequireReadyAsync(workspace, record, ct).ConfigureAwait(false);
            RequireCurrent(workspace, path, record);
            ct.ThrowIfCancellationRequested();
            await work(record.Mount, ct).ConfigureAwait(false);
            await cleanup.RequireReadyAsync(workspace, record, ct).ConfigureAwait(false);
            string[] args = commit ? ["/Commit", "/CheckIntegrity"] : ["/Discard"];
            RequireCurrent(workspace, path, record);
            ct.ThrowIfCancellationRequested();
            // Após esta fronteira valem os prazos do executor DISM. Interromper a
            // desmontagem pode deixar a imagem indisponível ou o commit incerto.
            await run(commit ? "Salvar e desmontar" : "Desmontar sem salvar", CancellationToken.None,
                ["/Unmount-Image", "/MountDir:" + record.Mount, ..args]).ConfigureAwait(false);
            await cleanup.ConfirmAbsentAsync(record).ConfigureAwait(false);
            log(commit ? "Alterações salvas na cópia de trabalho e desmontagem confirmada."
                       : "Descarte da montagem confirmado.");
        }, recoverOnFailure: true).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    // Tanto o caminho normal quanto a recuperação mantêm o lock da sessão e o
    // diário até que a saída dos auxiliares da montagem tenha sido confirmada.
    private async Task RunJournalAsync(string workspace, string path, MountRecord record,
        Func<Task> operation, bool recoverOnFailure)
    {
        Exception? primary = null;
        bool absent = false;
        try
        {
            await operation().ConfigureAwait(false);
            absent = true;
        }
        catch (Exception failure)
        {
            primary = failure;
            if (!recoverOnFailure) throw;
            log($"Falha em {record.Mount} • {failure.Message}");
            if (Failure.HasUnconfirmedProcess(failure)) throw;
            try
            {
                // Uma falha em /Mount-Image também pode deixar uma montagem registrada.
                await cleanup.RecoverOneAsync(workspace, record, CancellationToken.None,
                    allowGlobalCleanup: false, journal: path).ConfigureAwait(false);
                absent = true;
            }
            catch (Exception release)
            {
                log($"Recuperação pendente • {release.Message}");
                primary = new AggregateException($"Falha na operação e na liberação de {record.Mount}.", failure, release);
                throw primary;
            }
            throw;
        }
        finally
        {
            try
            {
                if (releaseServers != null) await releaseServers().ConfigureAwait(false);
                if (absent) await ForgetAsync(workspace, path, record).ConfigureAwait(false);
            }
            catch (Exception release) when (primary != null)
            {
                log($"Recuperação pendente • {release.Message}");
                throw new AggregateException("A operação falhou e a liberação ficou pendente.", primary, release);
            }
        }
    }

    // A remoção é sempre não recursiva. Uma montagem cancelada pode deixar a árvore
    // parcialmente projetada mesmo quando o DISM já não reconhece a montagem.
    private async Task ForgetAsync(string workspace, string path, MountRecord record)
    {
        try
        {
            await Failure.RetrySharingAsync(() =>
            {
                RequireCurrent(workspace, path, record);
                MediaEngine.DeleteEmptyDirectory(record.Mount);
            }).ConfigureAwait(false);
        }
        catch (IOException error) when (error.HResult == unchecked((int)0x80070091))
        {
            await IsolateResidueAsync(workspace, path, record).ConfigureAwait(false);
        }

        await Failure.RetrySharingAsync(() =>
        {
            RequireCurrent(workspace, path, record);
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
        RequireCurrent(workspace, journal, record);
        // Uma pasta irmã com nome que não é GUID fica fora da exclusão do projeto.
        // Mover no mesmo volume preserva o conteúdo, sem abrir arquivos, alterar
        // permissões ou seguir pontos de nova análise deixados pelo WIM.
        string parent = Path.GetDirectoryName(workspace)!;
        using var ancestors = MediaPathLease.Folder(workspace);
        using var source = TryIdentifyResidue(parent, record.Mount);
        if (source is { Directory: false }) throw new IOException("A pasta de montagem foi substituída.");
        RequireCurrent(workspace, journal, record);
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
        // O registro separado não pode vir de dentro da imagem. Se o processo cair
        // após o movimento, a pasta sem registro fica visível, mas não removível.
        if (source != null)
        {
            try
            {
                using var target = new ResidueEntry(isolated);
                if (!target.Directory || source.Identity != target.Identity)
                    throw new IOException("A identidade da pasta mudou durante o isolamento.");
                new ResidueOrigin(Path.GetFileName(isolated), Path.GetFileName(workspace), Path.GetFileName(record.Mount),
                    DateTimeOffset.UtcNow, source.Identity).Save(isolated);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                log("Não foi possível registrar a procedência do resíduo. Exclusão bloqueada. " + error.Message);
            }
        }
        log($"Resíduos da montagem isolados sem apagar arquivos. Origem • {record.Mount}\nDestino • {isolated}");
    }

    private ResidueEntry? TryIdentifyResidue(string parent, string mount)
    {
        try
        {
            ResidueOrigin.RequireIdentitySupport(parent);
            return new ResidueEntry(mount, moving: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A ausência de uma identidade segura bloqueia o expurgo, não o isolamento.
            log("Isolamento sem prova de identidade física. Exclusão bloqueada. " + error.Message);
            return null;
        }
    }

    internal async Task RecoverAsync(string workspace, CancellationToken ct, bool allowGlobalCleanup = false)
    {
        ct.ThrowIfCancellationRequested();
        using var lease = Acquire(workspace);
        EnsureUnloaded(workspace);
        // Materializar antes do primeiro await para não reter enumeradores durante o descarte.
        foreach (var path in Journals(workspace).ToArray())
        {
            ct.ThrowIfCancellationRequested();
            var record = await ReadAsync(workspace, path, ct).ConfigureAwait(false);
            await RunJournalAsync(workspace, path, record,
                () => cleanup.RecoverOneAsync(workspace, record, ct, allowGlobalCleanup, path),
                recoverOnFailure: false).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        // Uma queda entre a reserva da pasta e a publicação do diário deixa só uma pasta vazia.
        var leftover = Directory.GetDirectories(workspace, "mount-*");
        // Um WIM de trabalho pode estar em uso em outro diretório, inclusive
        // quando o diário original foi removido. Validar antes da limpeza das cópias.
        // A limpeza percorre toda a árvore, inclusive nomes que o WinForge não gerou.
        // Só dispensar a consulta se não houver nada além do marcador.
        if (!Directory.EnumerateFileSystemEntries(workspace).Any(path =>
            !Paths.Equals(Path.GetFileName(path), ".winforge"))) return;
        foreach (string mount in leftover) ValidateMount(workspace, mount);
        await cleanup.RequireWorkspaceIdleAsync(workspace, ct).ConfigureAwait(false);
        foreach (string mount in leftover)
        {
            ct.ThrowIfCancellationRequested();
            EnsureUnloaded(workspace);
            if (HasPending(workspace))
                throw new IOException("Surgiu um diário de montagem. A pasta foi preservada.");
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
