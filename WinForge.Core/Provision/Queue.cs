using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinForge.Core;

public static partial class Provision
{
    private sealed record Job(string Name, string Kind, string File, string Arguments, string Sha256);

    private static async Task<Job> StageAsync(Software app, string destination, int index, IProgress<string> log, CancellationToken ct)
    {
        var known = Catalog.SingleOrDefault(c => c.Source == app.Source);
        string? temp = null;
        Exception? failure = null;
        try
        {
            string source = app.Source;
            if (known != null)
            {
                temp = Path.Combine(destination, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);
                source = await DownloadAsync(app, temp, log, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            string ext = Path.GetExtension(source).ToLowerInvariant();
            string file = $"{index:D3}{ext}";
            string target = Path.Combine(destination, file);
            string flags = known != null && ext == ".msi" && known.Arguments == app.Arguments ? MsiArgs : app.Arguments;
            log.Report($"Preparando {app.Name} → Setup\\Apps\\{file}");
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
            await using var copy = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, true);
            await input.CopyToAsync(copy, ct).ConfigureAwait(false);
            copy.Position = 0;
            string sha = Convert.ToHexString(await SHA256.HashDataAsync(copy, ct).ConfigureAwait(false));
            if (copy.Length == 0 || (app.Sha256.Length > 0 && !sha.Equals(app.Sha256, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Falha de integridade em {app.Name}. Confira o arquivo e a versão esperada.");
            log.Report($"{app.Name} • SHA-256 {sha}");
            return new(app.Name, app.Source == DxUrl ? "directx" : ext[1..], file, flags, sha);
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            if (temp != null)
                await Failure.CleanupAsync(failure, () => Failure.RetrySharingAsync(() =>
                    TemporaryTree.Delete(destination, temp))).ConfigureAwait(false);
        }
    }

    private static async Task WriteNew(string path, string content, Encoding encoding, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        await using var writer = new StreamWriter(file, encoding);
        await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
    }

    /// <summary>Trabalha em cópia descartável da mídia. Uma falha aborta a publicação da ISO.</summary>
    public static async Task WriteAsync(string mediaRoot, SetupOptions o, string arch, IReadOnlyList<Software> apps,
        IReadOnlyList<string> commands, IProgress<string> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Validate(o, apps, commands);
        bool hasQueue = commands.Count > 0 || apps.Count > 0;
        if (Architecture(arch) != "amd64" && apps.Any(app => Catalog.Any(c => c.Source == app.Source)))
            throw new InvalidOperationException("Os downloads do catálogo são para Windows x64. Adicione instaladores locais compatíveis com a edição escolhida.");

        string sources = Path.Combine(mediaRoot, "sources");
        if (!Directory.Exists(sources)) throw new DirectoryNotFoundException("A mídia precisa de uma pasta sources.");
        string oem = Path.Combine(sources, "$OEM$");
        string payload = Path.Combine(oem, "$1", "Setup", "Apps");
        string scripts = Path.Combine(oem, "$$", "Setup", "Scripts");
        string answer = Path.Combine(mediaRoot, "autounattend.xml");
        string complete = Path.Combine(scripts, "SetupComplete.cmd");
        foreach (string leaf in new[] { payload, scripts })
            for (var dir = new DirectoryInfo(leaf); dir != null; dir = dir.Parent)
            {
                if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("O destino de provisionamento não pode conter links.");
                if (dir.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mediaRoot)), StringComparison.OrdinalIgnoreCase)) break;
            }
        if (File.Exists(answer) || File.Exists(complete) || File.Exists(Path.Combine(sources, "unattend.xml")))
            throw new IOException("A ISO já contém automação de instalação. Escolha uma mídia original sem respostas ou scripts preexistentes.");

        var xml = Xml(o, arch, hasQueue, preview: false);
        if (hasQueue)
        {
            if (Directory.Exists(payload))
                throw new IOException(@"A mídia já contém sources\$OEM$\$1\Setup\Apps. Evite misturar filas de instalação.");
            var jobs = new List<Job>();
            foreach (var command in commands)
                foreach (var step in command.Split(" && ", StringSplitOptions.None))
                    jobs.Add(new("Energia", "power", "", step["powercfg.exe ".Length..], ""));
            if (apps.Count > 0) Directory.CreateDirectory(payload);
            for (int i = 0; i < apps.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report($"Programa {i + 1} de {apps.Count} • {apps[i].Name}");
                jobs.Add(await StageAsync(apps[i], payload, i + 1, progress, ct).ConfigureAwait(false));
            }

            // O JSON é lido como dados. Nenhum argumento ou nome de arquivo é interpolado no código.
            Directory.CreateDirectory(scripts);
            var manifest = JsonSerializer.Serialize(new { Show = o.ShowProgress, Jobs = jobs }, new JsonSerializerOptions { WriteIndented = true });
            await WriteNew(Path.Combine(scripts, "WinForge.json"), manifest, Encoding.UTF8, ct).ConfigureAwait(false);
            await WriteNew(Path.Combine(scripts, "WinForge.ps1"), QueueScript, Encoding.UTF8, ct).ConfigureAwait(false);
            if (o.SetupComplete)
                await WriteNew(complete, "@echo off\r\n" + Runner + ScriptArg + "\r\nexit /b %ERRORLEVEL%\r\n", Encoding.ASCII, ct).ConfigureAwait(false);
            progress.Report(o.SetupComplete ? "Fila em SetupComplete.cmd preparada." : "Fila preparada para o primeiro logon.");
        }
        if (xml.Length > 0)
        {
            await WriteNew(answer, xml, Encoding.UTF8, ct).ConfigureAwait(false);
            progress.Report("Autounattend.xml gravado na raiz da mídia.");
        }
    }

    internal const string QueueScript = """
        # Requer Windows PowerShell 5.1. A fila é sequencial. Uma falha impede iniciar dependentes.
        $ErrorActionPreference = 'Stop'
        $log = Join-Path $PSScriptRoot 'WinForge.log'
        $bin = Join-Path $env:SystemRoot 'System32'
        $apps = Join-Path $env:SystemDrive 'Setup\Apps'
        $plan = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'WinForge.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        function Write-SetupLog([string]$message) {
            Add-Content -LiteralPath $log -Value ("{0:s} {1}" -f (Get-Date), $message) -Encoding UTF8
            if ($plan.Show) { Write-Host $message }
        }
        function Invoke-Installer([string]$program, [string]$flags) {
            $parameters = @{FilePath=$program; PassThru=$true; Wait=$true; WorkingDirectory=$PSScriptRoot}
            if ($flags) { $parameters.ArgumentList = $flags }
            $proc = Start-Process @parameters
            Write-SetupLog "Código de retorno $($proc.ExitCode)"
            if ($proc.ExitCode -eq 3010) { Write-SetupLog 'Reinicialização pendente após o término da instalação.' }
            elseif ($proc.ExitCode -ne 0) { throw "Falha no instalador, código $($proc.ExitCode)." }
        }
        $index = 0
        try {
            foreach ($item in $plan.Jobs) {
                $index++
                $title = "[$index/$($plan.Jobs.Count)] $($item.Name)"
                Write-SetupLog $title
                if ($plan.Show) {
                    Write-Progress -Activity 'WinForge Studio' -Status $title -PercentComplete (100 * ($index - 1) / $plan.Jobs.Count)
                }
                $flags = [string]$item.Arguments
                if ($item.Kind -eq 'power') {
                    Invoke-Installer (Join-Path $bin 'powercfg.exe') $flags
                    continue
                }
                if ($item.File -notmatch '^\d{3,}\.(exe|msi|msix|bat|ps1)$') { throw 'Nome inválido no manifesto.' }
                $source = Join-Path $apps $item.File
                $handle = [IO.File]::OpenRead($source)
                try {
                    if ((Get-FileHash -InputStream $handle -Algorithm SHA256).Hash -ne $item.Sha256) {
                        throw 'A validação SHA-256 falhou.'
                    }
                    switch ($item.Kind) {
                        'exe'  { Invoke-Installer $source $flags }
                        'msi'  { Invoke-Installer (Join-Path $bin 'msiexec.exe') ('/i "{0}" {1}' -f $source, $flags) }
                        'msix' { Add-AppxPackage -Path $source -ErrorAction Stop }
                        'ps1'  { Invoke-Installer (Join-Path $bin 'WindowsPowerShell\v1.0\powershell.exe') ('-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "{0}" {1}' -f $source, $flags) }
                        'bat'  { Invoke-Installer (Join-Path $bin 'cmd.exe') ('/d /s /c ""{0}" {1}"' -f $source, $flags) }
                        'directx' {
                            $dx = Join-Path $PSScriptRoot ([Guid]::NewGuid().ToString("N"))
                            New-Item -Path $dx -ItemType Directory | Out-Null
                            try {
                                Invoke-Installer $source ('/Q /T:"{0}"' -f $dx)
                                Invoke-Installer (Join-Path $dx 'DXSETUP.exe') $flags
                            }
                            finally { Remove-Item -LiteralPath $dx -Recurse -Force }
                        }
                        default { throw 'Tipo de instalador inválido.' }
                    }
                }
                finally { $handle.Dispose() }
            }
            if ($plan.Show) { Write-Progress -Activity 'WinForge Studio' -Completed }
            Write-SetupLog 'Fila concluída.'
            exit 0
        } catch {
            Write-SetupLog ("Fila parada na etapa $index. " + $_.Exception.Message)
            exit 1
        }
        """;
}
