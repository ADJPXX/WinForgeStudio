using WinForge.Core;

namespace WinForge.Tests;

public sealed class StartInventoryTests : IDisposable
{
    private const string Shared = @"ProgramData\Microsoft\Windows\Start Menu\Programs\";
    private const string User = @"Users\Default\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\";
    private const string Shell = @"Users\Default\AppData\Local\Microsoft\Windows\Shell\";
    private readonly string mount = Directory.CreateTempSubdirectory("WinForge-Start-").FullName;
    private readonly List<string> warnings = [];

    private string Write(string relative, string content = "")
    {
        string file = Path.Combine(mount, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    private IReadOnlyList<StartEntry> Read() => StartInventory.Read(mount, warnings, CancellationToken.None);

    [Fact]
    public void ShortcutsAreListedByPathWithoutOpeningTheirContents()
    {
        using var file = File.Open(Write(Shared + @"Apps\WhatsApp.LNK"), FileMode.Open, FileAccess.Read, FileShare.None);
        using var url = File.Open(Write(User + "Adobe Express.url", "URL=https://example.invalid/private"),
            FileMode.Open, FileAccess.Read, FileShare.None);
        Write(Shared + "Adobe Express.url");
        Write(User + "Exemplo.appref-ms");
        Write(User + "desktop.ini");
        Write(User + "Ignorar.exe");
        var entries = Read();
        Assert.Equal(4, entries.Count);
        Assert.All(entries, entry => Assert.Null(entry.Identity));
        Assert.Contains(new StartEntry("WhatsApp", Shared + @"Apps\WhatsApp.LNK"), entries);
        Assert.Contains(new StartEntry("Adobe Express", User + "Adobe Express.url"), entries);
        Assert.Contains(new StartEntry("Adobe Express", Shared + "Adobe Express.url"), entries);
        Assert.Contains(new StartEntry("Exemplo", User + "Exemplo.appref-ms"), entries);
        Assert.Empty(warnings);
    }

    [Fact]
    public void LayoutsPreserveDistinctApplicationIdsAndIgnoreTaskbarAndTileArguments()
    {
        Write(Shared + "Editor.lnk");
        Write(Shell + "LayoutModification.json", """
            {
              "primaryOEMPins": [{"packagedAppId":"5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App"}],
              "secondaryOEMPins": [{"desktopAppLink":"%ALLUSERSPROFILE%\\Microsoft\\Windows\\Start Menu\\Programs\\Editor.lnk"}],
              "firstRunOEMPins": [{"secondaryTile":{"tileId":"Adobe.PWA","displayName":"Adobe Express","arguments":"private"}}],
              "pinnedList": [{"desktopAppId":"Microsoft.Windows.Explorer"}, {"packagedAppId":"Test_pub!First"}]
            }
            """);
        Write(Shell + "LayoutModification.xml", """
            <LayoutModificationTemplate xmlns:start="http://schemas.microsoft.com/Start/2014/StartLayout"
                                        xmlns:taskbar="http://schemas.microsoft.com/Start/2014/TaskbarLayout">
              <start:Tile AppUserModelID="test_pub!FIRST" />
              <start:Tile AppUserModelID="Test_pub!Second" />
              <start:DesktopApplicationTile DesktopApplicationID="Microsoft.Windows.Explorer" />
              <start:DesktopApplicationTile DesktopApplicationLinkPath="%APPDATA%\Microsoft\Windows\Start Menu\Programs\Player.lnk"/>
              <taskbar:DesktopApp DesktopApplicationID="Ignore" />
            </LayoutModificationTemplate>
            """);
        var entries = Read();
        Assert.Equal(7, entries.Count);
        Assert.Single(entries, x => x.Name == "Editor" && x.Identity == null);
        Assert.Contains(entries, x => x.Name == "5319275A.WhatsAppDesktop" &&
            x.Identity == "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App");
        Assert.Contains(entries, x => x.Name == "Adobe Express" && x.Identity == "Adobe.PWA");
        Assert.Contains(entries, x => x.Name == "Player" && x.RelativePath == Shell + "LayoutModification.xml");
        Assert.Equal(2, entries.Count(x => x.Name == "Test"));
        Assert.Single(entries, x => x.Identity == "Microsoft.Windows.Explorer");
        Assert.Empty(warnings);
    }

    [Fact]
    public void WebPinsKeepSeparateTileIdentitiesEvenWhenTheyShareABrowser()
    {
        Write(Shell + "LayoutModification.json", """
            {"primaryOEMPins": [
                {"packagedAppId":"Browser_pub!App", "tileId":"Site.One"},
                {"packagedAppId":"Browser_pub!App", "tileId":"Site.Two"},
                {"packagedAppId":"Browser_pub!App"}
            ]}
            """);
        var entries = Read();
        Assert.Equal(3, entries.Count);
        Assert.Contains(entries, x => x.Identity == "Site.One");
        Assert.Contains(entries, x => x.Identity == "Site.Two");
        Assert.Contains(entries, x => x.Identity == "Browser_pub!App");
        Assert.Empty(warnings);
    }

    [Fact]
    public void InvalidOversizedAndUnsafeLayoutsDoNotHideOtherSources()
    {
        Write(Shell + "LayoutModification.json", "{");
        Write(Shell + "LayoutModification.xml", """
            <!DOCTYPE doc [<!ENTITY test SYSTEM "file:///missing">]><doc>&test;</doc>
            """);
        Write(Shell + "DefaultLayouts.xml", new string(' ', 1024 * 1024 + 1));
        Write(@"Windows\WinForge\LayoutModification.json", """{"pinnedList":[{"desktopAppId":"Example"}]}""");
        Assert.Equal("Example", Assert.Single(Read()).Identity);
        Assert.Equal(3, warnings.Count);
    }

    [Fact]
    public void LimitsInventorySizeAndSignalsTruncation()
    {
        var items = Enumerable.Range(0, 4100).Select(i => new { desktopAppId = $"Example.{i}" });
        Write(Shell + "LayoutModification.json", System.Text.Json.JsonSerializer.Serialize(new { pinnedList = items }));
        Assert.Equal(4096, Read().Count);
        Assert.Contains("Limite", Assert.Single(warnings));
    }

    [Fact]
    public void MissingOptionalPathsAreNormalAndCancellationIsPropagated()
    {
        Assert.Empty(Read());
        Assert.Empty(warnings);
        Assert.Throws<OperationCanceledException>(() => StartInventory.Read(mount, warnings, new CancellationToken(true)));
    }

    public void Dispose() => Directory.Delete(mount, recursive: true);
}
