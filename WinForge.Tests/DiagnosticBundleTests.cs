using System.IO.Compression;
using System.Text;
using System.Text.Json;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class DiagnosticBundleTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("WF-support-");
    public void Dispose() => root.Delete(recursive: true);

    [Fact]
    public async Task ArchiveContainsStructuredEvidenceWithoutProfileOrLogSecrets()
    {
        string zip = Path.Combine(root.FullName, "diagnóstico.zip");
        const string secret = "Privado-Segredo-<&>";
        const string path = @"C:\Users\Privado\empresa.msi";
        var profile = new StudioProfile
        {
            Apps = [new(path, "PrivadoSHA", "/token=PrivadoToken")],
            Tweaks = new() { ["priv-remove-onedrive"] = 0 },
            FirstSignInApps = ["appx-whatsapp"],
            Drivers = [new(@"D:\Privado", true, true)],
            Components = [new("Appx", "PrivadoCEO", false)],
            Setup = new() { UserName = "PrivadoUser", Password = secret, ConfirmErase = "APAGAR 2", Partition = true }
        };
        string current = Path.Combine(root.FullName, "WinForge-Atual.log");
        string previous = Path.Combine(root.FullName, "WinForge-Anterior.log");
        string dism = Path.Combine(root.FullName, "dism.log");
        await File.WriteAllTextAsync(current, "15:12:46.110    Gerar ISO    IMAPI2 0xC0AAB138 • " + path +
            "\r\n15:12:46.111    Falha    " + secret + " 0xCAFEBABE");
        await File.WriteAllTextAsync(previous, "11:23:45.313    Falha    " + path +
            " 0x80070091\r\n11:23:45.315    Erro    /key=0xDEADBEEF");
        await File.WriteAllTextAsync(dism, "2026-10-13 10:12:33 Error DISM Needs Remount " + path +
            "\r\n2026-10-13 10:12:34 Error pwd = 0xCAFEBABE", Encoding.Unicode);
        string[] session = ["13:43:45.444    Gerar ISO    42%", "/p=PrivadoToken", "PrivadoResto",
            "Falha no download /token=0xDEADBEEF", "PassWord: 0xCAFEBABE"];
        await DiagnosticBundle.ExportCoreAsync(zip, profile, session, current, root.FullName, null, dism, default);
        using var archive = ZipFile.OpenRead(zip);
        var files = new Dictionary<string,string>();
        foreach (var item in archive.Entries)
        {
            using var reader = new StreamReader(item.Open());
            var content = await reader.ReadToEndAsync();
            Assert.DoesNotContain("Privado", content);
            Assert.DoesNotContain("APAGAR", content);
            Assert.DoesNotContain(root.Name, content);
            Assert.DoesNotContain("0xDEADBEEF", content);
            Assert.DoesNotContain("0xCAFEBABE", content);
            files.Add(item.FullName, content);
        }
        Assert.Contains("0xC0AAB138", files["sessao-disco.log"]);
        foreach (var log in new[] { "sessao.log", "sessao-disco.log", "erros-recentes.log", "dism-tail.log" })
            Assert.Contains("[linha com dados sensíveis omitida]", files[log]);
        Assert.Contains("42%", files["sessao.log"]);
        Assert.Contains("0x80070091", files["erros-recentes.log"]);
        Assert.Contains("Needs Remount", files["dism-tail.log"]);
        Assert.Contains("indisponível", files["resumo.txt"]);
        Assert.Equal("[]", files["active_mounts.json"]);
        Assert.Equal("[]", files["residuos.json"]);
        using var plan = JsonDocument.Parse(files["WinForge.json"]);
        Assert.Equal(0, plan.RootElement.GetProperty("Tweaks").GetProperty("priv-remove-onedrive").GetInt32());
        Assert.Equal("appx-whatsapp", plan.RootElement.GetProperty("FirstSignInApps")[0].GetString());
        Assert.Throws<InvalidDataException>(() => StudioProfile.Load(files["WinForge.json"]));
        Assert.Equal(secret, profile.Setup.Password);
        Assert.Contains(path, await File.ReadAllTextAsync(previous));
    }

    [Fact]
    public async Task MissingOrBusyLogsDoNotReplaceAnExistingArchiveOrPublishOnCancel()
    {
        string archive = Path.Combine(root.FullName, "suporte.zip");
        string dism = Path.Combine(root.FullName, "dism.log");
        Task Export(CancellationToken ct) =>
            DiagnosticBundle.ExportCoreAsync(archive, new(), [], null, root.FullName, null, dism, ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Export(new(true)));
        Assert.Empty(root.GetFiles());
        await using var locked = File.Open(dism, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        await Export(default);
        var before = await File.ReadAllBytesAsync(archive);
        await Assert.ThrowsAsync<IOException>(() => Export(default));
        Assert.Equal(before, await File.ReadAllBytesAsync(archive));
        using var zip = ZipFile.OpenRead(archive);
        using var text = new StreamReader(zip.GetEntry("resumo.txt")!.Open());
        Assert.Contains("Log do DISM indisponível", await text.ReadToEndAsync());
        Assert.Empty(root.GetFiles("*.tmp"));
    }
}
