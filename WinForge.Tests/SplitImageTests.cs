using System.Buffers.Binary;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class SplitImageTests
{
    [Fact]
    public void SplitIsAnOptInIsoOnlySetting()
    {
        Assert.False(StudioProfile.Load("""{"Version":2}""").SplitWim);
        Assert.True(StudioProfile.Load(new StudioProfile { SplitWim = true }.Save()).SplitWim);
        MediaEngine.CheckSplitSelection(true, true, false);
        Assert.Throws<InvalidDataException>(() => MediaEngine.CheckSplitSelection(true, true, true));
        Assert.Throws<InvalidDataException>(() => MediaEngine.CheckSplitSelection(true, false, false));
    }

    [Fact]
    public void PartsMustBelongToOneContiguousCompleteSequence()
    {
        var folder = Directory.CreateTempSubdirectory("WinForge-swm-");
        try
        {
            var sources = folder.CreateSubdirectory("sources");
            var header = new byte[512];
            "MSWIM\0\0\0"u8.CopyTo(header);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 208);
            Guid.NewGuid().TryWriteBytes(header.AsSpan(24));
            header[40] = 1;
            header[42] = 2;
            string first = Path.Combine(sources.FullName, "install.swm");
            File.WriteAllBytes(first, header);
            header[40] = 2;
            string second = Path.Combine(sources.FullName, "install2.swm");
            File.WriteAllBytes(second, header);
            var files = MediaEngine.InstallFiles(folder.FullName);
            MediaEngine.VerifySegments(files, default);
            Assert.Throws<InvalidDataException>(() => MediaEngine.VerifySegments([second, first], default));
            Assert.Throws<InvalidDataException>(() => MediaEngine.VerifySegments([first], default));
            foreach (int offset in new[] { 0, 24, 40, 42 })
            {
                header[offset] ^= 1;
                File.WriteAllBytes(second, header);
                Assert.Throws<InvalidDataException>(() => MediaEngine.VerifySegments(files, default));
                header[offset] ^= 1;
            }
            File.WriteAllBytes(second, header[..32]);
            Assert.Throws<InvalidDataException>(() => MediaEngine.VerifySegments(files, default));
            File.Move(second, Path.Combine(sources.FullName, "install3.swm"));
            Assert.Throws<InvalidDataException>(() => MediaEngine.InstallFiles(folder.FullName));
        }
        finally { folder.Delete(true); }
    }
}
