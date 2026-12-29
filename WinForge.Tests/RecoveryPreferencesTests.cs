using System.Text.Json;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class RecoveryPreferencesTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("WinForgePreferences-");
    private string PathToFile => Path.Combine(temp.FullName, "preferences.json");
    public void Dispose() => temp.Delete(true);

    [Fact]
    public void MissingFileDefaultsToOffWithoutCreatingAnything()
    {
        var folder = Path.Combine(temp.FullName, "WinForge");
        Assert.False(new RecoveryPreferences(folder).Load());
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task ChoiceSurvivesRestartAndOnlyChangesItsOwnFile()
    {
        var profile = Path.Combine(temp.FullName, "WinForge.json");
        File.WriteAllText(profile, "{}");
        await new RecoveryPreferences(temp.FullName).SaveAsync(true);
        var next = new RecoveryPreferences(temp.FullName);
        Assert.True(next.Load());
        using var json = JsonDocument.Parse(File.ReadAllBytes(PathToFile));
        Assert.True(json.RootElement.GetProperty("AutomaticRecovery").GetBoolean());
        await next.SaveAsync(false);
        Assert.False(new RecoveryPreferences(temp.FullName).Load());
        Assert.Equal("{}", File.ReadAllText(profile));
        Assert.Equal(2, temp.GetFileSystemInfos().Length);
    }

    [Fact]
    public async Task CreatesMissingSettingsDirectoryOnFirstSave()
    {
        var folder = Path.Combine(temp.FullName, "WinForge");
        await new RecoveryPreferences(folder).SaveAsync(true);
        Assert.True(new RecoveryPreferences(folder).Load());
    }

    [Fact]
    public async Task FolderChoiceAndRecoverySurviveLegacyUpgradeConcurrentWritesAndRestore()
    {
        var first = Path.Combine(temp.FullName, "SSD 1", "WinForge-Jobs-" + Guid.NewGuid().ToString("N"));
        var second = Path.Combine(temp.FullName, "Instalação", "WinForge-Jobs-" + Guid.NewGuid().ToString("N"));
        var writer = new RecoveryPreferences(temp.FullName);
        var other = new RecoveryPreferences(temp.FullName);
        await File.WriteAllTextAsync(PathToFile, """{"AutomaticRecovery":true}""");
        Assert.Empty(writer.LoadSettings().Workspace.Known);
        await writer.SaveWorkspaceAsync(new(first, [first]));
        Assert.True(other.Load());
        await Task.WhenAll(writer.SaveAsync(false), other.SaveWorkspaceAsync(new(second, [second])));
        var saved = new RecoveryPreferences(temp.FullName).LoadSettings();
        Assert.False(saved.AutomaticRecovery);
        Assert.Equal(second, saved.Workspace.Selected);
        Assert.Equal(new[] { first, second }, saved.Workspace.Known);
        await other.SaveWorkspaceAsync(new(null, []));
        await writer.SaveAsync(true);
        var restored = other.LoadSettings();
        Assert.True(restored.AutomaticRecovery);
        Assert.Null(restored.Workspace.Selected);
        Assert.Equal(saved.Workspace.Known, restored.Workspace.Known);
        Assert.Single(temp.GetFileSystemInfos());
    }

    [Fact]
    public async Task TooManyRootsNeverDiscardARecordedLocation()
    {
        var preferences = new RecoveryPreferences(temp.FullName);
        var paths = Enumerable.Range(0, 33).Select(_ =>
            Path.Combine(temp.FullName, "WinForge-Jobs-" + Guid.NewGuid().ToString("N"))).ToArray();
        await preferences.SaveWorkspaceAsync(new(paths[0], paths[..32]));
        var previous = File.ReadAllBytes(PathToFile);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            preferences.SaveWorkspaceAsync(new(paths[32], [paths[32]])));
        Assert.Equal(previous, File.ReadAllBytes(PathToFile));
        Assert.Single(temp.GetFileSystemInfos());
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{")]
    [InlineData("""{"AutomaticRecovery":"true"}""")]
    [InlineData("""{"AutomaticRecovery":true,"AutomaticRecovery":false}""")]
    [InlineData("""{"AutomaticRecovery":true,"Version":2}""")]
    [InlineData("""{"AutomaticRecovery":true,"Workspace":{"Selected":"D:\\Job","Known":[]}}""")]
    [InlineData("""{"AutomaticRecovery":true,"Workspace":{"Selected":null,"Known":["\\\\share\\Job"]}}""")]
    [InlineData("""{"AutomaticRecovery":true,"Workspace":{"Selected":null,"Known":["E:\\abc","e:\\ABC"]}}""")]
    [InlineData("""{"AutomaticRecovery":true,"Workspace":{"Selected":null,"Known":[],"Known":[]}}""")]
    public async Task InvalidSettingsAreNeverEnabledOrOverwritten(string content)
    {
        File.WriteAllText(PathToFile, content);
        var preferences = new RecoveryPreferences(temp.FullName);
        Assert.Throws<InvalidDataException>(() => preferences.Load());
        await Assert.ThrowsAsync<InvalidDataException>(() => preferences.SaveAsync(true));
        Assert.Equal(content, File.ReadAllText(PathToFile));
        Assert.Single(temp.GetFileSystemInfos());
    }

    [Fact]
    public async Task LockedDestinationPreservesPreviousChoiceAndCleansTemporaryFile()
    {
        var preferences = new RecoveryPreferences(temp.FullName);
        await preferences.SaveAsync(false);
        // A leitura permanece permitida, mas a renomeação deve falhar enquanto este handle existir.
        using (File.Open(PathToFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Record.ExceptionAsync(() => preferences.SaveAsync(true));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        Assert.False(preferences.Load());
        Assert.Single(temp.GetFileSystemInfos());
        await preferences.SaveAsync(true);
        Assert.True(preferences.Load());
    }

    [Fact]
    public async Task ExistingDirectoryCannotBeTreatedAsMissingSettings()
    {
        Directory.CreateDirectory(PathToFile);
        var preferences = new RecoveryPreferences(temp.FullName);
        Assert.Throws<IOException>(() => preferences.Load());
        await Assert.ThrowsAsync<IOException>(() => preferences.SaveAsync(true));
        Assert.True(Directory.Exists(PathToFile));
    }
}
