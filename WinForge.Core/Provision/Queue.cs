using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinForge.Core;

public static partial class Provision
{
    private sealed record Job(string Name, string Kind, string File, string Arguments, string Sha256);

    // O hash é calculado sobre os mesmos blocos enviados à cópia, sem reler instaladores de vários GB.
    private static async Task<string> CopyWithHashAsync(Stream input, Stream output, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) != 0)
            {
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
            await output.FlushAsync(ct).ConfigureAwait(false);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private static async Task<Job> StageAsync(Software app, string destination, int index, string? winget,
        IProgress<string> log, CancellationToken ct)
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
                source = await DownloadAsync(app, temp, winget, log, ct).ConfigureAwait(false);
            }
            else RequireLocal(source);
            ct.ThrowIfCancellationRequested();
            string ext = Path.GetExtension(source).ToLowerInvariant();
            string file = $"{index:D3}{ext}";
            string target = Path.Combine(destination, file);
            string flags = known != null && ext == ".msi" && known.Arguments == app.Arguments ? MsiArgs : app.Arguments;
            log.Report($"Preparando {app.Name} → Setup\\Apps\\{file}");
            ct.ThrowIfCancellationRequested();
            const FileOptions mode = FileOptions.Asynchronous | FileOptions.SequentialScan;
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, mode);
            await using var copy = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, mode);
            string sha = await CopyWithHashAsync(input, copy, ct).ConfigureAwait(false);
            if (copy.Length == 0 || copy.Length != input.Length ||
                (app.Sha256.Length > 0 && !sha.Equals(app.Sha256, StringComparison.OrdinalIgnoreCase)))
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
        ct.ThrowIfCancellationRequested();
        // Nunca publicar um XML de instalação incompleto ou um script truncado.
        var pending = Path.Combine(Path.GetDirectoryName(path)!, $".winforge-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            await using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                created = true;
                await using var writer = new StreamWriter(file, encoding);
                await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(pending, path, overwrite: false);
        }
        catch (Exception error) when (created)
        {
            await Failure.CleanupAsync(error, () => Failure.RetrySharingAsync(() => File.Delete(pending))).ConfigureAwait(false);
            throw;
        }
    }

    // Valida a origem antes do DISM e revalida a cópia imediatamente antes de gravá-la.
    internal static void ValidateMedia(string mediaRoot, string arch, IReadOnlyList<Software> apps, bool hasQueue)
    {
        if (Architecture(arch) != "amd64" && apps.Any(app => Catalog.Any(c => c.Source == app.Source)))
            throw new InvalidOperationException("Os downloads do catálogo são para Windows x64. Adicione instaladores locais compatíveis com a edição escolhida.");

        mediaRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mediaRoot));
        string sources = Path.Combine(mediaRoot, "sources");
        if (File.GetAttributes(mediaRoot).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("A raiz da mídia não pode ser um link.");
        if (!Directory.Exists(sources)) throw new DirectoryNotFoundException("A mídia precisa de uma pasta sources.");
        string oem = Path.Combine(sources, "$OEM$");
        string payload = Path.Combine(oem, "$1", "Setup", "Apps");
        string scripts = Path.Combine(oem, "$$", "Setup", "Scripts");
        string panther = Path.Combine(oem, "$$", "Panther");
        // Não consultar um descendente de um diretório redirecionado.
        foreach (string leaf in new[] { payload, scripts, Path.Combine(panther, "Unattend") })
        {
            string dir = mediaRoot;
            foreach (string part in Path.GetRelativePath(mediaRoot, leaf).Split(Path.DirectorySeparatorChar))
            {
                dir = Path.Combine(dir, part);
                if (!Path.Exists(dir)) break;
                var attributes = File.GetAttributes(dir);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("O destino de provisionamento não pode conter links.");
                if (hasQueue && !attributes.HasFlag(FileAttributes.Directory))
                    throw new IOException($"Há um arquivo no lugar de uma pasta de provisionamento. Confira {dir}.");
            }
        }
        if (Path.Exists(Path.Combine(mediaRoot, "autounattend.xml")) ||
            Path.Exists(Path.Combine(mediaRoot, "unattend.xml")) ||
            Path.Exists(Path.Combine(sources, "unattend.xml")) ||
            Path.Exists(Path.Combine(scripts, "SetupComplete.cmd")) ||
            Path.Exists(Path.Combine(panther, "unattend.xml")) ||
            Path.Exists(Path.Combine(panther, "Unattend", "unattend.xml")))
            throw new IOException("A ISO já contém automação de instalação. Escolha uma mídia original sem respostas ou scripts preexistentes.");
        if (hasQueue && (Path.Exists(payload) ||
            Path.Exists(Path.Combine(scripts, "WinForge.json")) || Path.Exists(Path.Combine(scripts, "WinForge.ps1"))))
            throw new IOException("A mídia já contém arquivos reservados à fila do WinForge. Escolha uma mídia original sem scripts ou programas preexistentes.");
    }

    /// <summary>Trabalha em cópia descartável da mídia. Uma falha aborta a publicação da ISO.</summary>
    public static async Task WriteAsync(string mediaRoot, SetupOptions o, string arch, IReadOnlyList<Software> apps,
        IReadOnlyList<string> commands, IProgress<string> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // O IProgress pode entregar notificações síncronas e alterar a fila do chamador.
        apps = apps.ToArray();
        commands = commands.ToArray();
        Validate(o, apps, commands);
        bool hasQueue = commands.Count > 0 || apps.Count > 0;
        ValidateMedia(mediaRoot, arch, apps, hasQueue);
        string oem = Path.Combine(mediaRoot, "sources", "$OEM$");
        string payload = Path.Combine(oem, "$1", "Setup", "Apps");
        string scripts = Path.Combine(oem, "$$", "Setup", "Scripts");
        string answer = Path.Combine(mediaRoot, "autounattend.xml");
        string complete = Path.Combine(scripts, "SetupComplete.cmd");
        bool setupComplete = o.SetupComplete, showProgress = o.ShowProgress;
        var xml = Xml(o, arch, hasQueue, preview: false);
        if (hasQueue)
        {
            var jobs = new List<Job>();
            foreach (var command in commands)
                foreach (var step in command.Split(" && ", StringSplitOptions.None))
                    jobs.Add(new("Energia", "power", "", step["powercfg.exe ".Length..], ""));
            if (apps.Count > 0) Directory.CreateDirectory(payload);
            string? winget = null;
            for (int i = 0; i < apps.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report($"Programa {i + 1} de {apps.Count} • {apps[i].Name}");
                ct.ThrowIfCancellationRequested();
                if (apps[i].Source.StartsWith(WingetPrefix, StringComparison.Ordinal))
                    winget ??= await WingetPath(ct).ConfigureAwait(false);
                jobs.Add(await StageAsync(apps[i], payload, i + 1, winget, progress, ct).ConfigureAwait(false));
            }

            // O JSON é lido como dados. Nenhum argumento ou nome de arquivo é interpolado no código.
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(scripts);
            var manifest = JsonSerializer.Serialize(new { Show = showProgress, Jobs = jobs }, new JsonSerializerOptions { WriteIndented = true });
            await WriteNew(Path.Combine(scripts, "WinForge.json"), manifest, Encoding.UTF8, ct).ConfigureAwait(false);
            await WriteNew(Path.Combine(scripts, "WinForge.ps1"), QueueScript, Encoding.UTF8, ct).ConfigureAwait(false);
            if (setupComplete)
                await WriteNew(complete, "@echo off\r\n" + Runner + ScriptArg + "\r\nexit /b %ERRORLEVEL%\r\n", Encoding.ASCII, ct).ConfigureAwait(false);
            progress.Report(setupComplete ? "Fila em SetupComplete.cmd preparada." : "Fila preparada para o primeiro logon.");
        }
        if (xml.Length > 0)
        {
            ct.ThrowIfCancellationRequested();
            await WriteNew(answer, xml, Encoding.UTF8, ct).ConfigureAwait(false);
            progress.Report("Autounattend.xml gravado na raiz da mídia.");
        }
        ct.ThrowIfCancellationRequested();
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
            try {
                Write-SetupLog "Código de retorno $($proc.ExitCode)"
                if ($proc.ExitCode -eq 3010) { Write-SetupLog 'Reinicialização pendente após o término da instalação.' }
                elseif ($proc.ExitCode -ne 0) { throw "Falha no instalador, código $($proc.ExitCode)." }
            }
            finally { $proc.Dispose() }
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
                if ($item.File -notmatch '\A[0-9]{3,}\.(exe|msi|msix|bat|ps1)\z') { throw 'Nome inválido no manifesto.' }
                $extension = [IO.Path]::GetExtension($item.File)
                if (($item.Kind -eq 'directx' -and $extension -ne '.exe') -or
                    ($item.Kind -ne 'directx' -and $extension -ne ('.' + $item.Kind))) {
                    throw 'A extensão do arquivo diverge do tipo de instalador.'
                }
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
