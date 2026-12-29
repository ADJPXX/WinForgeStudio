using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WinForge.Core;

public static partial class Provision
{
    // Autorizar o destino ANTES da conexão, inclusive nos saltos intermediários.
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromMinutes(10) };
    private const string LocalFallback = "Confira a origem e importe um instalador local do fornecedor.";
    internal const long HttpsLimit = 200L * 1024 * 1024;
    internal const long WingetLimit = 1L << 30;

    private static string[] DownloadArgs(string source, string output)
    {
        string id = source[WingetPrefix.Length..];
        List<string> args =
        [
            "download", "--id", id, "--exact", "--source", "winget", "--architecture", "x64",
            "--disable-interactivity", "--skip-dependencies", "--download-directory", output
        ];
        if (id == "Brave.Brave") args.AddRange(["--scope", "machine"]);
        return args.ToArray();
    }

    // A chamada do PowerShell é fixa. Nomes de programas e argumentos da fila nunca chegam ao shell do host.
    private static async Task<string> RunDownloadTool(string path, string[] args, IProgress<string>? log, CancellationToken ct)
    {
        bool lookup = Path.GetFileName(path).Equals("powershell.exe", StringComparison.OrdinalIgnoreCase);
        var timeout = lookup ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(45);
        var result = await ProcessRunner.RunAsync(path, args, ct, timeout, (line, errors) =>
        {
            if (!errors && !string.IsNullOrWhiteSpace(line)) log?.Report(line.Trim());
        }, encoding: Encoding.UTF8, captureOutput: lookup).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new IOException($"Download indisponível (0x{result.ExitCode:X8}). Atualize o Instalador de Aplicativo e confira a fonte winget e seus termos. {LocalFallback} {result.StandardError}");
        return result.StandardOutput.Trim();
    }

    private static async Task<string> WingetPath(CancellationToken ct)
    {
        // Confere o local do aplicativo registrado em vez de procurar executáveis no PATH.
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        const string lookup = """
            [Console]::OutputEncoding = [Text.Encoding]::UTF8
            Import-Module "$PSHOME\Modules\Appx\Appx.psd1" -ErrorAction Stop
            (Appx\Get-AppxPackage -Name Microsoft.DesktopAppInstaller -ErrorAction Stop).InstallLocation
            """;
        var folder = await RunDownloadTool(shell, ["-NoProfile", "-NonInteractive", "-Command", lookup], null, ct);
        var trusted = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        if (!Path.IsPathFullyQualified(folder) ||
            !Regex.IsMatch(Path.GetRelativePath(trusted, folder), @"\AMicrosoft\.DesktopAppInstaller_[0-9.]+_(?:x64|arm64|x86)__8wekyb3d8bbwe\z", RegexOptions.IgnoreCase) ||
            !File.Exists(Path.Combine(folder, "winget.exe")))
            throw new IOException("WinGet não encontrado no pacote da Microsoft em WindowsApps. Atualize o Instalador de Aplicativo ou use um arquivo local.");
        return Path.Combine(folder, "winget.exe");
    }

    // Mesmo com --skip-dependencies, somente o instalador principal tem argumentos revisados.
    internal static string? CheckWingetOutput(string folder, bool complete, CancellationToken ct)
    {
        long size = 0;
        string? installer = null;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(folder));
        while (pending.TryPop(out var dir))
        {
            ct.ThrowIfCancellationRequested();
            using var parent = MediaPathLease.Folder(dir.FullName);
            foreach (var entry in dir.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                MediaPathLease.CheckEntry(entry.FullName, entry.Attributes);
                if (entry is DirectoryInfo child)
                {
                    pending.Push(child);
                    continue;
                }
                long bytes = ((FileInfo)entry).Length;
                if (bytes > WingetLimit - size)
                    throw new IOException("O download do WinGet ultrapassou o limite de 1 GiB. Escolha um instalador local.");
                size += bytes;
                if (!complete) continue;
                string ext = entry.Extension.ToLowerInvariant();
                if (ext is ".yaml" or ".yml") continue;
                if (ext is not (".msi" or ".exe") || installer != null || !MediaEngine.SamePath(dir.FullName, folder))
                    throw new InvalidDataException("O WinGet entregou dependências ou arquivos adicionais. Use instaladores locais e inclua os pré-requisitos primeiro.");
                if (bytes == 0) throw new InvalidDataException("O WinGet entregou um arquivo vazio. " + LocalFallback);
                installer = MediaEngine.ValidateMediaPath(entry.FullName);
            }
        }
        if (complete && installer == null)
            throw new InvalidDataException("O WinGet não entregou um EXE ou MSI. Use um instalador local.");
        return installer;
    }

    private static async Task<string> DownloadWingetAsync(Software app, string folder, string tool, IProgress<string> log,
        CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var download = RunDownloadTool(tool, DownloadArgs(app.Source, folder), log, stop.Token);
        while (!download.IsCompleted && await Task.WhenAny(download, Task.Delay(500)).ConfigureAwait(false) != download)
        {
            try { CheckWingetOutput(folder, complete: false, ct); }
            catch (Exception inspection)
            {
                stop.Cancel();
                // Não remover a pasta enquanto um processo ainda puder estar gravando nela.
                try { await download.ConfigureAwait(false); }
                catch (OperationCanceledException ex) when (stop.IsCancellationRequested)
                {
                    System.Diagnostics.Trace.TraceInformation("Download WinGet interrompido. {0}", ex.Message);
                }
                catch (Exception shutdown) { throw new AggregateException(inspection, shutdown); }
                throw;
            }
        }
        await download.ConfigureAwait(false);
        string installer = CheckWingetOutput(folder, complete: true, ct)!;
        log.Report($"{app.Name} • WinGet • {Path.GetFileName(installer)}");
        return installer;
    }

    private static async Task<string> DownloadAsync(Software app, string folder, string? winget, IProgress<string> log, CancellationToken ct)
    {
        if (!Catalog.Any(c => c.Source == app.Source && c.Sha256 == app.Sha256))
            throw new ArgumentException("Origem externa ao catálogo.");
        log.Report("Baixando " + app.Name);
        if (app.Source.StartsWith(WingetPrefix, StringComparison.Ordinal))
        {
            ArgumentNullException.ThrowIfNull(winget);
            return await DownloadWingetAsync(app, folder, winget, log, ct).ConfigureAwait(false);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        try { return await DownloadHttpsAsync(Client, app, folder, log, timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Tempo limite excedido ao baixar {app.Name}. Confira a conexão e tente novamente. {LocalFallback}", ex);
        }
    }

    private static bool PermittedDownload(string source, Uri target)
    {
        if (source is not (VcUrl or DxUrl) || target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort ||
            target.UserInfo.Length != 0 || target.Fragment.Length != 0) return false;
        if (target.GetLeftPart(UriPartial.Path) == source) return true;
        // O GitHub encaminha o ativo para sua CDN com uma URL assinada de curta duração.
        // A URL não vai para o log. O conteúdo precisa coincidir com a versão do catálogo.
        return source == VcUrl && target.IdnHost is "release-assets.githubusercontent.com" or
            "objects.githubusercontent.com" or "github-releases.githubusercontent.com";
    }

    internal static async Task<string> DownloadHttpsAsync(HttpClient client, Software app, string folder,
        IProgress<string> log, CancellationToken token)
    {
        try
        {
            var target = new Uri(app.Source);
            for (int redirects = 0; ; redirects++)
            {
                token.ThrowIfCancellationRequested();
                if (redirects > 4 || !PermittedDownload(app.Source, target))
                    throw new IOException($"Redirecionamento recusado para {app.Name}. O endereço ou a versão mudou. {LocalFallback}");
                using var response = await client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (response.Headers.Location is not { } location || !Uri.TryCreate(target, location, out var next))
                        throw new IOException($"Redirecionamento inválido para {app.Name}. {LocalFallback}");
                    target = next;
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new IOException($"HTTP {(int)response.StatusCode} ao baixar {app.Name}. O endereço pode ter mudado. {LocalFallback}");
                return await SaveHttpsResponseAsync(response, app, folder, log, token).ConfigureAwait(false);
            }
        }
        catch (HttpRequestException ex)
        {
            throw new IOException($"Falha de rede ao baixar {app.Name} ({ex.HttpRequestError}). Verifique a conexão. {LocalFallback}", ex);
        }
        catch (HttpIOException ex)
        {
            throw new IOException($"Transferência interrompida ao baixar {app.Name} ({ex.HttpRequestError}). {LocalFallback}", ex);
        }
    }

    private static async Task<string> SaveHttpsResponseAsync(HttpResponseMessage response, Software app, string folder,
        IProgress<string> log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string name = app.Name;
        if (response.Content.Headers.ContentRange != null)
            throw new IOException($"Resposta incompleta no download de {name}. {LocalFallback}");
        long? expected = response.Content.Headers.ContentLength;
        if (expected is > HttpsLimit or 0) throw new IOException($"Tamanho inesperado no download de {name}. {LocalFallback}");
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        // A pasta temporária pertence a StageAsync. Não publicar um .exe antes de validar todos os bytes.
        using var lease = MediaPathLease.Folder(folder);
        string partial = Path.Combine(folder, "download.part");
        try
        {
            await using var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
            await CopyHttpsAsync(input, output, app, expected, log, token).ConfigureAwait(false);
        }
        catch (IOException ex) when (ex is not HttpIOException)
        {
            throw new IOException($"Não foi possível concluir o download de {name}. {ex.Message} {LocalFallback}", ex);
        }
        token.ThrowIfCancellationRequested();
        string file = Path.Combine(folder, "download.exe");
        File.Move(partial, file, overwrite: false);
        return file;
    }

    private static async Task CopyHttpsAsync(Stream input, Stream output, Software app, long? expected,
        IProgress<string> log, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[131072];
        int next = 8;
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > HttpsLimit || expected.HasValue && output.Length + count > expected.Value)
                throw new IOException("Download maior que o esperado.");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            if (output.Length >= next * 1024L * 1024L)
            {
                log.Report($"{app.Name} • {next} MiB baixados");
                next += 8;
            }
        }
        token.ThrowIfCancellationRequested();
        if (output.Length == 0 || expected.HasValue && output.Length != expected.Value)
            throw new IOException($"Download incompleto. Recebidos {output.Length} bytes, previstos {expected}.");
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(app.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 divergente em {app.Name}. O arquivo está corrompido ou não corresponde à versão do catálogo. {LocalFallback}");
        log.Report($"{app.Name} • {output.Length} bytes verificados");
    }
}
