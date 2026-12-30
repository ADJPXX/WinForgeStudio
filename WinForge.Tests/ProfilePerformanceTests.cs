using System.Security.Cryptography;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class ProfilePerformanceTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("WinForge-Profile-");

    public void Dispose() => root.Delete(true);

    [Fact]
    public async Task PreviewUsesMetadataOnlyButBuildChecksBytesEvenWhenLengthIsUnchanged()
    {
        var file = await CreateInstallerAsync();
        var profile = new StudioProfile { Apps = [file] };
        using (var locked = File.Open(file.Source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var preview = profile.PreviewApps(default);
            Assert.Empty(preview.Warnings);
            Assert.Equal(file.Sha256, Assert.Single(preview.Apps).Sha256);
            locked.WriteByte(0x21);
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => profile.ResolveAppsAsync(default));
        File.Delete(file.Source);
        var absent = profile.PreviewApps(default);
        Assert.Empty(absent.Apps);
        Assert.Contains(file.Source, Assert.Single(absent.Warnings));
    }

    [Fact]
    public async Task PreviewRechecksTheFileOnNextLoadAndKeepsPerReferenceValidation()
    {
        var local = await CreateInstallerAsync();
        var profile = new StudioProfile
        {
            Apps = [local, local with { Sha256 = "inválido" }, local with { Arguments = "/quiet", Sha256 = new string('B', 64) }]
        };
        var preview = profile.PreviewApps(default);
        Assert.Single(preview.Warnings);
        Assert.Equal(new[] { "/S", "/quiet" }, preview.Apps.Select(app => app.Arguments));
        Assert.Equal(new string('B', 64), preview.Apps[1].Sha256);
        await File.WriteAllBytesAsync(local.Source, []);
        Assert.Empty(profile.PreviewApps(default).Apps);
        Assert.ThrowsAny<OperationCanceledException>(() => new StudioProfile().PreviewApps(new CancellationToken(true)));
    }

    [Fact]
    public void OperationKeepsConfirmedDiskAndIndependentCopiesOfProfileCollections()
    {
        var edition = new ProfileEdition("Windows 11 Pro", "x64", "10.0.26100.1");
        var original = new StudioProfile
        {
            Image = new(edition, [edition], null),
            Setup = new() { Partition = true, DiskNumber = "0", ConfirmErase = "APAGAR 0", Password = "exemplo-privado" },
            Tweaks = new() { ["ui-minimal-start-pins"] = 0 }, StartPins = ["store"],
            Components = [new("Feature", "NetFx3", true)],
            Apps = [new("winget:7zip.7zip", "", "/S")], FirstSignInApps = ["appx-whatsapp"]
        };
        var frozen = original.CaptureOperation();
        original.Setup.DiskNumber = "2";
        original.Setup.Password = "";
        original.Image.Retained[0] = edition with { Name = "Home" };
        original.StartPins[0] = "calculator";
        original.FirstSignInApps.Clear();
        original.Components.Clear();
        original.Apps.Clear();
        original.Tweaks.Clear();
        Assert.Equal("0", frozen.Setup.DiskNumber);
        Assert.Equal("APAGAR 0", frozen.Setup.ConfirmErase);
        Assert.Equal("exemplo-privado", frozen.Setup.Password);
        Assert.Equal(edition, Assert.Single(frozen.Image!.Retained));
        Assert.Equal("store", Assert.Single(frozen.StartPins!));
        Assert.Single(frozen.FirstSignInApps);
        Assert.Single(frozen.Apps);
        Assert.Single(frozen.Components);
        string exported = frozen.Save();
        Assert.DoesNotContain("APAGAR", exported);
        Assert.DoesNotContain("exemplo-privado", exported);
    }

    private async Task<AppReference> CreateInstallerAsync()
    {
        var path = Path.Combine(root.FullName, "exemplo.exe");
        byte[] data = "Arquivo de teste inerte A"u8.ToArray();
        await File.WriteAllBytesAsync(path, data);
        return new(path, Convert.ToHexString(SHA256.HashData(data)), "/S");
    }

    [Fact]
    public async Task RepeatedPathReusesInspectionOnlyWithinOneCallAndKeepsQueueOrderAndFlags()
    {
        var local = await CreateInstallerAsync();
        var catalog = Provision.Catalog.First();
        var profile = new StudioProfile
        {
            Apps =
            [
                local, new(catalog.Source, catalog.Sha256, catalog.Arguments),
                local with { Sha256 = local.Sha256.ToLowerInvariant(), Arguments = "/quiet" }
            ]
        };
        var loaded = StudioProfile.Load(profile.Save());
        var import = await loaded.MatchAppsAsync(default);
        Assert.Empty(import.Warnings);
        var build = await loaded.ResolveAppsAsync(default);
        foreach (var apps in new[] { import.Apps, build })
        {
            Assert.Equal(profile.Apps.Select(a => a.Source), apps.Select(a => a.Source));
            Assert.Equal(profile.Apps.Select(a => a.Arguments), apps.Select(a => a.Arguments));
            Assert.Equal(local.Sha256, apps[2].Sha256);
            // A ficha local nasce durante a leitura e é compartilhada pelas cópias com argumentos próprios.
            Assert.Same(apps[0].Help, apps[2].Help);
        }
        Assert.NotSame(import.Apps[0].Help, build[0].Help);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HashOfEveryReferenceIsCheckedEvenForTheSamePath(bool invalidFirst)
    {
        var local = await CreateInstallerAsync();
        var invalid = local with { Sha256 = new string('0', 64), Arguments = "/wrong" };
        var profile = new StudioProfile { Apps = invalidFirst ? [invalid, local] : [local, invalid] };
        var import = await profile.MatchAppsAsync(default);
        Assert.Equal(local.Arguments, Assert.Single(import.Apps).Arguments);
        Assert.Contains("SHA-256", Assert.Single(import.Warnings));
        await Assert.ThrowsAsync<InvalidDataException>(() => profile.ResolveAppsAsync(default));
    }

    [Fact]
    public async Task LaterResolutionRejectsChangedFileEvenWithIdenticalSizeAndTimestamp()
    {
        var local = await CreateInstallerAsync();
        var profile = new StudioProfile { Apps = [local, local] };
        var modified = File.GetLastWriteTimeUtc(local.Source);
        Assert.Empty((await profile.MatchAppsAsync(default)).Warnings);
        await File.WriteAllBytesAsync(local.Source, "Arquivo de teste inerte B"u8.ToArray());
        File.SetLastWriteTimeUtc(local.Source, modified);
        await Assert.ThrowsAsync<InvalidDataException>(() => profile.ResolveAppsAsync(default));
        var import = await profile.MatchAppsAsync(default);
        Assert.Empty(import.Apps);
        Assert.Equal(2, import.Warnings.Length);
        Assert.All(import.Warnings, warning => Assert.Contains("SHA-256", warning));
    }

    [Fact]
    public async Task StagingStillRejectsChangesAfterResolution()
    {
        var local = await CreateInstallerAsync();
        var profile = new StudioProfile { Apps = [local, local] };
        var apps = await profile.ResolveAppsAsync(default);
        await File.WriteAllBytesAsync(local.Source, "Arquivo de teste inerte B"u8.ToArray());
        var media = Path.Combine(root.FullName, "DVD");
        Directory.CreateDirectory(Path.Combine(media, "sources"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Provision.WriteAsync(
            media, new(), "x64", apps, [], new Progress<string>(), default));
        Assert.Empty(Directory.EnumerateFiles(media, "WinForge.json", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(media, "autounattend.xml")));
    }

    [Fact]
    public async Task CancellationIsRespectedBeforeFileAccessEvenAfterSuccessfulInspection()
    {
        var local = await CreateInstallerAsync();
        var profile = new StudioProfile { Apps = [local, local] };
        await profile.ResolveAppsAsync(default);
        using var locked = File.Open(local.Source, FileMode.Open, FileAccess.Read, FileShare.None);
        var cancelled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => profile.MatchAppsAsync(cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => profile.ResolveAppsAsync(cancelled));
    }

    [Fact]
    public async Task DirectResolutionRejectsIncompleteQueuesWithoutDereferencingNulls()
    {
        var local = await CreateInstallerAsync();
        List<AppReference>[] invalid =
        [
            null!, [null!], [local with { Source = " " }], [local with { Sha256 = null! }],
            [local with { Arguments = null! }], Enumerable.Repeat(local, 251).ToList()
        ];
        foreach (var apps in invalid)
        {
            var profile = new StudioProfile { Apps = apps };
            await Assert.ThrowsAsync<InvalidDataException>(() => profile.MatchAppsAsync(default));
            await Assert.ThrowsAsync<InvalidDataException>(() => profile.ResolveAppsAsync(default));
        }
    }

    [Fact]
    public async Task EmptyAndMissingInstallersAreReportedOnlyDuringImport()
    {
        var local = await CreateInstallerAsync();
        await File.WriteAllBytesAsync(local.Source, []);
        var profile = new StudioProfile { Apps = [local] };
        Assert.Contains("vazio", Assert.Single((await profile.MatchAppsAsync(default)).Warnings));
        await Assert.ThrowsAsync<InvalidDataException>(() => profile.ResolveAppsAsync(default));
        File.Delete(local.Source);
        Assert.Contains("ausente", Assert.Single((await profile.MatchAppsAsync(default)).Warnings));
        await Assert.ThrowsAsync<ArgumentException>(() => profile.ResolveAppsAsync(default));
    }
}
