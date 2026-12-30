using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinForge.Core;

public static partial class Provision
{
    private sealed record Job(string Name, string Kind, string File, string Arguments, string Sha256);

    internal static bool IsQueueFile(string name)
    {
        int dot = name.IndexOf('.');
        return dot >= 3 && name.AsSpan(0, dot).IndexOfAnyExceptInRange('0', '9') < 0 && Supported(name);
    }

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

    internal static string DownloadedArguments(Software app, string extension, bool setupComplete)
    {
        var known = Catalog.Single(c => c.Source == app.Source);
        if (extension == ".exe") return app.Arguments;
        if (extension != ".msi") throw new InvalidDataException($"Formato inesperado no download de {app.Name}.");
        string flags = known.Arguments == app.Arguments ? MsiArgs : app.Arguments;
        ValidateInstallerFlags(app.Name, InstallerTokens(app.Name, flags, false), msi: true, setupComplete);
        return flags;
    }

    private static async Task<Job> StageAsync(Software app, string destination, int index, string? winget, bool setupComplete,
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
            else source = RequireLocal(source);
            using var sourceParent = MediaPathLease.Parent(source);
            ct.ThrowIfCancellationRequested();
            string ext = Path.GetExtension(source).ToLowerInvariant();
            string file = $"{index:D3}{ext}";
            string target = Path.Combine(destination, file);
            string flags = known != null ? DownloadedArguments(app, ext, setupComplete) : app.Arguments;
            const FileOptions mode = FileOptions.Asynchronous | FileOptions.SequentialScan;
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, mode);
            MediaPathLease.VerifyHandle(input.SafeFileHandle, source);
            log.Report($"Preparando {app.Name} → Setup\\Apps\\{file}");
            ct.ThrowIfCancellationRequested();
            await using var copy = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, mode);
            MediaPathLease.VerifyHandle(copy.SafeFileHandle, target);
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

    private static byte[] Encode(string content, Encoding encoding) =>
        [.. encoding.GetPreamble(), .. encoding.GetBytes(content)];

    private static async Task WriteNew(string path, byte[] content, CancellationToken ct)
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
                MediaPathLease.VerifyHandle(file.SafeFileHandle, pending);
                await file.WriteAsync(content, ct).ConfigureAwait(false);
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
        using var root = MediaPathLease.Folder(mediaRoot, out string directory);
        ValidateLayout(directory, arch, apps, hasQueue);
    }

    private static void ValidateLayout(string mediaRoot, string arch, IReadOnlyList<Software> apps, bool hasQueue)
    {
        if (Architecture(arch) != "amd64" && apps.Any(app => Catalog.Any(c => c.Source == app.Source)))
            throw new InvalidOperationException("Os downloads do catálogo são para Windows x64. Adicione instaladores locais compatíveis com a edição escolhida.");

        string sources = Path.Combine(mediaRoot, "sources");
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
    public static Task WriteAsync(string mediaRoot, SetupOptions o, string arch, IReadOnlyList<Software> apps,
        IReadOnlyList<string> commands, IProgress<string> progress, CancellationToken ct) =>
        StageMediaAsync(mediaRoot, o, arch, apps, commands, progress, ct);

    // As referências existem só durante a geração. Apenas os hashes dos instaladores vão ao relatório.
    internal static async Task<(IReadOnlyDictionary<string, string> FileHashes, Software[] Installers)> StageMediaAsync(
        string mediaRoot, SetupOptions o, string arch, IReadOnlyList<Software> selected,
        IReadOnlyList<string> commands, IProgress<string> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // O IProgress pode entregar notificações síncronas e alterar a fila do chamador.
        var apps = selected.ToArray();
        commands = commands.ToArray();
        Validate(o, apps, commands);
        bool hasQueue = commands.Count > 0 || apps.Length > 0;
        // As notificações podem provocar trocas de pasta durante a cópia. Proteger
        // a raiz antes de validá-la e os descendentes até a última publicação.
        using var root = MediaPathLease.Folder(mediaRoot, out string directory);
        ValidateLayout(directory, arch, apps, hasQueue);
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        async Task StoreAsync(string path, byte[] bytes)
        {
            await WriteNew(path, bytes, ct).ConfigureAwait(false);
            hashes.Add(Path.GetRelativePath(directory, path), Convert.ToHexString(SHA256.HashData(bytes)));
        }

        string oem = Path.Combine(directory, "sources", "$OEM$");
        string payload = Path.Combine(oem, "$1", "Setup", "Apps");
        string scripts = Path.Combine(oem, "$$", "Setup", "Scripts");
        string answer = Path.Combine(directory, "autounattend.xml");
        string complete = Path.Combine(scripts, "SetupComplete.cmd");
        bool setupComplete = o.SetupComplete, showProgress = o.ShowProgress, cleanup = o.CleanupInstallers;
        int timeout = TimeoutMinutes(o);
        var xml = Xml(o, arch, hasQueue, preview: false);
        if (hasQueue)
        {
            var jobs = new List<Job>();
            foreach (var command in commands)
                foreach (var step in command.Split(" && ", StringSplitOptions.None))
                    jobs.Add(new("Energia", "power", "", step["powercfg.exe ".Length..], ""));
            using var scriptsLease = MediaPathLease.Folder(scripts, create: true);
            using var payloadLease = apps.Length > 0 ? MediaPathLease.Folder(payload, create: true) : null;
            string? winget = null;
            for (int i = 0; i < apps.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report($"Programa {i + 1} de {apps.Length} • {apps[i].Name}");
                ct.ThrowIfCancellationRequested();
                if (apps[i].Source.StartsWith(WingetPrefix, StringComparison.Ordinal))
                    winget ??= await WingetPath(ct).ConfigureAwait(false);
                var job = await StageAsync(apps[i], payload, i + 1, winget, setupComplete, progress, ct).ConfigureAwait(false);
                jobs.Add(job);
                hashes.Add(Path.GetRelativePath(directory, Path.Combine(payload, job.File)), job.Sha256);
                // No WinGet o hash da versão entregue só é conhecido depois do download.
                apps[i] = apps[i] with { Sha256 = job.Sha256 };
            }

            // O JSON é lido como dados. Nenhum argumento ou nome de arquivo é interpolado no código.
            ct.ThrowIfCancellationRequested();
            var manifest = JsonSerializer.Serialize(new
            {
                Show = showProgress, TimeoutMinutes = timeout, Cleanup = cleanup, Jobs = jobs
            }, new JsonSerializerOptions { WriteIndented = true });
            // O marcador de retomada e o script devem identificar os mesmos bytes, inclusive o BOM.
            byte[] encoded = Encode(manifest, Encoding.UTF8);
            await StoreAsync(Path.Combine(scripts, "WinForge.json"), encoded).ConfigureAwait(false);
            await StoreAsync(Path.Combine(scripts, "WinForge.ps1"), Encode(QueueScript(encoded), Encoding.UTF8)).ConfigureAwait(false);
            if (setupComplete)
                await StoreAsync(complete, Encode("@echo off\r\n" + Runner + ScriptArg + "\r\nexit /b %ERRORLEVEL%\r\n", Encoding.ASCII)).ConfigureAwait(false);
            progress.Report(setupComplete ? "Fila em SetupComplete.cmd preparada." : "Fila preparada para o primeiro logon.");
        }
        if (xml.Length > 0)
        {
            ct.ThrowIfCancellationRequested();
            await StoreAsync(answer, Encode(xml, Encoding.UTF8)).ConfigureAwait(false);
            progress.Report("Autounattend.xml gravado na raiz da mídia.");
        }
        ct.ThrowIfCancellationRequested();
        return (hashes, apps);
    }

    private static string InstallerJobSource()
    {
        using var source = typeof(Provision).Assembly.GetManifestResourceStream("WinForge.InstallerJob.cs")
            ?? throw new InvalidDataException("O supervisor da fila não foi incluído no WinForge.");
        using var reader = new StreamReader(source, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string AllowedPowerOptions => string.Join(", ", new[]
    {
        WinForge.KnowledgeBase.Catalog.HibernateCommand, WinForge.KnowledgeBase.Catalog.PerformanceCommand
    }.SelectMany(command => command.Split(" && ")).Select(step => "'" + step["powercfg.exe ".Length..] + "'"));

    internal static string QueueScript(byte[] manifest) =>
        "$expectedPlan = '" + Convert.ToHexString(SHA256.HashData(manifest)) + "'\r\n" +
        """
        # Requer Windows PowerShell 5.1. A fila é sequencial. Uma falha impede iniciar dependentes.
        $ErrorActionPreference = 'Stop'
        Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1" -ErrorAction Stop
        Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1" -ErrorAction Stop
        $log = Join-Path $env:SystemRoot 'Temp\WinForge_Setup.log'
        $manifest = Join-Path $PSScriptRoot 'WinForge.json'
        $plan = $null
        $powerOptions = @(
        """ + "\n" + AllowedPowerOptions + "\n" + """
        )
        $bin = Join-Path $env:SystemRoot 'System32'
        $apps = Join-Path $env:SystemDrive 'Setup\Apps'
        function Assert-QueuePlan($value) {
            if ($value -isnot [pscustomobject] -or $value.Show -isnot [bool] -or $value.Cleanup -isnot [bool] -or
                ($value.TimeoutMinutes -isnot [int] -and $value.TimeoutMinutes -isnot [long]) -or
                $value.TimeoutMinutes -lt 1 -or $value.TimeoutMinutes -gt 360 -or
                $value.Jobs -isnot [array] -or $value.Jobs.Count -eq 0) {
                throw 'Manifesto inválido ou sem tarefas. Confira WinForge.json na mídia e gere a fila novamente.'
            }
            $position = 0
            foreach ($job in $value.Jobs) {
                $position++
                if ($job -isnot [pscustomobject] -or $job.Name -isnot [string] -or [string]::IsNullOrWhiteSpace($job.Name) -or
                    $job.Name -match '\p{Cc}' -or $job.Kind -isnot [string] -or $job.File -isnot [string] -or
                    $job.Arguments -isnot [string] -or $job.Sha256 -isnot [string]) {
                    throw "Dados inválidos na tarefa $position de WinForge.json."
                }
                if ($job.Kind -eq 'power') {
                    if ($job.File -ne '' -or $job.Sha256 -ne '' -or $job.Arguments -notin $powerOptions) {
                        throw "Ação de energia desconhecida na tarefa $position."
                    }
                    continue
                }
                $type = if ($job.Kind -eq 'directx') { 'exe' } else { $job.Kind }
                if ($job.File -notmatch '\A[0-9]{3,}\.(exe|msi|msix|bat|ps1)\z' -or
                    [IO.Path]::GetExtension($job.File) -ne ('.' + $type) -or $job.Sha256 -notmatch '\A[0-9A-Fa-f]{64}\z') {
                    throw "Arquivo, tipo ou SHA-256 inválido na tarefa $position de WinForge.json."
                }
            }
        }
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
            if ($writer) { $writer.WriteLine($line) }
            if (-not $script:mirrorFailed) {
                try {
                    $mirror = Join-Path $PSScriptRoot 'WinForge.log'
                    if (Test-Path -LiteralPath $mirror) { Assert-LocalPath $mirror }
                    Add-Content -LiteralPath $mirror -Value $line -Encoding UTF8 -ErrorAction Stop
                } catch {
                    $script:mirrorFailed = $true
                    $warning = "Não foi possível atualizar WinForge.log. Consulte o log principal. " + $_.Exception.GetType().Name
                    if ($writer) { $writer.WriteLine($warning) }
                    else { [Console]::Error.WriteLine($line) }
                    Write-Warning $warning
                }
            }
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
        $script:mirrorFailed = $false
        $writer = $null
        $guard = $null
        $mutex = $null
        $ownsMutex = $false
        try {
            # Não anexar dados elevados a um nome preexistente numa pasta compartilhada.
            if (Test-Path -LiteralPath $log) { $log = Join-Path $env:SystemRoot ("Temp\WinForge_Setup-" + [Guid]::NewGuid().ToString('N') + '.log') }
            $writer = [IO.StreamWriter]::new([IO.File]::Open($log,'CreateNew','Write','Read'),[Text.Encoding]::UTF8)
            $writer.AutoFlush = $true
            if (-not [IO.File]::Exists($manifest)) { throw 'WinForge.json ausente ou inacessível. Confira a mídia de instalação.' }
            Assert-LocalPath $manifest
            $inputFile = [IO.File]::OpenRead($manifest)
            try {
                $planId = (Get-FileHash -InputStream $inputFile -Algorithm SHA256).Hash
                if ($planId -cne $expectedPlan) {
                    throw 'SHA-256 de WinForge.json divergente. Restaure a fila da mídia original ou gere a ISO novamente.'
                }
                $inputFile.Position = 0
                $reader = [IO.StreamReader]::new($inputFile,[Text.UTF8Encoding]::new($false,$true))
                try {
                    # O erro bruto do conversor pode expor argumentos do instalador.
                    try { $plan = ConvertFrom-Json -InputObject $reader.ReadToEnd() -ErrorAction Stop }
                    catch { throw ("WinForge.json ilegível ou truncado. " + $_.Exception.GetType().Name) }
                } finally { $reader.Dispose() }
            } finally { $inputFile.Dispose() }
            Assert-QueuePlan $plan
            $state = Join-Path $PSScriptRoot ("WinForge-" + $planId)
            $guard = [IO.File]::Open("$state.lock",'OpenOrCreate','ReadWrite','None')
            Write-SetupLog "Plano $planId. Log em $log"
            Write-SetupLog "Resumo dos aplicativos por usuário, se configurado: $env:SystemRoot\Temp\WinForge_Apps_Summary*.log"
            $mutex = [Threading.Mutex]::new($false,'Local\WinForge-FirstSignIn-v1')
            try { $ownsMutex = $mutex.WaitOne(60000) }
            catch [Threading.AbandonedMutexException] {
                $ownsMutex = $true
                Write-SetupLog 'Uma operação do primeiro acesso foi interrompida. Confira o resumo de aplicativos.'
            }
            if (-not $ownsMutex) { throw 'Primeiro acesso ocupado por 60 s. Execute novamente WinForge.ps1 após concluir a outra operação.' }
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
