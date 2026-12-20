using System.Text.Json;

namespace WinForge.UI;

public interface IRecoveryPreferences
{
    bool Load();
    Task SaveAsync(bool enabled);
}

/// <summary>Preferência deste usuário do WinForge. Não acompanha o perfil de instalação.</summary>
public sealed class RecoveryPreferences : IRecoveryPreferences
{
    private const int MaxBytes = 16 * 1024;
    private readonly string? folder;

    public RecoveryPreferences() { }
    internal RecoveryPreferences(string folder) => this.folder = folder;

    public bool Load() => Read(PreferencesPath()) ?? false;

    public Task SaveAsync(bool enabled) => Task.Run(() =>
    {
        string path = PreferencesPath();
        // Não substituir um arquivo ilegível, corrompido ou de formato desconhecido.
        bool? previous = Read(path);
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        ValidateDirectories(directory);
        string temp = Path.Combine(directory, $".preferences-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(stream, new { AutomaticRecovery = enabled });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: previous.HasValue);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temp);
        }
    });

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

    private static bool? Read(string path)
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
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("AutomaticRecovery", out var value) ||
                value.ValueKind is not (JsonValueKind.False or JsonValueKind.True))
                throw new InvalidDataException(message);
            return value.GetBoolean();
        }
        catch (JsonException ex) { throw new InvalidDataException(message, ex); }
    }
}
