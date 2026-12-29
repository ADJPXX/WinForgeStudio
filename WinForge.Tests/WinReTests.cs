using System.Xml.Linq;
using WinForge.Core;

namespace WinForge.Tests;

/// <summary>Inspeciona somente XML e arquivos descartáveis. Nenhum script é iniciado.</summary>
public sealed class WinReTests : IDisposable
{
    private static readonly XNamespace U = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";
    private readonly DirectoryInfo mount = Directory.CreateTempSubdirectory("WinForge-Setup-Inerte-");
    private string System32 => Path.Combine(mount.FullName, @"Windows\System32");
    private string Command => Path.Combine(System32, "WinForge-Partition.cmd");
    private string Plan => Path.Combine(System32, "WinForge-Partition.txt");

    public WinReTests() => Directory.CreateDirectory(System32);
    public void Dispose() => mount.Delete(recursive: true);

    private static SetupOptions Confirmed() => new()
    {
        Partition = true, DiskNumber = "23", ConfirmErase = "APAGAR 23"
    };

    [Fact]
    public void WindowsPeUsesOnePartitioningMechanismAndPreservesLabConfigOrder()
    {
        var options = Confirmed();
        options.BypassTPMCheck = options.BypassRAMCheck = true;
        options.BypassNRO = true;
        var document = XDocument.Parse(Provision.Xml(options, "x64", false, preview: false));
        var setup = Assert.Single(document.Descendants(U + "component"),
            c => (string?)c.Attribute("name") == "Microsoft-Windows-Setup");
        Assert.Equal("windowsPE", (string?)setup.Parent!.Attribute("pass"));
        Assert.Equal("amd64", (string?)setup.Attribute("processorArchitecture"));
        foreach (string name in new[] { "DiskConfiguration", "WillWipeDisk", "CreatePartition",
                     "ModifyPartition", "Extend", "TypeID", "GPTAttributes" })
            Assert.Empty(document.Descendants(U + name));

        var list = Assert.Single(setup.Elements(U + "RunSynchronous"));
        var commands = list.Elements(U + "RunSynchronousCommand").ToArray();
        Assert.Equal(new[] { "1", "2", "3" }, commands.Select(c => (string?)c.Element(U + "Order")));
        Assert.All(commands, c => Assert.Equal("add", (string?)c.Attribute(Wcm + "action")));
        var paths = commands.Select(c => Assert.Single(c.Elements(U + "Path")).Value).ToArray();
        Assert.Contains("BypassTPMCheck", paths[0]);
        Assert.Contains("BypassRAMCheck", paths[1]);
        Assert.Equal(@"X:\Windows\System32\cmd.exe /d /c X:\Windows\System32\WinForge-Partition.cmd 23", paths[2]);
        var runner = Assert.Single(document.Descendants(U + "Path"),
            path => path.Value.Contains("WinForge-Partition.cmd", StringComparison.OrdinalIgnoreCase));
        Assert.Same(list, runner.Parent!.Parent);
        Assert.Equal(paths[2], runner.Value);
        var target = Assert.Single(setup.Descendants(U + "InstallTo"));
        Assert.Equal("23", (string?)target.Element(U + "DiskID"));
        Assert.Equal("3", (string?)target.Element(U + "PartitionID"));
    }

    [Fact]
    public async Task RecoveryConsumesTheSpaceShrunkAfterWindowsAndHasTheRequiredGptFlags()
    {
        var options = Confirmed();
        string[] expected =
        [
            "select disk 23",
            "clean",
            "convert gpt",
            "create partition efi size=300",
            "format quick fs=fat32 label=\"System\"",
            "create partition msr size=16",
            "create partition primary",
            "shrink minimum=1536",
            "format quick fs=ntfs label=\"Windows\"",
            "create partition primary",
            "format quick fs=ntfs label=\"Recovery\"",
            "set id=\"de94bba4-06d1-4d40-a16a-bfd50179d6ac\"",
            "gpt attributes=0x8000000000000001"
        ];
        string plan = string.Join("\r\n", expected) + "\r\n";
        Assert.Equal(plan, Provision.DiskPlan(options));
        await Provision.WritePartitionAsync(mount.FullName, options, default);
        Assert.Equal(System.Text.Encoding.ASCII.GetBytes(plan), await File.ReadAllBytesAsync(Plan));
        string wrapper = await File.ReadAllTextAsync(Command);
        int run = wrapper.IndexOf("diskpart.exe", StringComparison.OrdinalIgnoreCase);
        Assert.True(run > 0, "Falta a chamada ao DiskPart.");
        var guards = wrapper[..run];
        Assert.Contains("MiniNT", guards, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("wpeutil.exe UpdateBootInfo", guards, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PEFirmwareType", guards, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0x2", guards, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("if not defined WFUEFI", guards, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("if not \"%~1\"==\"23\" exit /b", guards, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("diskpart.exe /s \"%~dp0WinForge-Partition.txt\"", wrapper, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("set \"WFRESULT=%errorlevel%\"", wrapper[run..], StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("exit /b %WFRESULT%", wrapper.TrimEnd());
        Assert.DoesNotContain("APAGAR", wrapper);
        Assert.Equal(new[] { Command, Plan }, Directory.GetFiles(System32).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task InteractiveSetupIgnoresStaleConsentEvenWhenOtherPeCommandsArePresent()
    {
        var options = Confirmed();
        options.Partition = false;
        options.BypassRAMCheck = true;
        string xml = Provision.Xml(options, "x64", false, preview: false);
        Assert.Contains("BypassRAMCheck", xml);
        Assert.DoesNotContain("WinForge-Partition", xml);
        Assert.DoesNotContain("InstallTo", xml);
        Assert.Empty(Provision.DiskPlan(options));
        await Provision.WritePartitionAsync(mount.FullName, options, default);
        Assert.Empty(Directory.GetFileSystemEntries(System32));
    }

    [Theory]
    [InlineData("23", "")]
    [InlineData("23", "APAGAR 2")]
    [InlineData("23\r\nclean", "APAGAR 23\r\nclean")]
    public async Task UnconfirmedOrMalformedDiskLeavesNoExecutableOrPlan(string target, string consent)
    {
        var options = new SetupOptions { Partition = true, DiskNumber = target, ConfirmErase = consent };
        Assert.Throws<ArgumentException>(() => Provision.DiskPlan(options));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Provision.WritePartitionAsync(mount.FullName, options, default));
        Assert.Empty(Directory.GetFileSystemEntries(System32));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EitherExistingDestinationBlocksBothWrites(bool commandExists)
    {
        string existing = commandExists ? Command : Plan;
        byte[] prior = [0x41, 0x42, 0x43];
        await File.WriteAllBytesAsync(existing, prior);
        await Assert.ThrowsAnyAsync<IOException>(() =>
            Provision.WritePartitionAsync(mount.FullName, Confirmed(), default));
        Assert.Equal(existing, Assert.Single(Directory.EnumerateFiles(System32)));
        Assert.Equal(prior, await File.ReadAllBytesAsync(existing));
    }

    [Fact]
    public async Task CancellationBeforeWritingPreservesTheBootDirectory()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Provision.WritePartitionAsync(mount.FullName, Confirmed(), cancel.Token));
        Assert.Empty(Directory.GetFileSystemEntries(System32));
    }
}
