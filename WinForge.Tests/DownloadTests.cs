using System.Net;
using System.Security.Cryptography;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class DownloadTests : IDisposable
{
    private static readonly Software Vc = Provision.Catalog.Single(app => app.Name == "Visual C++ AIO");
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("WinForge-HTTPS-");
    private readonly Log log = new();

    public void Dispose() => folder.Delete(true);

    private sealed class Log : IProgress<string>
    {
        public List<string> Lines { get; } = [];
        public void Report(string value) => Lines.Add(value);
    }

    // Transporte local. Cada resposta passa pelo mesmo HttpClient e gravador usados pelo catálogo.
    private sealed class Transport(Func<Uri, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(reply(request.RequestUri!));
        }
    }

    private static HttpResponseMessage Redirect(string address) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(address) } };

    private async Task<string> Download(Transport transport, Software app, CancellationToken token = default)
    {
        using var client = new HttpClient(transport);
        return await Provision.DownloadHttpsAsync(client, app, folder.FullName, log, token);
    }

    [Fact]
    public async Task SignedCdnResponseMustMatchPinnedBytesAndKeepQueryOutOfLog()
    {
        byte[] payload = new byte[160_000];
        payload[^1] = 9;
        var app = Vc with { Sha256 = Convert.ToHexString(SHA256.HashData(payload)) };
        var transport = new Transport(uri => uri.Host == "github.com"
            ? Redirect("https://release-assets.githubusercontent.com/asset?sig=segredo")
            : new(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
        string file = await Download(transport, app);
        Assert.Equal(payload, await File.ReadAllBytesAsync(file));
        Assert.Equal(2, transport.Requests.Count);
        Assert.Contains(log.Lines, line => line.Contains("160000 bytes"));
        Assert.DoesNotContain(log.Lines, line => line.Contains("segredo"));
        Assert.Single(folder.GetFiles());
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com.invalid/asset")]
    [InlineData("https://github.com@release-assets.githubusercontent.com/asset")]
    [InlineData("http://release-assets.githubusercontent.com/asset")]
    [InlineData("https://release-assets.githubusercontent.com:444/asset")]
    [InlineData("https://github.com/abbodi1406/vcredist/releases/latest/download/dist.exe")]
    public async Task RejectsChangedVersionOrUntrustedHopBeforeSecondRequest(string target)
    {
        var transport = new Transport(_ => Redirect(target));
        var error = await Assert.ThrowsAsync<IOException>(() => Download(transport, Vc));
        Assert.Single(transport.Requests);
        Assert.Contains("Redirecionamento recusado", error.Message);
        Assert.Contains("instalador local", error.Message);
        Assert.Empty(folder.GetFiles());
    }

    [Fact]
    public async Task ChangedFileAtSameUrlDoesNotReachTheInstallerQueue()
    {
        var transport = new Transport(_ => new(HttpStatusCode.OK) { Content = new StringContent("versão inesperada") });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Download(transport, Vc));
        Assert.Contains("SHA-256", error.Message);
        Assert.Contains("versão", error.Message);
        Assert.Contains("instalador local", error.Message);
        Assert.Empty(folder.GetFiles("*.exe"));
    }

    [Fact]
    public async Task MissingAssetAndNetworkFailureExplainTheLocalAlternative()
    {
        var missing = new Transport(_ => new(HttpStatusCode.NotFound));
        var failure = await Assert.ThrowsAsync<IOException>(() => Download(missing, Vc));
        Assert.Contains("HTTP 404", failure.Message);
        Assert.Contains("instalador local", failure.Message);
        var offline = new Transport(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError));
        failure = await Assert.ThrowsAsync<IOException>(() => Download(offline, Vc));
        Assert.IsType<HttpRequestException>(failure.InnerException);
        Assert.Contains("instalador local", failure.Message);
        Assert.Empty(folder.GetFiles());
    }

    [Fact]
    public async Task RejectsTruncationEvenWhenReceivedBytesMatchTheDigest()
    {
        byte[] bytes = [1, 2, 3];
        var app = Vc with { Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) };
        var transport = new Transport(_ => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes) { Headers = { ContentLength = 4 } }
        });
        var error = await Assert.ThrowsAsync<IOException>(() => Download(transport, app));
        Assert.Contains("incompleto", error.Message);
        Assert.Contains("instalador local", error.Message);
        Assert.Empty(folder.GetFiles("*.exe"));
    }

    private sealed class InterruptStream(CancellationTokenSource interrupt) : MemoryStream(new byte[160_000])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position > 0) interrupt.Cancel();
            token.ThrowIfCancellationRequested();
            return base.ReadAsync(buffer, token);
        }
    }

    [Fact]
    public async Task MidStreamCancellationPreservesCancellationAndReleasesPartialFile()
    {
        using var cancel = new CancellationTokenSource();
        using var input = new InterruptStream(cancel);
        var transport = new Transport(_ => new(HttpStatusCode.OK) { Content = new StreamContent(input) });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Download(transport, Vc, cancel.Token));
        Assert.True(cancel.IsCancellationRequested);
        Assert.False(input.CanRead);
        Assert.Empty(folder.GetFiles("*.exe"));
        var partial = Assert.Single(folder.GetFiles("*.part"));
        using var reopened = partial.Open(FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.InRange(reopened.Length, 1L, 159999L);
    }
}
