using System.Text;
using System.Text.RegularExpressions;

namespace WinForge.Core;

public static partial class Provision
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(10) };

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
            throw new IOException($"Download indisponível (0x{result.ExitCode:X8}). Atualize o Instalador de Aplicativo e confira a fonte winget e seus termos. {result.StandardError}");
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

    private static async Task<string> DownloadAsync(Software app, string folder, string? winget, IProgress<string> log, CancellationToken ct)
    {
        if (!Catalog.Any(c => c.Source == app.Source && c.Sha256 == app.Sha256))
            throw new ArgumentException("Origem externa ao catálogo.");
        log.Report("Baixando " + app.Name);
        if (app.Source.StartsWith(WingetPrefix, StringComparison.Ordinal))
        {
            ArgumentNullException.ThrowIfNull(winget);
            await RunDownloadTool(winget, DownloadArgs(app.Source, folder), log, ct).ConfigureAwait(false);
            string[] files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint
            }).Where(p => Path.GetExtension(p).ToLowerInvariant() is ".msi" or ".exe").ToArray();
            if (files.Length != 1) throw new IOException($"O WinGet não entregou um único EXE ou MSI para {app.Name}. Use um instalador local.");
            return files[0];
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        try { return await DownloadHttpsAsync(app, folder, log, timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Tempo limite excedido ao baixar {app.Name}. Confira a conexão e tente novamente.", ex);
        }
    }

    private static async Task<string> DownloadHttpsAsync(Software app, string folder, IProgress<string> log, CancellationToken token)
    {
        const long limit = 200L * 1024 * 1024;
        using var response = await Client.GetAsync(app.Source, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new IOException("O servidor de download não usou HTTPS.");
        long? expected = response.Content.Headers.ContentLength;
        if (expected is > limit or 0) throw new IOException($"Tamanho inesperado no download de {app.Name}.");
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        string file = Path.Combine(folder, "download.exe");
        await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
        var buffer = new byte[131072];
        int next = 8;
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > limit) throw new IOException("Download maior que o esperado.");
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            if (output.Length >= next * 1024L * 1024L)
            {
                log.Report($"{app.Name} • {next} MiB baixados");
                next += 8;
            }
        }
        if (output.Length == 0 || expected.HasValue && output.Length != expected.Value)
            throw new IOException($"Download incompleto de {app.Name}.");
        return file;
    }
}
