using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class WindowsIsoTests : IDisposable
{
    private readonly Xunit.Abstractions.ITestOutputHelper log;
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("WinForge ISO ");
    private string Media => Path.Combine(folder.FullName, "DVD");
    private string Output => Path.Combine(folder.FullName, "teste.iso");
    private string Bios => Path.Combine(Media, @"boot\etfsboot.com");
    private string Efi => Path.Combine(Media, @"efi\microsoft\boot\efisys.bin");

    public WindowsIsoTests(Xunit.Abstractions.ITestOutputHelper log)
    {
        this.log = log;
        Directory.CreateDirectory(Path.GetDirectoryName(Bios)!);
        Directory.CreateDirectory(Path.GetDirectoryName(Efi)!);
        Directory.CreateDirectory(Path.Combine(Media, "sources"));
        File.WriteAllBytes(Bios, RandomNumberGenerator.GetBytes(4096));
        File.WriteAllBytes(Efi, RandomNumberGenerator.GetBytes(1474560));
        File.WriteAllText(Path.Combine(Media, @"sources\boot.wim"), "boot");
        File.WriteAllText(Path.Combine(Media, @"sources\install.wim"), "instalação de exemplo");
    }

    [Fact]
    public async Task NativeIsoHasDualBootCatalogMatchingContentsAndHash()
    {
        var changes = new List<int>();
        var notices = new List<string>();
        var telemetry = new IsoTelemetry();
        long previous = 0;
        var hash = await WindowsIso.WriteAsync(Media, Bios, Efi, Output, new(), percent =>
        {
            Assert.True(telemetry.WrittenBytes > previous);
            Assert.Equal(percent, (int)(100 * telemetry.WrittenBytes / telemetry.ExpectedBytes));
            previous = telemetry.WrittenBytes;
            changes.Add(percent);
        }, default, notices.Add, telemetry);
        Assert.Equal(100, changes.Last());
        Assert.Equal(new FileInfo(Output).Length, telemetry.ExpectedBytes);
        Assert.Equal(telemetry.ExpectedBytes, telemetry.WrittenBytes);
        Assert.Equal(notices.Any(s => s.Contains("0xC0AAB138")), telemetry.StashRetry);
        foreach (string phase in new[] { "AddTree", "CreateResultImage", "Stream", "SHA-256" })
            Assert.True(telemetry.PhasesMs[phase] > 0, phase);
        VerifyCatalog(await File.ReadAllBytesAsync(Output), hash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StashRetryIsCountedOnlyWhenSecondAttemptStarts(bool cancelDuringBackoff)
    {
        using var cancel = new CancellationTokenSource();
        var telemetry = new IsoTelemetry();
        var notices = new List<string>();
        // Só o HRESULT é simulado no início de AddTree. Abertura do COM, descarte
        // da pasta de trabalho e eventual segunda gravação usam o IMAPI2 real.
        telemetry.Notify = line =>
        {
            if (!telemetry.StashRetry && line.StartsWith("IMAPI2 • AddTree", StringComparison.Ordinal))
                throw new COMException("Falha de teste no arquivo de trabalho.", unchecked((int)0xC0AAB138));
        };
        var progress = new List<int>();
        var write = WindowsIso.WriteAsync(Media, Bios, Efi, Output, new(), progress.Add, cancel.Token, notice =>
        {
            notices.Add(notice);
            if (cancelDuringBackoff) cancel.Cancel();
        }, telemetry);
        if (cancelDuringBackoff)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
            Assert.False(telemetry.StashRetry);
            Assert.False(File.Exists(Output));
        }
        else
        {
            var digest = await write;
            Assert.True(telemetry.StashRetry);
            VerifyCatalog(await File.ReadAllBytesAsync(Output), digest);
        }
        Assert.Contains("0xC0AAB138", Assert.Single(notices));
        Assert.Empty(folder.EnumerateDirectories("imapi-*"));
    }

    [Fact]
    public async Task CancelBetweenComCallsReleasesStashAndDoesNotBeginStreaming()
    {
        using var cancel = new CancellationTokenSource();
        var telemetry = new IsoTelemetry
        {
            Notify = line =>
            {
                if (line.Contains("CreateResultImage", StringComparison.Ordinal)) cancel.Cancel();
            }
        };
        var progress = new List<int>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WindowsIso.WriteAsync(
            Media, Bios, Efi, Output, new(), progress.Add, cancel.Token, telemetry: telemetry));
        Assert.Contains("AddTree", telemetry.PhasesMs.Keys);
        Assert.DoesNotContain("CreateResultImage", telemetry.PhasesMs.Keys);
        Assert.Empty(progress);
        Assert.False(File.Exists(Output));
        Assert.Empty(folder.EnumerateDirectories("imapi-*"));
        using var exclusive = File.Open(Bios, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private void VerifyCatalog(byte[] data, string hash)
    {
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
            BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], 0);
            Assert.Throws<InvalidDataException>(() => MediaEngine.VerifyBootImages(iso, Bios, Efi, default));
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
    public async Task StreamsUnalignedInstallAcrossBoundariesAndChecksBothDigests()
    {
        // O modo grande atravessa 4 GiB sem alocar buffers proporcionais à imagem.
        const long GiB = 1L << 30;
        bool large = Environment.GetEnvironmentVariable("WINFORGE_TEST_LARGE_ISO") == "1";
        long stride = large ? GiB : 1024 * 1024;
        long size = 8 * stride + 100003;
        if (large && new DriveInfo(folder.Root.FullName).AvailableFreeSpace < 30 * GiB)
            throw new IOException("O ensaio de 8 GiB exige 30 GiB livres na unidade temporária.");
        var install = Path.Combine(Media, @"sources\install.wim");
        string inputHash;
        using (var data = File.Open(install, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            data.SetLength(size);
            for (long offset = 0; offset <= 8 * stride; offset += stride)
            {
                data.Position = Math.Max(0, offset - 32768);
                data.Write(RandomNumberGenerator.GetBytes(65536));
            }
            data.Position = size - 1;
            data.WriteByte(0xA5);
            data.Position = 0;
            inputHash = Convert.ToHexString(await SHA256.HashDataAsync(data));
        }
        var events = new List<MediaProgress>();
        var engine = new MediaEngine(new Observer(events.Add));
        var telemetry = new IsoTelemetry();
        var digest = await engine.MasterAsync(Media, Output, false, new(IsoWriter.Imapi2), default, telemetry);
        Assert.Contains(events, e => e.Message.Contains("install.wim") && e.Message.Contains(inputHash));
        Assert.Equal(IsoWriter.Imapi2, telemetry.Writer);
        Assert.True(telemetry.PhasesMs["UdfVerifier"] > 0);
        using var iso = File.OpenRead(Output);
        Assert.True(iso.Length > size);
        Assert.Equal(iso.Length, telemetry.WrittenBytes);
        Assert.Equal(digest, Convert.ToHexString(await SHA256.HashDataAsync(iso)));
        log.WriteLine($"IMAPI2 UDF 1.02 | install.wim={size} | ISO={iso.Length} | SHA-256={digest}");
    }

    [Fact]
    public async Task NativeIsoIncludesFilesBeyondTheLegacyWindowsPathLimit()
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
        await WindowsIso.WriteAsync(Media, Bios, extraBoot, Output, new(), progress.Add, default);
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
    public async Task ConcurrentWritersUseIndependentStashesOutsideTheImage()
    {
        var paths = new[] { Output, Path.Combine(folder.FullName, "concurrent.iso") };
        var hashes = await Task.WhenAll(paths.Select(path => Task.Run(() =>
            new MediaEngine().MasterAsync(Media, path, false, new(IsoWriter.Imapi2), default))));
        for (int i = 0; i < paths.Length; i++)
        {
            using var input = File.OpenRead(paths[i]);
            Assert.Equal(hashes[i], Convert.ToHexString(SHA256.HashData(input)));
        }
        Assert.Empty(Directory.GetDirectories(folder.FullName, "imapi-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ExplicitImapiWritesCustomLabelAndVerifiesEachInstallSegment()
    {
        string sources = Path.Combine(Media, "sources");
        File.Move(Path.Combine(sources, "install.wim"), Path.Combine(sources, "install.swm"));
        File.WriteAllBytes(Path.Combine(sources, "install2.swm"), RandomNumberGenerator.GetBytes(4096));
        string loader = Path.Combine(Media, @"efi\boot\bootx64.efi");
        Directory.CreateDirectory(Path.GetDirectoryName(loader)!);
        File.WriteAllText(loader, "simulação sem assinatura");
        var entries = new List<MediaProgress>();
        var engine = new MediaEngine(new Observer(entries.Add));
        var options = new IsoOptions(IsoWriter.Imapi2, "WIN11.TEST_1");
        string hash = await engine.MasterAsync(Media, Output, false, options, default);
        byte[] data = File.ReadAllBytes(Output);
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(data)));
        Assert.True(data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(options.Label)) >= 0 ||
                    data.AsSpan().IndexOf(Encoding.BigEndianUnicode.GetBytes(options.Label)) >= 0);
        Assert.Contains(entries, e => e.Stage == "Gerar ISO" && e.Message.Contains("IMAPI2") && e.Message.Contains(options.Label));
        Assert.Contains(entries, e => e.Stage == "Verificar ISO" && e.Message.Contains("install.swm"));
        Assert.Contains(entries, e => e.Stage == "Verificar ISO" && e.Message.Contains("install2.swm"));
        Assert.Contains(entries, e => e.Stage == "Aviso" && e.Message.Contains("assinatura") && e.Message.Contains("bootx64.efi"));
        foreach (string file in new[] { Bios, Efi })
        {
            string digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            Assert.Contains(entries, e => e.Stage == "Inicialização" && e.Message.Contains("mídia") &&
                                          e.Message.Contains(file) && e.Message.Contains(digest));
        }
    }

    [Theory]
    [InlineData(true, 0L)]
    [InlineData(false, 513L)]
    [InlineData(true, 65536L * 512)]
    public async Task UnsupportedBootImageLengthsFailBeforeWriting(bool legacy, long length)
    {
        using (var file = File.OpenWrite(legacy ? Bios : Efi)) file.SetLength(length);
        var entries = new List<MediaProgress>();
        var engine = new MediaEngine(new Observer(entries.Add));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => engine.MasterAsync(Media, Output, false, default));
        Assert.Contains(legacy ? "BIOS" : "UEFI", error.Message);
        Assert.Empty(entries);
        Assert.Empty(Directory.GetFiles(folder.FullName));
    }

    [Theory]
    [InlineData("autounattend.xml", false)]
    [InlineData(@"sources\$OEM$\$1\Setup\Apps\001.msi", false)]
    [InlineData(@"sources\$OEM$\$$\Setup\Scripts\WinForge.json", true)]
    public async Task ChangedOrMissingStagedFilesCannotBePublishedEvenWhenTheUdfMatchesTheFolder(string relative, bool missing)
    {
        var source = Path.Combine(folder.FullName, "local.msi");
        await File.WriteAllBytesAsync(source, RandomNumberGenerator.GetBytes(4097));
        var app = await Provision.LocalAsync(source, default);
        var prepared = await Provision.StageMediaAsync(Media, new() { AcceptEula = true }, "x64", [app], [], new Progress<string>(), default);
        Assert.Equal(app.Sha256, Assert.Single(prepared.Installers).Sha256);
        string path = Path.Combine(Media, relative);
        var bytes = await File.ReadAllBytesAsync(path);
        if (missing) File.Delete(path);
        else
        {
            var changed = bytes.ToArray();
            changed[^1] ^= 1;
            await File.WriteAllBytesAsync(path, changed);
        }

        var engine = new MediaEngine();
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            engine.MasterAsync(Media, Output, false, new(IsoWriter.Imapi2), default, prepared: prepared.FileHashes));
        Assert.Contains(relative, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Output));
        Assert.Empty(Directory.GetFiles(folder.FullName, "*.iso"));
        await File.WriteAllBytesAsync(path, bytes);
        var digest = await engine.MasterAsync(Media, Output, false, new(IsoWriter.Imapi2), default, prepared: prepared.FileHashes);
        Assert.Equal(digest, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Output))));
    }

    [Fact]
    public async Task InvalidOptionsAreRejectedBeforeCreatingTheOutputFolder()
    {
        var parent = Path.Combine(folder.FullName, "destino");
        var engine = new MediaEngine();
        await Assert.ThrowsAsync<ArgumentException>(() => engine.MasterAsync(Media, Path.Combine(parent, "win.iso"),
            false, new IsoOptions(IsoWriter.Oscdimg, "inválido"), default));
        Assert.False(Directory.Exists(parent));
    }

    [Fact]
    public async Task ChangedInstallContentsFailUdfVerificationWithoutRetryOrPublication()
    {
        var entries = new List<MediaProgress>();
        var engine = new MediaEngine(new Observer(value =>
        {
            entries.Add(value);
            if (value.Stage != "Inicialização" || value.Percent != 100) return;
            string install = Path.Combine(Media, @"sources\install.wim");
            var content = File.ReadAllBytes(install);
            content[^1] ^= 1;
            File.WriteAllBytes(install, content);
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.MasterAsync(Media, Output, false, default));
        Assert.Contains(entries, e => e.Stage == "Verificar ISO" && e.Message.Contains("install.wim"));
        Assert.DoesNotContain(entries, e => e.Message.Contains("Oscdimg", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(Directory.GetFiles(folder.FullName));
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
