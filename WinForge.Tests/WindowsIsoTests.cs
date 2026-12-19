using System.Buffers.Binary;
using System.Security.Cryptography;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class WindowsIsoTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("WinForge ISO ");
    private string Media => Path.Combine(folder.FullName, "DVD");
    private string Output => Path.Combine(folder.FullName, "teste.iso");
    private string Bios => Path.Combine(Media, @"boot\etfsboot.com");
    private string Efi => Path.Combine(Media, @"efi\microsoft\boot\efisys.bin");

    public WindowsIsoTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Bios)!);
        Directory.CreateDirectory(Path.GetDirectoryName(Efi)!);
        Directory.CreateDirectory(Path.Combine(Media, "sources"));
        File.WriteAllBytes(Bios, RandomNumberGenerator.GetBytes(4096));
        File.WriteAllBytes(Efi, RandomNumberGenerator.GetBytes(1474560));
        File.WriteAllText(Path.Combine(Media, @"sources\boot.wim"), "boot");
        File.WriteAllText(Path.Combine(Media, @"sources\install.wim"), "instalação de exemplo");
    }

    [Fact]
    public void NativeIsoHasDualBootCatalogMatchingContentsAndHash()
    {
        var changes = new List<int>();
        var hash = WindowsIso.Write(Media, Bios, Efi, Output, changes.Add, default);
        Assert.Equal(100, changes.Last());
        byte[] data = File.ReadAllBytes(Output);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(data)), hash);
        Assert.True(data.AsSpan().IndexOf("NSR02"u8) >= 0);
        Assert.True(data.AsSpan().IndexOf("instalação de exemplo"u8) >= 0);
        int catalog = BitConverter.ToInt32(data, 17 * 2048 + 71) * 2048;
        MediaEngine.ValidateBootCatalog(new MemoryStream(data));
        using var iso = new MemoryStream(data);
        MediaEngine.VerifyBootImages(iso, Bios, Efi, default);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            MediaEngine.VerifyBootImages(iso, Bios, Efi, new CancellationToken(true)));
        foreach (var (offset, path) in new[] { (32, Bios), (96, Efi) })
        {
            var entry = data.AsSpan(catalog + offset, 32);
            byte[] original = File.ReadAllBytes(path);
            int sector = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
            Assert.Equal(original.Length, BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]) * 512);
            Assert.True(data.AsSpan(sector * 2048, original.Length).SequenceEqual(original));
            ushort sectors = BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], 1);
            Assert.Throws<InvalidDataException>(() => MediaEngine.VerifyBootImages(iso, Bios, Efi, default));
            BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], sectors);
            int last = sector * 2048 + original.Length - 1;
            data[last] ^= 0x80;
            Assert.Throws<InvalidDataException>(() => MediaEngine.VerifyBootImages(iso, Bios, Efi, default));
            data[last] ^= 0x80;
        }
    }

    private sealed class Observer(Action<MediaProgress> handle) : IProgress<MediaProgress>
    {
        public void Report(MediaProgress value) => handle(value);
    }

    [Fact]
    public void NativeIsoIncludesFilesBeyondTheLegacyWindowsPathLimit()
    {
        string nested = Path.Combine(Media, "sources", new string('a', 85), new string('b', 85), new string('c', 60));
        Directory.CreateDirectory(nested);
        string payload = Path.Combine(nested, "conteúdo de instalação.bin");
        Assert.True(payload.Length > 260);
        var marker = RandomNumberGenerator.GetBytes(512);
        File.WriteAllBytes(payload, marker);
        string extraBoot = Path.Combine(nested, "efisys_noprompt.bin");
        File.Copy(Efi, extraBoot);
        var progress = new List<int>();
        WindowsIso.Write(Media, Bios, extraBoot, Output, progress.Add, default);
        Assert.Equal(100, progress.Last());
        var data = File.ReadAllBytes(Output);
        MediaEngine.ValidateBootCatalog(new MemoryStream(data));
        Assert.True(data.AsSpan().IndexOf(marker) >= 0);
    }

    [Fact]
    public async Task IntegratedWriterPublishesOnlyVerifiedIsoAndUsesNoPromptWhenRequested()
    {
        var noPrompt = Path.Combine(Path.GetDirectoryName(Efi)!, "efisys_noprompt.bin");
        byte[] alternative = RandomNumberGenerator.GetBytes(1474560);
        File.WriteAllBytes(noPrompt, alternative);
        var entries = new List<MediaProgress>();
        var engine = new MediaEngine(new Observer(entries.Add));
        string hash = await engine.MasterAsync(Media, Output, true, default);
        byte[] data = File.ReadAllBytes(Output);
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(data)));
        int catalog = BitConverter.ToInt32(data, 17 * 2048 + 71) * 2048;
        int block = BitConverter.ToInt32(data, catalog + 104);
        Assert.True(data.AsSpan(block * 2048, alternative.Length).SequenceEqual(alternative));
        Assert.DoesNotContain(entries, e => e.Message.Contains("Oscdimg", StringComparison.OrdinalIgnoreCase));
        await Assert.ThrowsAsync<IOException>(() => engine.MasterAsync(Media, Output, false, default));
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Output))));
    }

    [Fact]
    public async Task EmptyInstallImageIsRejectedBeforeStartingTheIsoWriter()
    {
        File.WriteAllBytes(Path.Combine(Media, "sources", "install.wim"), []);
        var entries = new List<MediaProgress>();
        var engine = new MediaEngine(new Observer(entries.Add));
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.MasterAsync(Media, Output, false, default));
        Assert.Empty(entries);
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public async Task AlternateDataStreamCannotBeUsedAsIsoDestination()
    {
        File.WriteAllText(Output, "preservar");
        var engine = new MediaEngine();
        await Assert.ThrowsAsync<ArgumentException>(() => engine.MasterAsync(Media, Output + ":hidden.iso", false, default));
        Assert.Equal("preservar", File.ReadAllText(Output));
    }

    [Fact]
    public async Task CancelledWriteReleasesStreamsAndDoesNotPublishPartialMedia()
    {
        using var cancel = new CancellationTokenSource();
        var engine = new MediaEngine(new Observer(value =>
        {
            if (value.Stage == "Gerar ISO" && value.Percent.HasValue) cancel.Cancel();
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.MasterAsync(Media, Output, false, cancel.Token));
        Assert.Empty(Directory.GetFiles(folder.FullName));
        using var exclusive = File.Open(Efi, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Theory]
    [InlineData(@"C:\Job\Original\sources\install.wim", true)]
    [InlineData(@"C:\Job\Original\sources\install.esd", false)]
    [InlineData(@"C:\Job2\Original\sources\install.wim", false)]
    [InlineData(@"C:\Origem\install.wim", false)]
    public void OnlyPrivateExtractedWimCanBeInspectedInPlace(string path, bool expected)
    {
        var source = new ImageSource("Windows.iso", path, @"C:\Job\Original", [], []);
        Assert.Equal(expected, StudioSession.CanInspectInPlace(source, @"C:\Job"));
        Assert.False(StudioSession.CanInspectInPlace(source with { Media = null }, @"C:\Job"));
    }

    public void Dispose() => folder.Delete(true);
}
