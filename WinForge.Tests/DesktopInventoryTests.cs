using System.Text;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.Tests;

public sealed class DesktopInventoryTests : IDisposable
{
    private readonly string mount = Directory.CreateTempSubdirectory("WinForge-desktop-").FullName;
    private readonly List<string> warnings = [];
    public void Dispose() => Directory.Delete(mount, true);

    private string Save(byte[] bytes, string relative = @"Windows\System32\config\SOFTWARE")
    {
        string path = Path.Combine(mount, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void DryRunReadsActualValuesWithoutExpandingVariablesAndClosesTheFile()
    {
        var bytes = new Sample().Build();
        string path = Save(bytes);
        const string key = @"Microsoft\Windows\CurrentVersion\Uninstall\Editor";
        Edit[] edits = [new(Hive.Software, key, "Publisher", "novo"), new(Hive.Software, key, "Ausente", 1)];
        var result = DesktopInventory.Compare(mount, edits, default).ToArray();
        Assert.Contains("%USERNAME%", result[0]);
        Assert.Contains("novo", result[0]);
        Assert.Contains("Antes • ausente", result[1]);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        bytes[4]++;
        File.WriteAllBytes(path, bytes);
        Assert.Throws<InvalidDataException>(() => DesktopInventory.Compare(mount, edits, default).ToArray());
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(bytes.Length, exclusive.Length);
    }

    [Fact]
    public void ReadsBothDefaultProfileBranchesAlongsideMachineEntriesWithoutScanningOtherAccounts()
    {
        Save(new Sample().Build());
        var bytes = new Sample().Build(profile: true);
        var path = Save(bytes, @"Users\Default\NTUSER.DAT");
        Save(bytes, @"Users\OutraConta\NTUSER.DAT");

        var apps = DesktopInventory.Read(mount, warnings, default);

        Assert.Empty(warnings);
        Assert.Equal(4, apps.Count);
        Assert.Equal(2, apps.Count(a => a.Key.StartsWith(@"SOFTWARE\", StringComparison.Ordinal)));
        var native = Assert.Single(apps, a => a.Key == @"Users\Default\NTUSER.DAT\Software\Microsoft\Windows\CurrentVersion\Uninstall\Editor");
        Assert.Equal("Editor de vídeo", native.Name);
        Assert.Equal("%USERNAME%", native.Publisher);
        var wow = Assert.Single(apps, a => a.Key == @"Users\Default\NTUSER.DAT\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Programa");
        Assert.Equal("Aplicativo 古", wow.Name);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(bytes.Length, exclusive.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACorruptHiveDoesNotHideTheOtherScope(bool badProfile)
    {
        var machine = new Sample().Build();
        var profile = new Sample().Build(profile: true);
        var broken = badProfile ? profile : machine;
        broken[0] = 0;
        Save(machine);
        Save(profile, @"Users\Default\NTUSER.DAT");

        var apps = DesktopInventory.Read(mount, warnings, default);

        Assert.Equal(2, apps.Count);
        Assert.All(apps, a => Assert.StartsWith(badProfile ? @"SOFTWARE\" : @"Users\Default\NTUSER.DAT\", a.Key));
        Assert.Contains(badProfile ? "NTUSER.DAT" : "SOFTWARE", Assert.Single(warnings));
    }

    [Fact]
    public void DamagedProductAndInvalidPublisherKeepOtherProductsAndValidMetadata()
    {
        var bytes = new Sample().Build(damagedProducts: true);
        var path = Save(bytes);

        var apps = DesktopInventory.Read(mount, warnings, default);

        Assert.Equal(2, apps.Count);
        var editor = Assert.Single(apps, a => a.Name == "Editor de vídeo");
        Assert.Empty(editor.Publisher);
        Assert.Equal("7", editor.Version);
        Assert.Contains(apps, a => a.Name == "Aplicativo 古");
        Assert.Contains(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", Assert.Single(warnings));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void MissingHiveDoesNotCreateAFileAndCancellationIsNotSwallowed()
    {
        Assert.Empty(DesktopInventory.Read(mount, warnings, default));
        Assert.Empty(warnings);
        Assert.Empty(Directory.GetFileSystemEntries(mount));
        Assert.ThrowsAny<OperationCanceledException>(() => DesktopInventory.Read(mount, warnings, new(true)));
    }

    [Fact]
    public void ReadsBothBranchesWithoutExpandingVariablesOpeningCommandsOrKeepingLocks()
    {
        var bytes = new Sample().Build();
        var path = Save(bytes);
        var apps = DesktopInventory.Read(mount, warnings, default);
        Assert.Empty(warnings);
        Assert.Equal(2, apps.Count);
        var native = Assert.Single(apps, a => a.Name == "Editor de vídeo");
        Assert.Equal("%USERNAME%", native.Publisher);
        Assert.Equal("7", native.Version);
        Assert.Equal(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Editor", native.Key);
        var x86 = Assert.Single(apps, a => a.Name == "Aplicativo 古");
        Assert.Equal(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Programa", x86.Key);
        Assert.Equal("", x86.Publisher);
        Assert.Equal("", x86.Version);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(bytes.Length, exclusive.Length);
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("pending")]
    [InlineData("offset")]
    [InlineData("free")]
    [InlineData("cycle")]
    [InlineData("signature")]
    [InlineData("overflow")]
    public void InvalidRecordsReturnAWarningWithoutCreatingOrModifyingFiles(string defect)
    {
        var bytes = new Sample().Build();
        int root = 4096 + BitConverter.ToInt32(bytes, 36);
        int list = 4096 + BitConverter.ToInt32(bytes, root + 4 + 28);
        switch (defect)
        {
            case "truncated": bytes = bytes[..256]; break;
            case "pending": bytes[4]++; break;
            case "offset": BitConverter.GetBytes(int.MaxValue).CopyTo(bytes, 36); break;
            case "free": BitConverter.GetBytes(80).CopyTo(bytes, root); break;
            case "cycle": BitConverter.GetBytes(list - 4096).CopyTo(bytes, list + 4 + 4); break;
            case "signature": bytes[4096] = 0; break;
            case "overflow": BitConverter.GetBytes(int.MinValue).CopyTo(bytes, root); break;
        }
        var path = Save(bytes);
        Assert.Empty(DesktopInventory.Read(mount, warnings, default));
        Assert.NotEmpty(warnings);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!));
    }

    // Hive sintética em memória. Dados e índices são montados sem acessar o Registro do host.
    private sealed class Sample
    {
        private readonly byte[] bytes = new byte[8192];
        private int next = 32;
        private static void Put(byte[] target, int offset, int value) => BitConverter.GetBytes(value).CopyTo(target, offset);
        private int Cell(byte[] data)
        {
            int offset = next;
            int size = (data.Length + 4 + 7) & ~7;
            Put(bytes, 4096 + offset, -size);
            data.CopyTo(bytes, 4096 + offset + 4);
            next += size;
            return offset;
        }

        private int Index(string type, params int[] offsets)
        {
            int stride = type is "lf" or "lh" ? 8 : 4;
            var data = new byte[4 + offsets.Length * stride];
            Encoding.ASCII.GetBytes(type).CopyTo(data, 0);
            data[2] = (byte)offsets.Length;
            for (int i = 0; i < offsets.Length; i++) Put(data, 4 + i * stride, offsets[i]);
            return Cell(data);
        }

        private int Key(string name, string type, params int[] children)
        {
            var data = new byte[76 + name.Length];
            "nk"u8.CopyTo(data);
            data[2] = 32;
            data[72] = (byte)name.Length;
            Encoding.ASCII.GetBytes(name).CopyTo(data, 76);
            if (type == "values")
            {
                Put(data, 36, children.Length);
                Put(data, 40, Cell(children.SelectMany(i => BitConverter.GetBytes(i)).ToArray()));
            }
            else
            {
                Put(data, 20, children.Length);
                Put(data, 28, type == "ri" ? Index("ri", Index("lh", children)) : Index(type, children));
            }
            return Cell(data);
        }

        private int Value(string key, string text, bool wide = false)
        {
            var name = (wide ? Encoding.Unicode : Encoding.ASCII).GetBytes(key);
            var data = new byte[20 + name.Length];
            "vk"u8.CopyTo(data);
            data[2] = (byte)name.Length;
            var value = Encoding.Unicode.GetBytes(text + '\0');
            Put(data, 4, value.Length <= 4 ? value.Length | int.MinValue : value.Length);
            if (key == "UninstallString") Put(data, 8, int.MaxValue); // O leitor não deve acessar esse ponteiro.
            else if (value.Length <= 4) value.CopyTo(data, 8);
            else Put(data, 8, Cell(value));
            Put(data, 12, key == "Publisher" ? 2 : 1);
            data[16] = wide ? (byte)0 : (byte)1;
            name.CopyTo(data, 20);
            return Cell(data);
        }

        internal byte[] Build(bool profile = false, bool damagedProducts = false)
        {
            "regf"u8.CopyTo(bytes);
            Put(bytes, 20, 1);
            Put(bytes, 24, 5);
            Put(bytes, 40, 4096);
            "hbin"u8.CopyTo(bytes.AsSpan(4096));
            Put(bytes, 4096 + 8, 4096);
            int Branch(params int[] products) => Key("Microsoft", "li", Key("Windows", "lf",
                Key("CurrentVersion", "lh", Key("Uninstall", "li", products))));
            int publisher = Value("Publisher", "%USERNAME%");
            int other = Key("SemNome", "values", Value("Publisher", "exemplo"));
            if (damagedProducts)
            {
                Put(bytes, 4096 + other + 4 + 40, int.MaxValue); // Lista de valores inválida antes do próximo produto.
                Put(bytes, 4096 + publisher + 4 + 8, int.MaxValue); // O nome e a versão ainda são válidos.
            }
            int native = Branch(other, Key("Editor", "values", Value("displayname", "Editor de vídeo", true),
                publisher, Value("DisplayVersion", "7"), Value("UninstallString", "ignorar")));
            int wow = Key("WOW6432Node", "li", Branch(Key("Programa", "values", Value("DisplayName", "Aplicativo 古"))));
            Put(bytes, 36, profile ? Key("Root", "ri", Key("Software", "li", native, wow)) : Key("Root", "ri", native, wow));
            return bytes;
        }
    }
}
