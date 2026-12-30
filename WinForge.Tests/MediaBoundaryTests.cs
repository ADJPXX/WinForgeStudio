using System.Diagnostics;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class MediaBoundaryTests : IDisposable
{
    private const long GiB = 1L << 30;
    private readonly DirectoryInfo lab = Directory.CreateTempSubdirectory("WinForge-Caminhos-");
    private string PathInLab(params string[] parts) => Path.Combine(lab.FullName, Path.Combine(parts));

    private string Link()
    {
        lab.CreateSubdirectory("target");
        // Uma junção local entre duas pastas do laboratório não requer modo de desenvolvedor.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = lab.FullName,
            Arguments = "/d /c mklink /J junction target"
        };
        using var process = Process.Start(start)!;
        Assert.True(process.WaitForExit(10000));
        Assert.Equal(0, process.ExitCode);
        return PathInLab("junction");
    }

    [Fact]
    public async Task ProvisioningRejectsAnAncestorJunctionBeforeWritingTheAnswerFile()
    {
        var link = Link();
        string media = PathInLab("target", "media");
        Directory.CreateDirectory(Path.Combine(media, "sources"));
        await Assert.ThrowsAsync<IOException>(() => Provision.WriteAsync(Path.Combine(link, "media"),
            new() { AcceptEula = true }, "x64", [], [], new Progress<string>(), default));
        Assert.False(File.Exists(Path.Combine(media, "autounattend.xml")));
    }

    [Fact]
    public async Task ExportsRefuseJunctionBeforeCreatingTemporaryFiles()
    {
        string link = Link();
        var profile = new StudioProfile();
        await Assert.ThrowsAsync<IOException>(() => profile.SaveAsync(Path.Combine(link, "perfil.json")));
        await Assert.ThrowsAsync<IOException>(() => UserFiles.ExportLogAsync(Path.Combine(link, "teste.log"), ["teste"], default));
        await Assert.ThrowsAsync<IOException>(() => UserFiles.SaveInventoryScriptAsync(Path.Combine(link, "lista.ps1"), default));
        Assert.Empty(Directory.EnumerateFileSystemEntries(PathInLab("target")));
    }

    [Theory]
    [InlineData(".iso")]
    [InlineData(".esd")]
    [InlineData(".wim")]
    public void NewOutputCannotBeRedirectedAfterPreflight(string extension)
    {
        string destination = PathInLab("junction", "outra", "saída" + extension);
        Assert.Equal(destination, MediaEngine.ValidateDestination(destination));
        Assert.False(Directory.Exists(PathInLab("junction")));
        string link = Link();
        Directory.CreateDirectory(PathInLab("target", "outra"));
        string original = PathInLab("target", "outra", "temporário" + extension);
        string temp = Path.Combine(link, "outra", Path.GetFileName(original));
        File.WriteAllText(original, "preservar");
        Assert.Throws<IOException>(() => MediaEngine.ValidateDestination(destination));
        Assert.Throws<IOException>(() => MediaEngine.PublishFile(temp, destination));
        Assert.Throws<IOException>(() => MediaEngine.DeleteTemporaryFile(temp));
        Assert.Equal("preservar", File.ReadAllText(original));
        Assert.False(File.Exists(PathInLab("target", "outra", Path.GetFileName(destination))));
    }

    [Fact]
    public async Task DriverFeatureAndPackageChecksStopAtAJunctionWithoutStartingDism()
    {
        string link = Link();
        Directory.CreateDirectory(PathInLab("target", "sub"));
        string folder = Path.Combine(link, "sub");
        string mount = lab.CreateSubdirectory("mount").FullName;
        foreach (var name in new[] { "driver.inf", "pacote.cab", "pacote.msu", "entrada.wim" })
            File.WriteAllText(PathInLab("target", "sub", name), "origem");
        Assert.Throws<IOException>(() => MediaEngine.MeasureDrivers(folder, mount, default));
        Assert.Throws<IOException>(() => MediaEngine.MeasureFeatures(folder, mount, default));
        foreach (var ext in new[] { ".cab", ".msu" })
            Assert.Throws<IOException>(() => MediaEngine.PackagePath(Path.Combine(folder, "pacote" + ext), mount));
        await Assert.ThrowsAsync<IOException>(() => new MediaEngine().ReadExternalImageAsync(
            Path.Combine(folder, "entrada.wim"), default));
        string outside = Path.Combine(lab.Parent!.FullName, Guid.NewGuid().ToString("N"));
        Assert.Throws<IOException>(() => MediaEngine.MeasureFeatures(lab.FullName, outside, default));
        Assert.Throws<IOException>(() => MediaEngine.MeasureDrivers(lab.FullName, outside, default));
    }

    [Fact]
    public async Task ExtractionPreservesEmptyFoldersAndDetectsAnAncestorLink()
    {
        string source = lab.CreateSubdirectory("origem").FullName;
        Directory.CreateDirectory(Path.Combine(source, "vazia", "interna"));
        string target = lab.CreateSubdirectory("cópia").FullName;
        var engine = new MediaEngine();
        await engine.CopyMediaAsync(source, target, default);
        Assert.True(Directory.Exists(Path.Combine(target, "vazia", "interna")));
        string link = Link();
        Directory.CreateDirectory(Path.Combine(link, "entrada"));
        await Assert.ThrowsAsync<IOException>(() => engine.CopyMediaAsync(Path.Combine(link, "entrada"), target, default));
    }

    [Fact]
    public void ChecksApplyToNormalFilesAndDoNotCountDirectoryBytesAgainstFat32FileLimit()
    {
        string mount = lab.CreateSubdirectory("mount").FullName;
        string drivers = lab.CreateSubdirectory("drivers").FullName;
        File.WriteAllBytes(Path.Combine(drivers, "placa.INF"), [1, 2]);
        File.WriteAllBytes(Path.Combine(drivers, "placa.sys"), [3, 4, 5]);
        Assert.Equal((1, 5L), MediaEngine.MeasureDrivers(drivers, mount, default));
        Assert.Equal(5L, MediaEngine.MeasureFeatures(drivers, mount, default));
        string update = PathInLab("pacote.msu");
        File.WriteAllBytes(update, []);
        Assert.Throws<InvalidDataException>(() => MediaEngine.PackagePath(update, mount));
        File.WriteAllBytes(update, [1]);
        Assert.Equal(update, MediaEngine.PackagePath(update, mount));
        Assert.Throws<ArgumentException>(() => MediaEngine.PackagePath(update + ":dados.cab", mount));
        Assert.Throws<IOException>(() => MediaPathLease.CheckEntry(update, FileAttributes.Offline));
        Assert.Throws<IOException>(() => MediaPathLease.CheckEntry(update, (FileAttributes)0x400000));
        MediaEngine.EnsureSpace("D", "FAT32", 8 * GiB, 7 * GiB, uint.MaxValue);
        Assert.Contains("FAT32", Assert.Throws<IOException>(() =>
            MediaEngine.EnsureSpace("D", "FAT32", 8 * GiB, 7 * GiB, 4 * GiB)).Message);
        MediaEngine.EnsureSpace("D", "exFAT", 8 * GiB, 7 * GiB, 4 * GiB);
        Assert.Throws<IOException>(() => MediaEngine.EnsureSpace("D", "NTFS", 6 * GiB, 7 * GiB, 4 * GiB));
    }

    [Fact]
    public void WorkspaceAndOutputMayCoexistOnOneVolume()
    {
        var separate = MediaEngine.BuildSpace(false, true, true, 5 * GiB, GiB, 0, 2 * GiB, GiB);
        var shared = MediaEngine.BuildSpace(true, true, true, 5 * GiB, GiB, 0, 2 * GiB, GiB);
        Assert.Equal(8 * GiB + 64 * 1024 * 1024, separate.File);
        Assert.Equal(14 * GiB, separate.Workspace);
        Assert.Equal(13 * GiB + separate.Destination, shared.Workspace);
        Assert.Equal(0L, shared.Destination);
        Assert.Equal((0L, 6 * GiB, 5 * GiB),
            MediaEngine.BuildSpace(false, false, false, 5 * GiB, 0, 0, 0, 0));
        Assert.Throws<OverflowException>(() => MediaEngine.BuildSpace(true, true, true, long.MaxValue, 1, 0, 2, 3));
    }

    [Fact]
    public void PhysicalPathHandlesBlockDirectoryReplacementAndAreReleased()
    {
        var parent = lab.CreateSubdirectory("pasta");
        string file = Path.Combine(parent.FullName, "teste.wim");
        string moved = PathInLab("movida");
        using (MediaPathLease.Parent(file))
            Assert.ThrowsAny<IOException>(() => Directory.Move(parent.FullName, moved));
        Directory.Move(parent.FullName, moved);
        Assert.True(Directory.Exists(moved));
    }

    [Fact]
    public void LongUnicodeNamesRemainUsableAndPublishingNeverOverwrites()
    {
        string dir = PathInLab(new string('a', 100), new string('b', 100), new string('c', 95));
        Directory.CreateDirectory(dir);
        string temp = Path.Combine(dir, "temporário.wim");
        string output = Path.Combine(dir, "Edição de instalação.wim");
        File.WriteAllText(temp, "primeira");
        MediaEngine.PublishFile(temp, output);
        File.WriteAllText(temp, "segunda");
        Assert.Throws<IOException>(() => MediaEngine.PublishFile(temp, output));
        Assert.Equal("primeira", File.ReadAllText(output));
        Assert.Equal("segunda", File.ReadAllText(temp));
    }

    public void Dispose()
    {
        string link = PathInLab("junction");
        if (Directory.Exists(link)) Directory.Delete(link, recursive: false);
        lab.Delete(recursive: true);
    }
}
