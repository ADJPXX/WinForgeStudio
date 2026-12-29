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
    Invoke-WinForgeDotnet (@('test','WinForge.Tests\WinForge.Tests.csproj','-c',$Configuration,
        '-r','win-x64','-p:SelfContained=true','--logger','console;verbosity=normal',
        '--logger','trx;LogFileName=WinForge.trx','--results-directory',(Join-Path $PSScriptRoot 'artifacts\tests')) + $common)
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
