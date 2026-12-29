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
            var manifest = JsonSerializer.Serialize(new
            {
                Show = showProgress, TimeoutMinutes = TimeoutMinutes(o), Cleanup = o.CleanupInstallers, Jobs = jobs
            }, new JsonSerializerOptions { WriteIndented = true });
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

    private static string InstallerJobSource()
    {
        using var source = typeof(Provision).Assembly.GetManifestResourceStream("WinForge.InstallerJob.cs")
            ?? throw new InvalidDataException("O supervisor da fila não foi incluído no WinForge.");
        using var reader = new StreamReader(source, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    internal static string QueueScript =>
        """
        # Requer Windows PowerShell 5.1. A fila é sequencial. Uma falha impede iniciar dependentes.
        $ErrorActionPreference = 'Stop'
        Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1" -ErrorAction Stop
        Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1" -ErrorAction Stop
        $log = Join-Path $env:SystemRoot 'Temp\WinForge_Setup.log'
        $manifest = Join-Path $PSScriptRoot 'WinForge.json'
        $planId = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash
        $state = Join-Path $PSScriptRoot ("WinForge-" + $planId)
        $bin = Join-Path $env:SystemRoot 'System32'
        $apps = Join-Path $env:SystemDrive 'Setup\Apps'
        $plan = Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json
        function Assert-LocalPath([string]$file) {
            $path = $file
            while ($path) {
                if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) {
                    throw "Destino redirecionado. $path"
                }
                $path = [IO.Path]::GetDirectoryName($path)
            }
        }
        function Write-SetupLog([string]$message) {
            $line = "{0:s} {1}" -f (Get-Date), $message
            Add-Content -LiteralPath (Join-Path $PSScriptRoot 'WinForge.log') -Value $line -Encoding UTF8
            if ($writer) { $writer.WriteLine($line) }
            if ($plan.Show) { Write-Host $message }
        }
        function Invoke-Installer([string]$program, [string]$flags, [bool]$msix = $false) {
            # Compilar só ao executar a primeira etapa. Se a política proibir Add-Type, falhar
            # sem iniciar um instalador que ficaria fora do controle da fila.
            if (-not ('WinForge.Setup.InstallerJob' -as [type])) {
                Add-Type -TypeDefinition @'
        """ + "\n" + InstallerJobSource() + "\n" + """
        '@ -Language CSharp -ErrorAction Stop
            }
            if ($msix) {
                if ($program -notmatch '\A[A-Za-z]:\\Setup\\Apps\\[0-9]{3,}\.msix\z') { throw 'Caminho MSIX inválido.' }
                $flags = '-NoProfile -NonInteractive -Command "$ErrorActionPreference = ''Stop''; Import-Module ($PSHOME + ''\Modules\Appx\Appx.psd1''); Appx\Add-AppxPackage -Path ''' + $program + ''' -ErrorAction Stop"'
                $program = Join-Path $PSHOME 'powershell.exe'
            }
            $remaining = [long]$plan.TimeoutMinutes * 60000 - $timer.ElapsedMilliseconds
            if ($remaining -lt 1) { throw 'Prazo esgotado antes de iniciar o instalador.' }
            $code = [WinForge.Setup.InstallerJob]::Run($program,$flags,$PSScriptRoot,[int]$remaining)
            Write-SetupLog "Código de retorno $code"
            if ($code -eq 3010) { Write-SetupLog 'Reinicialização pendente após o término da instalação.' }
            elseif ($code -ne 0) { throw "Falha no instalador, código $code." }
        }
        $index = 0
        $writer = $null
        $guard = $null
        $mutex = $null
        $ownsMutex = $false
        try {
            $guard = [IO.File]::Open("$state.lock",'OpenOrCreate','ReadWrite','None')
            # Não anexar dados elevados a um nome preexistente numa pasta compartilhada.
            if (Test-Path -LiteralPath $log) { $log = Join-Path $env:SystemRoot ("Temp\WinForge_Setup-" + [Guid]::NewGuid().ToString('N') + '.log') }
            $writer = [IO.StreamWriter]::new([IO.File]::Open($log,'CreateNew','Write','Read'),[Text.Encoding]::UTF8)
            $writer.AutoFlush = $true
            Write-SetupLog "Plano $planId. Log em $log"
            Write-SetupLog "Resumo dos aplicativos por usuário, se configurado: $env:SystemRoot\Temp\WinForge_Apps_Summary*.log"
            $mutex = [Threading.Mutex]::new($false,'Local\WinForge-FirstSignIn-v1')
            try { $ownsMutex = $mutex.WaitOne(60000) }
            catch [Threading.AbandonedMutexException] {
                $ownsMutex = $true
                Write-SetupLog 'Uma operação do primeiro acesso foi interrompida. Confira o resumo de aplicativos.'
            }
            if (-not $ownsMutex) { throw 'Primeiro acesso ocupado por 60 s. Execute novamente WinForge.ps1 após concluir a outra operação.' }
            if ($plan.TimeoutMinutes -lt 1 -or $plan.TimeoutMinutes -gt 360) { throw 'Prazo inválido.' }
            foreach ($item in $plan.Jobs) {
                $index++
                $timer = [Diagnostics.Stopwatch]::StartNew()
                $done = "$state-$index.done"
                if ([IO.File]::Exists($done) -and [IO.File]::ReadAllText($done) -eq $planId) {
                    Write-SetupLog "Etapa $index já concluída."
                    continue
                }
                $title = "[$index/$($plan.Jobs.Count)] $($item.Name)"
                Write-SetupLog $title
                if ($plan.Show) {
                    Write-Progress -Activity 'WinForge Studio' -Status $title -PercentComplete (100 * ($index - 1) / $plan.Jobs.Count)
                }
                $flags = [string]$item.Arguments
                if ($item.Kind -eq 'power') {
                    Invoke-Installer (Join-Path $bin 'powercfg.exe') $flags
                    [IO.File]::WriteAllText($done,$planId)
                    continue
                }
                if ($item.File -notmatch '\A[0-9]{3,}\.(exe|msi|msix|bat|ps1)\z') { throw 'Nome inválido no manifesto.' }
                $extension = [IO.Path]::GetExtension($item.File)
                if (($item.Kind -eq 'directx' -and $extension -ne '.exe') -or
                    ($item.Kind -ne 'directx' -and $extension -ne ('.' + $item.Kind))) {
                    throw 'A extensão do arquivo diverge do tipo de instalador.'
                }
                $source = Join-Path $apps $item.File
                Assert-LocalPath $source
                $handle = [IO.File]::OpenRead($source)
                try {
                    if ((Get-FileHash -InputStream $handle -Algorithm SHA256).Hash -ne $item.Sha256) {
                        throw 'A validação SHA-256 falhou.'
                    }
                    switch ($item.Kind) {
                        'exe'  { Invoke-Installer $source $flags }
                        'msi'  { Invoke-Installer (Join-Path $bin 'msiexec.exe') ('/i "{0}" {1}' -f $source, $flags) }
                        'msix' { Invoke-Installer $source '' $true }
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
                [IO.File]::WriteAllText($done,$planId)
            }
            if ($plan.Cleanup) {
                foreach ($item in $plan.Jobs) {
                    if ($item.Kind -eq 'power') { continue }
                    if ($item.File -notmatch '\A[0-9]{3,}\.(exe|msi|msix|bat|ps1)\z') { throw 'Nome inválido para limpeza.' }
                    $source = Join-Path $apps $item.File
                    if (-not [IO.File]::Exists($source)) { continue }
                    Assert-LocalPath $source
                    if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $item.Sha256) {
                        throw "O arquivo $source mudou e foi preservado."
                    }
                    [IO.File]::Delete($source)
                    Write-SetupLog "Cópia removida após verificação. $source"
                }
            }
            if ($plan.Show) { Write-Progress -Activity 'WinForge Studio' -Completed }
            Write-SetupLog 'Fila concluída.'
            exit 0
        } catch {
            Write-SetupLog ("Fila parada na etapa $index. " + $_.Exception.Message)
            exit 1
        } finally {
            try {
                try { if ($ownsMutex) { $mutex.ReleaseMutex() } }
                finally { if ($mutex) { $mutex.Dispose() } }
            } finally {
                try { if ($writer) { $writer.Dispose() } }
                finally { if ($guard) { $guard.Dispose() } }
            }
        }
        """;
}
