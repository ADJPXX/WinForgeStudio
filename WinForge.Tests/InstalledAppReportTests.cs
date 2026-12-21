using System.Text;
using System.Text.Json;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class InstalledAppReportTests : IDisposable
{
    private const string Entry = """{"Kind":"Win32","Name":"Exemplo","Identity":"","Version":"","Publisher":""}""";
    private const string Empty = """{"Format":"WinForge.Apps.v1","Entries":[],"Warnings":[]}""";
    private readonly string path = Path.GetTempFileName();

    private static string Report(string entries) => Empty.Replace("\"Entries\":[]", "\"Entries\":[" + entries + "]");

    private async Task<InstalledAppReport> Load(string json, bool bom = false)
    {
        await File.WriteAllTextAsync(path, json, new UTF8Encoding(bom));
        return await InstalledAppReport.LoadAsync(path, default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadsUtf8InAnyFieldOrderAndKeepsReferenceDataSeparateFromProfiles(bool bom)
    {
        const string json = """
            {
              "Warnings":["Algumas consultas não puderam ser concluídas."],
              "Entries":[
                {"Name":"WhatsApp","Kind":"Appx","Identity":"5319275A.WhatsAppDesktop","Publisher":"WhatsApp","Version":"1.2.3.4"},
                {"Name":"Fotos","Kind":"Provisioned","Identity":"Microsoft.Windows.Photos","Version":"","Publisher":""},
                {"Name":"Adobe Express","Kind":"Start","Identity":"Example_pub!App","Publisher":"","Version":""},
                {"Name":"Utilitário","Kind":"Win32","Version":"2.0","Identity":"","Publisher":"Exemplo"}
              ],
              "Format":"WinForge.Apps.v1"
            }
            """;
        var report = await Load(json, bom);
        Assert.Equal("WinForge.Apps.v1", report.Format);
        Assert.Equal(4, report.Entries.Count);
        Assert.Equal(new InstalledAppEntry("Appx", "WhatsApp", "5319275A.WhatsAppDesktop", "1.2.3.4", "WhatsApp"),
            report.Entries[0]);
        Assert.Equal("Adobe Express", report.Entries[2].Name);
        Assert.Equal("Utilitário", report.Entries[3].Name);
        Assert.Equal("Algumas consultas não puderam ser concluídas.", Assert.Single(report.Warnings));
        Assert.Contains("Windows instalado", Assert.Throws<InvalidDataException>(() => StudioProfile.Load(json)).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"Format":"WinForge.Apps.v2","Entries":[],"Warnings":[]}""")]
    [InlineData("""{"Format":"WinForge.Apps.v1","Entries":[]}""")]
    [InlineData("""{"Format":"WinForge.Apps.v1","Entries":null,"Warnings":[]}""")]
    [InlineData("""{"Format":"WinForge.Apps.v1","Entries":[null],"Warnings":[]}""")]
    [InlineData("""{"Format":"WinForge.Apps.v1","Entries":[],"Warnings":[null]}""")]
    [InlineData("""{"Format":"WinForge.Apps.v1","Entries":[],"Warnings":["\n"]}""")]
    [InlineData("""{"Format":"WinForge.Apps.v1","Entries":[],"Warnings":[],"Command":"dado-privado"}""")]
    [InlineData("""{"Format":"WinForge.Apps.v1","Entries":[],"Entr\u0069es":[],"Warnings":[]}""")]
    [InlineData("""{"Format":"WinForge.Apps.v1","Entries":[],"Warnings":[]}[]""")]
    [InlineData("""{"Format":"WinForge.Apps.v1","Entries":[[[[]]]],"Warnings":[]}""")]
    public async Task InvalidReportsAreRejectedWithoutEchoingUntrustedData(string json)
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Load(json));
        Assert.DoesNotContain("dado-privado", error.ToString());
    }

    [Theory]
    [InlineData("Win32", "appx")]
    [InlineData("Win32", "Appx")]
    [InlineData("Win32", "Provisioned")]
    [InlineData("Exemplo", "  ")]
    [InlineData("Exemplo", @"App\u0000")]
    [InlineData("Exemplo", @"App\uD800")]
    [InlineData("\"Identity\":\"\",", "")]
    [InlineData("\"Version\":\"\",", "")]
    [InlineData(",\"Publisher\":\"\"", "")]
    [InlineData("\"Version\":\"\"", "\"Version\":null")]
    [InlineData("\"Version\":\"\"", "\"Version\":1")]
    [InlineData("\"Name\":", "\"Name\":\"\",\"Name\":")]
    [InlineData("\"Name\":", "\"Command\":\"\",\"Name\":")]
    public async Task RejectsIncompleteAndAmbiguousEntries(string before, string after)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Load(Report(Entry.Replace(before, after))));
    }

    [Fact]
    public async Task EnforcesTextEntryAndWarningLimitsAtTheirBoundaries()
    {
        string name = new('á', 512);
        Assert.Equal(name, Assert.Single((await Load(Report(Entry.Replace("Exemplo", name)))).Entries).Name);
        await Assert.ThrowsAsync<InvalidDataException>(() => Load(Report(Entry.Replace("Exemplo", name + "a"))));
        string many = string.Join(',', Enumerable.Repeat(Entry, 16384));
        Assert.Equal(16384, (await Load(Report(many))).Entries.Count);
        await Assert.ThrowsAsync<InvalidDataException>(() => Load(Report(many + "," + Entry)));
        static string Warnings(int count) => JsonSerializer.Serialize(new
        {
            Format = "WinForge.Apps.v1", Entries = Array.Empty<object>(), Warnings = Enumerable.Repeat("Aviso", count)
        });
        Assert.Equal(32, (await Load(Warnings(32))).Warnings.Count);
        await Assert.ThrowsAsync<InvalidDataException>(() => Load(Warnings(33)));
    }

    [Fact]
    public async Task RejectsMalformedUtf8AndOversizedFilesAndHonorsCancellation()
    {
        var bytes = Encoding.UTF8.GetBytes(Report(Entry));
        bytes[Array.IndexOf(bytes, (byte)'x')] = 0xff;
        await File.WriteAllBytesAsync(path, bytes);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => InstalledAppReport.LoadAsync(path, default));
        Assert.Contains("UTF-8", error.Message);
        using (var file = File.OpenWrite(path)) file.SetLength(16 * 1024 * 1024 + 1);
        error = await Assert.ThrowsAsync<InvalidDataException>(() => InstalledAppReport.LoadAsync(path, default));
        Assert.Contains("16 MiB", error.Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InstalledAppReport.LoadAsync(path, new CancellationToken(true)));
    }

    public void Dispose() => File.Delete(path);
}
