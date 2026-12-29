using System.Security.Cryptography;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class UdfVerifierTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("WinForge UDF ");
    private string Media => Path.Combine(folder.FullName, "Mídia de instalação");

    private byte[] Add(string relative, int size = 4097)
    {
        var path = Path.Combine(Media, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var payload = RandomNumberGenerator.GetBytes(size);
        File.WriteAllBytes(path, payload);
        return payload;
    }

    // Mídia descartável gerada pelo mesmo IMAPI da aplicação, sem montar a ISO.
    private async Task<byte[]> WriteAsync()
    {
        const string bios = @"boot\etfsboot.com", efi = @"efi\microsoft\boot\efisys.bin";
        Add(bios, 4096);
        Add(efi, 1474560);
        var output = Path.Combine(folder.FullName, "teste.iso");
        var progress = new List<int>();
        await WindowsIso.WriteAsync(Media, Path.Combine(Media, bios), Path.Combine(Media, efi), output, new(), progress.Add, default);
        return await File.ReadAllBytesAsync(output);
    }

    [Theory]
    [InlineData("install.wim")]
    [InlineData("install.esd")]
    [InlineData("install2.swm")]
    public async Task VerifiesActualContentsAndEverySplitPart(string last)
    {
        var boot = Add(@"sources\boot.wim");
        if (last.EndsWith(".swm", StringComparison.Ordinal)) Add(@"sources\install.swm");
        var payload = Add(Path.Combine("sources", last), 1024 * 1024 + 47);
        var data = await WriteAsync();
        using var iso = new MemoryStream(data, writable: false);
        var messages = new List<string>();
        UdfVerifier.Verify(iso, Media, messages.Add, default);
        Assert.Contains(messages, m => m.Contains(last) && m.Contains(Convert.ToHexString(SHA256.HashData(payload))));
        if (last == "install2.swm") Assert.Contains(messages, m => m.Contains("install.swm"));

        foreach (var (name, bytes) in new[] { ("boot.wim", boot), (last, payload) })
        {
            int start = data.AsSpan().IndexOf(bytes);
            Assert.True(start >= 0);
            int index = start + bytes.Length - 1;
            data[index] ^= 1;
            var ex = Assert.Throws<InvalidDataException>(() => UdfVerifier.Verify(iso, Media, messages.Add, default));
            Assert.Contains(name, ex.Message);
            Assert.Contains("SHA-256", ex.Message);
            data[index] ^= 1;
        }
        if (last == "install2.swm")
        {
            File.Delete(Path.Combine(Media, "sources", last));
            Assert.Throws<InvalidDataException>(() => UdfVerifier.Verify(iso, Media, messages.Add, default));
        }
    }

    [Fact]
    public async Task ChecksBootFilesByPathAcrossDirectoryBlocks()
    {
        Add(@"sources\boot.wim", 16);
        Add(@"sources\install.wim", 33);
        for (int i = 0; i < 50; i++) Add($@"sources\Conteúdo adicional {i}.txt", 1);
        string[] critical = ["bootmgr", "bootmgr.efi", @"boot\BCD", @"efi\boot\BOOTX64.EFI", @"efi\microsoft\boot\BCD"];
        foreach (var path in critical) Add(path);
        var data = await WriteAsync();
        using var iso = new MemoryStream(data, writable: false);
        var messages = new List<string>();
        UdfVerifier.Verify(iso, Media, messages.Add, default);
        foreach (var path in critical)
        {
            var file = Path.Combine(Media, path);
            var payload = File.ReadAllBytes(file);
            Add(path, payload.Length);
            var ex = Assert.Throws<InvalidDataException>(() => UdfVerifier.Verify(iso, Media, messages.Add, default));
            Assert.Contains(path, ex.Message, StringComparison.OrdinalIgnoreCase);
            File.WriteAllBytes(file, payload);
        }
        Add(@"efi\boot\bootia32.efi");
        Assert.Throws<InvalidDataException>(() => UdfVerifier.Verify(iso, Media, messages.Add, default));
    }

    [Fact]
    public async Task RejectsTruncationAndBadAnchorAndLeavesCallerStreamOpenOnCancellation()
    {
        Add(@"sources\boot.wim");
        var install = Add(@"sources\install.wim");
        var data = await WriteAsync();
        using var iso = new MemoryStream(data);
        var messages = new List<string>();
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => UdfVerifier.Verify(iso, Media, _ => cancel.Cancel(), cancel.Token));
        Assert.True(iso.CanRead && iso.CanSeek);
        using (var exclusive = File.Open(Path.Combine(Media, @"sources\boot.wim"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.True(exclusive.CanWrite);
        const int checksum = 256 * 2048 + 4;
        data[checksum] ^= 1;
        Assert.Throws<InvalidDataException>(() => UdfVerifier.Verify(iso, Media, messages.Add, default));
        data[checksum] ^= 1;
        iso.SetLength(data.Length - 1);
        Assert.Throws<InvalidDataException>(() => UdfVerifier.Verify(iso, Media, messages.Add, default));
        // O IMAPI pode repetir âncoras no fim da ISO. Corte dentro de uma
        // extensão de dados, preservando o alinhamento em setores inteiros.
        int start = data.AsSpan().IndexOf(install);
        Assert.True(start >= 0);
        iso.SetLength((start / 2048 + 1) * 2048);
        Assert.Throws<InvalidDataException>(() => UdfVerifier.Verify(iso, Media, messages.Add, default));
    }

    public void Dispose() => folder.Delete(true);
}
