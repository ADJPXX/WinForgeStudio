using System.Buffers.Binary;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class MediaTests
{
    [Fact]
    public void MetadataReadsLocalizedByteSeparatorsAndBuildRevision()
    {
        string text = """
            Deployment Image Servicing and Management tool
            Version: 10.0.22621.1
            Details for image : C:\Com espaço\install.esd
            Index : 6
            Name : Windows 11 Pro
            Size : 18.602.404.365 bytes
            Architecture : x64
            Version : 10.0.26100
            ServicePack Build : 2605
            The operation completed successfully.
            """;
        Assert.Equal(new Edition(6, "Windows 11 Pro", "10.0.26100.2605", "x64", 18602404365),
            DismFormat.Detail(text));
        Assert.Equal(new[] { 1, 3, 7 }, DismFormat.Indexes("Index : 1\r\nIndex : 3\r\nIndex:7"));
    }

    [Theory]
    [InlineData("-8 bytes")]
    [InlineData("não informado")]
    [InlineData("123 MB")]
    [InlineData("9223372036854775808 bytes")]
    public void InvalidSizeDoesNotBecomePlausibleMetadata(string size)
    {
        string text = $"Index: 4\nName: Pro\nVersion: 10.0.26100\nArchitecture: x64\nSize: {size}";
        Assert.Throws<InvalidDataException>(() => DismFormat.Detail(text));
    }

    [Fact]
    public void AmbiguousEditionAndComponentInformationFailClosed()
    {
        string item = "\uFEFFIndex: 4\nName: Pro\nVersion: 10.0.26100\nArchitecture: x64\nSize: 2\u202f560 bytes";
        Assert.Equal(2560, DismFormat.Detail(item).SizeBytes);
        Assert.Throws<InvalidDataException>(() => DismFormat.Detail(item + "\nIndex: 5"));
        const string feature = "Feature Name: NetFx3\nState: Disabled";
        Assert.Throws<InvalidDataException>(() => DismFormat.Components("Feature", feature + "\nState: Enabled").ToArray());
        Assert.Throws<InvalidDataException>(() =>
            DismFormat.Components("Feature", feature + "\nFeature Name: netfx3\nState: Disabled").ToArray());
    }

    [Theory]
    [InlineData("Index : 0")]
    [InlineData("Index : a")]
    [InlineData("Index : 1\nIndex : 1")]
    [InlineData("Error: 87")]
    public void InvalidImageMetadataFailsClosed(string text) =>
        Assert.Throws<InvalidDataException>(() => DismFormat.Indexes(text));

    [Theory]
    [InlineData("install.esd", "/Compress:recovery")]
    [InlineData("install.WIM", "/Compress:max")]
    public void ExportChoosesCompressionOnceAndPreservesArguments(string name, string compression)
    {
        const string original = @"D:\Mídia & teste\install.esd";
        string[] first = DismCommands.Export(original, name, 2, true);
        Assert.Contains(compression, first);
        Assert.Contains("/SourceImageFile:" + original, first);
        Assert.Contains("/SourceIndex:2", first);
        Assert.Contains("/CheckIntegrity", first);
        Assert.DoesNotContain(DismCommands.Export(original, name, 1, false), a => a.StartsWith("/Compress:"));
        Assert.Throws<ArgumentException>(() => DismCommands.Export(original, "destino.iso", 1, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => DismCommands.Export(original, name, -1, true));
    }

    [Theory]
    [InlineData("Appx", "DisplayName : Microsoft.XboxApp\nPackageName : Microsoft.XboxApp_1.0.2.0_neutral_~_8wekyb3d8bbwe", true,
        "/Remove-ProvisionedAppxPackage", "/PackageName:Microsoft.XboxApp_1.0.2.0_neutral_~_8wekyb3d8bbwe")]
    [InlineData("Feature", "Feature Name : Printing-PrintToPDFServices-Features\nState : Enabled", true,
        "/Disable-Feature", "/FeatureName:Printing-PrintToPDFServices-Features")]
    [InlineData("Feature", "Feature Name : NetFx3\nState : Disabled with Payload Removed", false,
        "/Enable-Feature", "/FeatureName:NetFx3")]
    [InlineData("Capability", "Capability Identity : XPS.Viewer~~~~0.0.1.0\nState : Not Present", false,
        "/Add-Capability", "/CapabilityName:XPS.Viewer~~~~0.0.1.0")]
    [InlineData("Capability", "Capability Identity : XPS.Viewer~~~~0.0.1.0\nState : Installed", true,
        "/Remove-Capability", "/CapabilityName:XPS.Viewer~~~~0.0.1.0")]
    [InlineData("Package", "Package Identity : Example-Package~abc~amd64~~1.0.0.0\nState : Installed", true,
        "/Remove-Package", "/PackageName:Example-Package~abc~amd64~~1.0.0.0")]
    public void InventoryUsesActualIdsAndTheSameCommandsAsInspector(string kind, string output, bool active,
        string action, string argument)
    {
        var item = Assert.Single(DismFormat.Components(kind, output));
        Assert.False(item.Locked);
        Assert.Equal(active, item.Active);
        string[] args = DismCommands.Change(@"C:\Área de teste", item, !active, advanced: true);
        Assert.Contains(@"/Image:C:\Área de teste", args);
        Assert.Contains(action, args);
        Assert.Contains(argument, args);
        Assert.Contains(action + " " + argument, item.Technical);
        Assert.DoesNotContain("/Online", args);
        Assert.Throws<InvalidOperationException>(() => DismCommands.Change("mount", item, active, true));
    }

    [Fact]
    public void AdvancedPackageAccessRequiresExplicitAuthorization()
    {
        var item = new Component("Package", "Media-Example-Package~abc~x86~~1.0.0.0", "Installed", false, "");
        Assert.Throws<InvalidOperationException>(() => DismCommands.Change("mount", item, false, advanced: false));
        Assert.Contains("/Remove-Package", DismCommands.Change("mount", item, false, advanced: true));
    }

    [Theory]
    [InlineData("Package", "Microsoft-Windows-Foundation-Package~abc", "Installed")]
    [InlineData("Package", "Package_for_ServicingStack_1200~abc", "Installed")]
    [InlineData("Appx", "Microsoft.WindowsStore_1.0.0.0_x64__8wekyb3d8bbwe", "Provisioned")]
    [InlineData("Appx", "Microsoft.VCLibs.140.00_1.0.0.0_x64__8wekyb3d8bbwe", "Provisioned")]
    [InlineData("Appx", "Microsoft.XboxApp /Online", "Provisioned")]
    [InlineData("Feature", "XPS\n/Online", "Enabled")]
    [InlineData("Feature", "NetFx3", "Enable Pending")]
    [InlineData("Capability", "Hello~~~~0.1.0", "Uninstall Pending")]
    [InlineData("Forged", "Demo", "Enabled")]
    public void CriticalOrInvalidItemCannotBeForced(string kind, string name, string state)
    {
        var item = new Component(kind, name, state, false, "");
        Assert.True(DismCommands.Protected(item));
        Assert.Throws<InvalidOperationException>(() => DismCommands.Change("mount", item, !item.Active, true));
    }

    [Fact]
    public void OptionalFeaturesAcceptOfflineSourceWithoutContactingWindowsUpdate()
    {
        var item = new Component("Feature", "NetFx3", "Disabled", false, "");
        var args = DismCommands.Change("mount", item, true, false, @"D:\sources\sxs");
        Assert.Contains("/LimitAccess", args);
        Assert.Contains("/All", args);
        Assert.Contains(@"/Source:D:\sources\sxs", args);
    }

    [Fact]
    public void RecoveryRequiresExactPathImageAndIndex()
    {
        var all = DismFormat.Mounts("""
            Mounted images:
            Mount Dir : C:\WF\mount-A
            Image File : C:\WF\build\install.wim
            Image Index : 4
            Mounted Read/Write : Yes
            Status : Needs Remount

            Mount Dir : D:\Other
            Image File : D:\data.wim
            Image Index : 1
            Mount Status : Invalid
            The operation completed successfully.
            """);
        Assert.Equal(2, all.Length);
        var found = MediaEngine.FindOwned(all, @"c:\wf\mount-a\", @"C:\WF\build\install.wim", 4);
        Assert.Equal("Needs Remount", found?.Status);
        Assert.Null(MediaEngine.FindOwned(all, @"C:\WF\mount-B", @"C:\WF\build\install.wim", 4));
        Assert.Throws<InvalidDataException>(() => MediaEngine.FindOwned(all, @"D:\Other", @"D:\data.wim", 2));
        Assert.Throws<InvalidDataException>(() => MediaEngine.FindOwned(all, @"D:\Other", @"D:\wrong.wim", 1));
    }

    [Fact]
    public async Task ServicingCannotTargetRunningWindowsOrAnUnownedDirectory()
    {
        var engine = new MediaEngine();
        var item = new Component("Feature", "NetFx3", "Disabled", false, "");
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.EnableAsync(@"C:\", item, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.InventoryAsync(@"C:\Windows", default));
        Assert.Throws<ArgumentException>(() => { _ = engine.RunAsync(@"C:\Downloads\reg.exe", [], "test", default); });
        Assert.Throws<ArgumentException>(() => { _ = engine.RunAsync("reg.exe", ["unload", @"HKLM\SOFTWARE"], "test", default); });
        Assert.Throws<ArgumentException>(() => { _ = engine.RunAsync("dism.exe", ["/Online"], "test", default); });
    }

    [Fact]
    public async Task CancelledPrivateHiveRequestsStopBeforeProcessCreation()
    {
        var engine = new MediaEngine();
        var ct = new CancellationToken(true);
        const string hive = @"HKLM\WinForge_0123456789abcdef0123456789abcdef";
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.RunAsync("reg.exe", ["load", hive, @"D:\local\SOFTWARE"], "teste", ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.RunAsync("reg.exe", ["unload", hive], "teste", ct));
    }

    [Fact]
    public async Task MediaCopyRejectsOverlapsBeforeCreatingFiles()
    {
        using var cancel = new CancellationTokenSource();
        var engine = new MediaEngine();
        var folder = Directory.CreateTempSubdirectory("WinForgeOverlap-");
        try
        {
            string child = Path.Combine(folder.FullName, "copy");
            await Assert.ThrowsAsync<IOException>(() => engine.CopyMediaAsync(folder.FullName, child, cancel.Token));
            await Assert.ThrowsAsync<IOException>(() => engine.CopyMediaAsync(child, folder.FullName, cancel.Token));
            Assert.Empty(folder.GetFileSystemInfos());
        }
        finally { folder.Delete(false); }
    }

    [Fact]
    public async Task MediaCopyPreservesHiddenFilesWithoutReadOnlyOrOverwrite()
    {
        var engine = new MediaEngine();
        string sandbox = Directory.CreateTempSubdirectory("WinForgeCopy-").FullName;
        string source = Path.Combine(sandbox, "ISO");
        string destination = Path.Combine(sandbox, "Output");
        string inbox = Path.Combine(source, "sources");
        string outbox = Path.Combine(destination, "sources");
        string file = Path.Combine(inbox, "arquivo áç.txt");
        string copy = Path.Combine(outbox, Path.GetFileName(file));
        try
        {
            Directory.CreateDirectory(inbox);
            Directory.CreateDirectory(destination);
            byte[] contents = new byte[1024 * 1024 + 77];
            new Random(17).NextBytes(contents);
            await File.WriteAllBytesAsync(file, contents);
            File.SetAttributes(file, FileAttributes.Hidden | FileAttributes.ReadOnly);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                engine.CopyMediaAsync(source, destination, new CancellationToken(true)));
            Assert.False(File.Exists(copy));
            await engine.CopyMediaAsync(source, destination, default);
            Assert.Equal(contents, await File.ReadAllBytesAsync(copy));
            Assert.True(File.GetAttributes(copy).HasFlag(FileAttributes.Hidden));
            Assert.False(File.GetAttributes(copy).HasFlag(FileAttributes.ReadOnly));
            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
            await Assert.ThrowsAsync<IOException>(() => engine.CopyMediaAsync(source, destination, default));
        }
        finally
        {
            if (File.Exists(file)) File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
            File.Delete(copy);
            foreach (string folder in new[] { outbox, destination, inbox, source, sandbox })
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: false);
        }
    }

    [Theory]
    [InlineData(@"C:\media", true)]
    [InlineData(@"C:\MEDIA\sources\boot.wim", true)]
    [InlineData(@"\\?\C:\MEDIA\sources\install.wim", true)]
    [InlineData(@"\\.\C:\media\out.iso", true)]
    [InlineData(@"\\?\C:\media2\out.iso", false)]
    [InlineData(@"C:\media2\file.iso", false)]
    [InlineData(@"C:\media\..\out.iso", false)]
    [InlineData(@"D:\out.iso", false)]
    public void DestinationBoundaryIsSegmentAware(string path, bool result) =>
        Assert.Equal(result, MediaEngine.IsInside(@"C:\media", path));

    [Fact]
    public void ExtendedShareAndOrdinaryUncHaveTheSameBoundary()
    {
        Assert.True(MediaEngine.IsInside(@"\\server\share\media", @"\\?\UNC\server\share\media\file.iso"));
        Assert.False(MediaEngine.IsInside(@"\\?\UNC\server\share\media", @"\\server\other\media\file.iso"));
    }

    [Fact]
    public void IsoUsesRelativeBootFilesAndOrderedUdfLayout()
    {
        string[] args = MediaEngine.IsoArguments(@"C:\Workspace with # and ,\media", @"D:\New image.iso");
        Assert.Contains("-bootdata:2#p0,e,bEtfsboot.com#pEF,e,bEfisys.bin", args);
        Assert.Contains("-yoorder.txt", args);
        Assert.Contains("-u2", args);
        Assert.Contains("-udfver102", args);
        Assert.Equal(@"C:\Workspace with # and ,\media", args[^2]);
        Assert.Equal(@"D:\New image.iso", args[^1]);
    }

    [Fact]
    public void ElToritoRejectsMissingUefiInvalidChecksumOrInvalidBios()
    {
        const int sector = 2048;
        var bytes = new byte[32 * sector];
        var descriptor = bytes.AsSpan(17 * sector);
        "\0CD001\u0001EL TORITO SPECIFICATION"u8.CopyTo(descriptor);
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor[71..], 20);
        var catalog = bytes.AsSpan(20 * sector);
        catalog[0] = 1;
        catalog[30] = 0x55;
        catalog[31] = 0xAA;
        BinaryPrimitives.WriteUInt16LittleEndian(catalog[28..], 0x10000 - 0xAA55 - 1);
        catalog[32] = catalog[96] = 0x88;
        catalog[64] = 0x91;
        catalog[65] = 0xEF;
        catalog[66] = 1;
        catalog[40] = 21;
        catalog[104] = 22;
        using var stream = new MemoryStream(bytes);
        MediaEngine.ValidateBootCatalog(stream);
        foreach (byte block in new byte[] { 17, 20, 21, 32 })
        {
            catalog[104] = block;
            Assert.Throws<InvalidDataException>(() => MediaEngine.ValidateBootCatalog(stream));
        }
        catalog[104] = 22;
        catalog[38] = 5;
        Assert.Throws<InvalidDataException>(() => MediaEngine.ValidateBootCatalog(stream));
        catalog[38] = 0;
        Assert.Throws<InvalidDataException>(() => MediaEngine.ValidateBootCatalog(new MemoryStream([])));
        foreach (int position in new[] { 65, 28, 32, 104 })
        {
            byte old = catalog[position];
            catalog[position] = 0;
            Assert.Throws<InvalidDataException>(() => MediaEngine.ValidateBootCatalog(stream));
            catalog[position] = old;
        }
    }

    [Fact]
    public async Task IsoHashUsesSha256AndRespectsCancellation()
    {
        using var data = new MemoryStream("abc"u8.ToArray());
        var engine = new MediaEngine();
        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", await engine.HashAsync(data, default));
        data.Position = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.HashAsync(data, new CancellationToken(true)));
    }
}
