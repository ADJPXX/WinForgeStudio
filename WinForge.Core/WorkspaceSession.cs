namespace WinForge.Core;

public sealed record WorkspaceSettings(string? Selected, string[] Known);
public sealed record WorkspaceStatus(WorkspaceSettings Settings, string Path, long FreeBytes, string[] Warnings);

public interface IWorkspaceSession
{
    WorkspaceStatus LoadWorkspace(WorkspaceSettings settings);
    WorkspaceStatus ChooseWorkspace(string? parent);
}

public sealed partial class StudioSession : IWorkspaceSession
{
    private static readonly StringComparer RootNames = StringComparer.OrdinalIgnoreCase;
    private const int MaxRoots = 32;
    private string[] previousRoots = [];
    private string[] knownRoots = [];
    private MediaPathLease? currentRootLease;
    private bool preserveOnFirstScan;
    private readonly HashSet<string> manualOnly = new(RootNames);

    internal StudioSession(IProgress<MediaProgress> progress, RecoveryServices services,
        IReadOnlyList<string> previousRoots, bool fallback = false) : this(progress, services)
    {
        this.previousRoots = previousRoots.Where(p => !RootNames.Equals(p, services.Jobs)).Distinct(RootNames).ToArray();
        preserveOnFirstScan = fallback;
    }

    private static bool Unavailable(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
            or NotSupportedException or System.Security.SecurityException;

    // Preferências do usuário são apenas referências. Não criar um caminho vindo do JSON.
    // A validação física é repetida sob reserva de diretórios para cada uso posterior.
    private static bool ValidReference(string? path)
    {
        const string prefix = "WinForge-Jobs-";
        if (string.IsNullOrWhiteSpace(path) || path.Length is < 4 or > 32760 ||
            !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return false;
        string name = Path.GetFileName(path);
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _) &&
            path[3..].Split('\\').All(MediaPathLease.ValidName) && RootNames.Equals(path, Path.GetFullPath(path));
    }

    public WorkspaceStatus LoadWorkspace(WorkspaceSettings settings) => gate.Run(() =>
    {
        if (lease != null || initialized || Source != null || services != null)
            throw new InvalidOperationException("Só é possível carregar a raiz antes de iniciar a sessão.");
        // Se a leitura das preferências falhar, a UI ainda pode iniciar a pasta padrão.
        preserveOnFirstScan = settings.Selected != null;
        MediaEngine.RequireAdmin();
        var warnings = new List<string>();
        if (settings.Known == null || settings.Known.Length > MaxRoots)
            throw new InvalidDataException("Lista de pastas de trabalho inválida.");
        var known = settings.Known.Where(ValidReference).Distinct(RootNames).ToList();
        if (known.Count != settings.Known.Length)
            warnings.Add("Há referências inválidas ou repetidas nas pastas anteriores. Confira as preferências.");
        string selected = WorkspaceStorage.DefaultRoot;
        if (settings.Selected != null)
        {
            try
            {
                if (!ValidReference(settings.Selected)) throw new InvalidDataException("Identificador inválido.");
                if (!known.Contains(settings.Selected, RootNames))
                {
                    if (known.Count == MaxRoots) throw new InvalidDataException("O limite de pastas conhecidas foi atingido.");
                    known.Add(settings.Selected);
                }
                using var check = WorkspaceStorage.Open(settings.Selected, requireSpace: false);
                selected = settings.Selected;
            }
            catch (Exception error) when (Unavailable(error))
            {
                warnings.Add("Pasta escolhida indisponível. Os novos trabalhos usarão a pasta padrão. " +
                    $"As sessões anteriores permanecerão intactas até você usar Limpar agora. {error.Message}");
            }
        }
        long free = WorkspaceStorage.FreeBytes(selected);
        knownRoots = known.ToArray();
        root = selected;
        preserveOnFirstScan = settings.Selected != null && RootNames.Equals(root, WorkspaceStorage.DefaultRoot);
        previousRoots = known.Append(WorkspaceStorage.DefaultRoot).Where(p => !RootNames.Equals(p, root)).ToArray();
        warnings.AddRange(PreviousWarnings());
        return new WorkspaceStatus(new(settings.Selected, knownRoots.ToArray()), root, free, warnings.ToArray());
    });

    // A preferência só passa a controlar o próximo processo. Uma imagem aberta, seu diário
    // e as reservas da sessão corrente continuam na mesma raiz até o descarte.
    public WorkspaceStatus ChooseWorkspace(string? parent) => gate.Run(() =>
    {
        MediaEngine.RequireAdmin();
        string next = WorkspaceStorage.DefaultRoot;
        if (parent != null)
        {
            WorkspaceStorage.ValidateParent(parent);
            string canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
            var existing = knownRoots.FirstOrDefault(p => RootNames.Equals(Path.GetDirectoryName(p), canonical));
            if (Source != null)
                WorkspaceStorage.CheckSeparation(existing ?? Path.Combine(canonical, "WinForge-Jobs-" + Guid.Empty.ToString("N")), Source.Original);
            if (existing == null)
            {
                if (knownRoots.Length >= MaxRoots)
                    throw new IOException($"Limite de {MaxRoots} pastas de trabalho atingido. Escolha uma pasta já cadastrada.");
                next = WorkspaceStorage.Create(canonical);
                knownRoots = [.. knownRoots, next];
            }
            else next = existing;
            if (Source != null) WorkspaceStorage.CheckSeparation(next, Source.Original);
            using var check = WorkspaceStorage.Open(next, requireSpace: true);
        }
        return new WorkspaceStatus(new(parent == null ? null : next, knownRoots.ToArray()), next,
            WorkspaceStorage.FreeBytes(next), []);
    });

    private MediaPathLease OpenRoot(string path, bool requireSpace = false) =>
        services != null ? MediaPathLease.Folder(path) : WorkspaceStorage.Open(path, requireSpace);

    private static FileStream LockRoot(string path)
    {
        string file = Path.Combine(path, ".exclusive");
        MediaEngine.ValidateMediaPath(file);
        var stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            MediaPathLease.VerifyHandle(stream.SafeFileHandle, file);
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    private void ReserveCurrent(string jobs)
    {
        if (lease != null) return;
        if (services != null || RootNames.Equals(jobs, WorkspaceStorage.DefaultRoot))
        {
            using var created = MediaPathLease.Folder(jobs, create: true);
        }
        var held = OpenRoot(jobs);
        try
        {
            lease = LockRoot(jobs);
            currentRootLease = held;
        }
        catch { held.Dispose(); throw; }
    }

    private static bool MissingDefault(string path, Exception error) =>
        RootNames.Equals(path, WorkspaceStorage.DefaultRoot) &&
        error is DirectoryNotFoundException or FileNotFoundException && !Directory.Exists(path);

    private IEnumerable<string> PreviousWarnings()
    {
        foreach (string path in previousRoots)
        {
            string? message = null;
            try
            {
                using var check = OpenRoot(path);
                string lockPath = Path.Combine(path, ".exclusive");
                using var occupied = File.Exists(lockPath) ? LockRoot(path) : null;
                int projects = Directory.EnumerateDirectories(path).Count(OwnedWorkspace);
                int residues = IsolatedFolders(path).Count();
                if (projects != 0 || residues != 0)
                    message = $"Pasta anterior • {path} • sessões {projects} • resíduos {residues}. Use Limpar agora para recuperar sessões ou Resíduos para revisar cópias isoladas.";
            }
            catch (Exception error) when (MissingDefault(path, error))
            {
                // No primeiro uso portátil, a pasta padrão pode nunca ter sido criada.
                System.Diagnostics.Trace.TraceInformation("Pasta padrão ainda ausente em {0}.", path);
            }
            catch (Exception error) when (Unavailable(error))
            {
                message = $"Pasta anterior preservada • {path} • {error.Message}";
            }
            if (message != null) yield return message;
        }
    }

    private void ReportPrevious()
    {
        foreach (var message in PreviousWarnings()) Report(message);
    }

    private async Task RecoverPreviousAsync(CancellationToken ct)
    {
        var failed = new List<Exception>();
        foreach (string path in previousRoots)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var check = OpenRoot(path);
                using var exclusive = LockRoot(path);
                foreach (string folder in Directory.EnumerateDirectories(path))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!OwnedWorkspace(folder)) continue;
                    Report("Recuperação manual da sessão anterior • " + folder);
                    await CleanAsync(folder, ct: ct, previous: path).ConfigureAwait(false);
                }
                if (IsolatedFolders(path).Any()) Recovery.LastCheck = MountCheck.Isolated;
            }
            catch (Exception error) when (MissingDefault(path, error))
            {
                Report("A pasta padrão ainda não foi criada. " + path);
            }
            catch (Exception error) when (error is not OperationCanceledException && !Failure.HasUnconfirmedProcess(error))
            {
                Report($"Raiz anterior preservada • {path} • {error.Message}");
                failed.Add(error);
            }
        }
        if (failed.Count != 0)
        {
            Recovery.LastCheck = MountCheck.Pending;
            throw new AggregateException("Há sessões anteriores sem confirmação. Confira a pasta de trabalho e o log.", failed);
        }
    }
}
