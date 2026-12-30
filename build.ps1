[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Release',
    [ValidateNotNullOrEmpty()]
    [string]$Output = (Join-Path $PSScriptRoot 'artifacts\win-x64')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# O Windows PowerShell iniciado pelo pwsh pode herdar caminhos de modulos de outra versao.
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1" -ErrorAction Stop
}

function Invoke-WinForgeDotnet {
    param([Parameter(Mandatory)][string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) falhou com o codigo $LASTEXITCODE." }
}

if (-not [Environment]::Is64BitOperatingSystem -or $env:OS -ne 'Windows_NT') {
    throw 'Compile no Windows x64 com o SDK .NET 8 ou posterior.'
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Instale o SDK .NET 8 ou posterior.' }
# O diretorio do processo pode diferir da localizacao atual do PowerShell.
$provider = $drive = $null
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath(
    $Output, [ref]$provider, [ref]$drive)
if ($provider.Name -ne 'FileSystem') { throw 'Output exige um caminho do sistema de arquivos.' }
$previous = $env:DOTNET_ROLL_FORWARD
Push-Location -LiteralPath $PSScriptRoot
try {
    $common = @('-m:1','-nr:false','-p:UseSharedCompilation=false','--nologo')
    Invoke-WinForgeDotnet (@('restore','WinForgeStudio.sln') + $common)
    Invoke-WinForgeDotnet (@('build','WinForgeStudio.sln','-c',$Configuration,'--no-restore') + $common)
    # O SDK da maquina pode ser mais novo. O testhost leva o runtime .NET 8 x64 da aplicacao.
    $env:DOTNET_ROLL_FORWARD = $null
    # Um testhost sem testes descobertos pode devolver codigo zero. Exigir o TRX desta execucao.
    $results = Join-Path $PSScriptRoot 'artifacts\tests'
    $testName = 'WinForge-' + [Guid]::NewGuid().ToString('N') + '.trx'
    $current = Join-Path $results $testName
    Invoke-WinForgeDotnet (@('test','WinForge.Tests\WinForge.Tests.csproj','-c',$Configuration,
        '-r','win-x64','-p:SelfContained=true','--logger','console;verbosity=normal',
        '--logger',"trx;LogFileName=$testName",'--results-directory',$results) + $common)
    if (-not [IO.File]::Exists($current)) { throw "Relatorio TRX ausente nesta execucao. $current" }
    $reader = [Xml.XmlReader]::Create($current)
    try {
        $document = [Xml.XmlDocument]::new()
        $document.XmlResolver = $null
        $document.Load($reader)
    } finally { $reader.Dispose() }
    $summary = $document.TestRun.ResultSummary
    $counters = $summary.Counters
    $passed = [int]$counters.passed
    if ($summary.outcome -cne 'Completed' -or $passed -lt 1 -or [int]$counters.failed -ne 0 -or
        [int]$counters.executed -ne $passed -or [int]$counters.total -ne $passed -or
        $document.SelectNodes("/*[local-name()='TestRun']/*[local-name()='Results']/*[local-name()='UnitTestResult' and @outcome='Passed']").Count -ne $passed) {
        throw "Relatorio TRX sem aprovacao de todos os testes. $current"
    }
    # Manter o caminho documentado somente para uma suite completa.
    $latest = Join-Path $results 'WinForge.trx'
    if ([IO.File]::Exists($latest)) { [IO.File]::Replace($current, $latest, [NullString]::Value) }
    else { [IO.File]::Move($current, $latest) }
    $env:DOTNET_ROLL_FORWARD = $previous
    Invoke-WinForgeDotnet @('run','--project','tools\WinForge.HandleCheck\WinForge.HandleCheck.csproj',
        '-c',$Configuration,'--no-build','--no-restore','--','--quick')
    # O pacote de fontes nao inclui .git. Use a mesma versao informativa ao publicar a partir dele.
    Invoke-WinForgeDotnet (@('publish','WinForge.UI\WinForge.UI.csproj','-c',$Configuration,
        '-r','win-x64','--self-contained','true','-o',$destination,
        '-p:IncludeSourceRevisionInInformationalVersion=false',
        '-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true','-p:PublishTrimmed=false','-p:DebugType=None',
        '-p:DebugSymbols=false') + $common)
    $exe = Join-Path $destination 'WinForge.Studio.exe'
    $digest = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    $checksums = @("$exe.sha256", (Join-Path $destination 'SHA256SUMS.txt'))
    "$digest  WinForge.Studio.exe" | Set-Content -Encoding Ascii -LiteralPath $checksums
    Write-Host "WinForge Studio: $exe"
    Write-Host "SHA-256: $digest"
}
finally {
    $env:DOTNET_ROLL_FORWARD = $previous
    Pop-Location
}
