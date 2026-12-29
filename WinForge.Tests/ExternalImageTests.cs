using System.Security.Cryptography;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class ExternalImageTests : IDisposable
{
    private readonly DirectoryInfo lab = Directory.CreateTempSubdirectory("WinForge-Imagem-");
    private static readonly Edition Pro = new(4, "Pro", "10.0.26100.1", "x64", 1024);
    private static readonly Edition Home = new(2, "Home", "10.0.26100.1", "x64", 768);
    private readonly MediaEngine engine = new();

    private ImageSource Open(string extension)
    {
        string path = Path.Combine(lab.FullName, "edição" + extension);
        File.WriteAllText(path, "original");
        return new ImageSource(path, path, null, [Pro, Home], [])
        {
            SourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
        };
    }

    [Theory]
    [InlineData(".wim")]
    [InlineData(".esd")]
    public async Task SameLengthAndTimestampDoNotAuthorizeReplacement(string extension)
    {
        var source = Open(extension);
        var before = new FileInfo(source.Install);
        long bytes = before.Length;
        DateTime modified = before.LastWriteTimeUtc;
        File.WriteAllText(source.Install, "alterado");
        File.SetLastWriteTimeUtc(source.Install, modified);
        Assert.Equal(bytes, new FileInfo(source.Install).Length);
        Assert.Equal(modified, File.GetLastWriteTimeUtc(source.Install));

        using var locked = MediaEngine.OpenExternalImage(source.Install);
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.VerifyExternalImageAsync(
            source, locked, (_, _) => throw new InvalidOperationException("Não consultar uma origem trocada."), default));
    }

    [Fact]
    public async Task AHashAloneCannotReplaceEditionIdentity()
    {
        var source = Open(".wim");
        foreach (var changed in new[] { Pro with { Index = 5 }, Pro with { Name = "Education" },
                     Pro with { Architecture = "arm64" }, Pro with { Version = "10.0.26100.2" }, Pro with { SizeBytes = 10 } })
        {
            using var locked = MediaEngine.OpenExternalImage(source.Install);
            await Assert.ThrowsAsync<InvalidDataException>(() => engine.VerifyExternalImageAsync(source, locked,
                (_, _) => Task.FromResult<IReadOnlyList<Edition>>([changed, Home]), default));
        }
    }

    [Fact]
    public async Task UnchangedImageStaysReadLockedAndSupportsCancellation()
    {
        var source = Open(".esd");
        using (var locked = MediaEngine.OpenExternalImage(source.Install))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.VerifyExternalImageAsync(
                source, locked, (_, _) => throw new InvalidOperationException(), new CancellationToken(true)));
            await engine.VerifyExternalImageAsync(source, locked, (path, _) =>
            {
                Assert.Equal(source.Install, path);
                Assert.Throws<IOException>(() => File.WriteAllText(path, "alterado"));
                return Task.FromResult(source.Editions);
            }, default);
            Assert.Throws<IOException>(() => File.Delete(source.Install));
        }
        using var writable = File.OpenWrite(source.Install);
        Assert.True(writable.CanWrite);
    }

    [Fact]
    public void ExportRenumbersInSelectionOrderAndChecksNameBuildAndArchitecture()
    {
        Edition[] expected = [Pro, Home];
        var first = Pro with { Index = 1 };
        MediaEngine.VerifyExportedEditions(expected, [first, Home]);
        foreach (var item in new[] { Home with { Index = 1 }, first with { Version = "10.0.26200" },
                     first with { Architecture = "arm64" }, Pro })
            Assert.Throws<InvalidDataException>(() => MediaEngine.VerifyExportedEditions(expected, [item, Home]));
        Assert.Throws<InvalidDataException>(() => MediaEngine.VerifyExportedEditions(expected, [first]));
    }

    public void Dispose() => lab.Delete(recursive: true);
}
