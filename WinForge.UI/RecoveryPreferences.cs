using System.Text.Json;
using WinForge.Core;

namespace WinForge.UI;

public interface IRecoveryPreferences
{
    bool Load();
    StudioPreferences LoadSettings();
    Task SaveAsync(bool enabled);
    Task<WorkspaceSettings> SaveWorkspaceAsync(WorkspaceSettings settings);
}

public sealed record StudioPreferences(bool AutomaticRecovery, WorkspaceSettings Workspace);

/// <summary>Preferência deste usuário do WinForge. Não acompanha o perfil de instalação.</summary>
public sealed class RecoveryPreferences : IRecoveryPreferences
{
    private const int MaxBytes = 128 * 1024;
    private static readonly object Writers = new();
    private readonly string? folder;

    public RecoveryPreferences() { }
    internal RecoveryPreferences(string folder) => this.folder = folder;

    private static StudioPreferences Defaults => new(false, new(null, []));
    public bool Load() => LoadSettings().AutomaticRecovery;
    public StudioPreferences LoadSettings() => Read(PreferencesPath()) ?? Defaults;

    public Task SaveAsync(bool enabled) =>
        UpdateAsync(old => old with { AutomaticRecovery = enabled });

    public async Task<WorkspaceSettings> SaveWorkspaceAsync(WorkspaceSettings settings)
    {
        var requested = Validate(settings, "A lista de pastas de trabalho é inválida.");
        var saved = await UpdateAsync(old =>
        {
            // Uma segunda escolha antes de reiniciar ainda precisa lembrar da primeira raiz.
            var known = old.Workspace.Known.Union(requested.Known, StringComparer.OrdinalIgnoreCase).ToArray();
            return old with
            {
                Workspace = Validate(new(requested.Selected, known),
                    "O limite de 32 pastas de trabalho foi atingido. Escolha uma pasta conhecida ou restaure o padrão.")
            };
        }).ConfigureAwait(false);
        return saved.Workspace;
    }

    private Task<StudioPreferences> UpdateAsync(Func<StudioPreferences, StudioPreferences> update) =>
        Task.Run(() =>
        {
            lock (Writers) return Write(update);
        });

    private StudioPreferences Write(Func<StudioPreferences, StudioPreferences> update)
    {
        string path = PreferencesPath();
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        ValidateDirectories(directory);
        // Outra instância não pode sobrescrever a escolha entre a leitura e a publicação.
        using var writer = new FileStream(Path.Combine(directory, ".preferences.lock"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        var previous = Read(path);
        var next = update(previous ?? Defaults);
        string temp = Path.Combine(directory, $".preferences-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                if (next.Workspace.Known.Length == 0) JsonSerializer.Serialize(stream, new { next.AutomaticRecovery });
                else JsonSerializer.Serialize(stream, next);
                if (stream.Length > MaxBytes) throw new InvalidDataException("A lista de pastas excede o tamanho seguro das preferências.");
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: previous != null);
            created = false;
            return next;
        }
        finally
        {
            if (created) File.Delete(temp);
        }
    }

    private string PreferencesPath()
    {
        string? directory = folder;
        if (directory == null)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (local.Length == 0) throw new IOException("A pasta de dados locais do usuário está indisponível.");
            directory = Path.Combine(local, "WinForge");
        }
        directory = Path.GetFullPath(directory);
        ValidateDirectories(directory);
        return Path.Combine(directory, "preferences.json");
    }

    private static void ValidateDirectories(string directory)
    {
        for (DirectoryInfo? current = new(directory); current != null; current = current.Parent)
        {
            if (Attributes(current.FullName) is not FileAttributes flags) continue;
            if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException("A pasta das preferências não pode ser um arquivo ou um link.");
        }
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static WorkspaceSettings Validate(WorkspaceSettings settings, string message)
    {
        // A camada de mídia reconfere volume, caminho físico, identidade e permissões.
        static bool Local(string? path) => !string.IsNullOrWhiteSpace(path) && path.Length > 3 &&
            char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' && !path.Any(char.IsControl);
        if (settings.Known is not { Length: <= 32 } || settings.Known.Any(path => !Local(path)) ||
            settings.Known.Distinct(StringComparer.OrdinalIgnoreCase).Count() != settings.Known.Length ||
            (settings.Selected != null && !settings.Known.Contains(settings.Selected, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException(message);
        return new(settings.Selected, [.. settings.Known]);
    }

    private static StudioPreferences? Read(string path)
    {
        if (Attributes(path) is not FileAttributes flags) return null;
        if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("O arquivo de preferências não pode ser uma pasta ou um link.");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        string message = $"Preferências inválidas. Confira o arquivo {path}.";
        if (stream.Length > MaxBytes) throw new InvalidDataException(message);
        try
        {
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("AutomaticRecovery", out var value) ||
                value.ValueKind is not (JsonValueKind.False or JsonValueKind.True))
                throw new InvalidDataException(message);
            int count = root.EnumerateObject().Count();
            if (count == 1) return new(value.GetBoolean(), new(null, []));
            if (count != 2 || !root.TryGetProperty("Workspace", out var workspace) ||
                workspace.ValueKind != JsonValueKind.Object || workspace.EnumerateObject().Count() != 2 ||
                !workspace.TryGetProperty("Selected", out var selected) ||
                selected.ValueKind is not (JsonValueKind.String or JsonValueKind.Null) ||
                !workspace.TryGetProperty("Known", out var known) || known.ValueKind != JsonValueKind.Array ||
                known.GetArrayLength() > 32 || known.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
                throw new InvalidDataException(message);
            var settings = new WorkspaceSettings(selected.GetString(), known.EnumerateArray().Select(s => s.GetString()!).ToArray());
            return new(value.GetBoolean(), Validate(settings, message));
        }
        catch (JsonException ex) { throw new InvalidDataException(message, ex); }
    }
}
