[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Release',
    [string]$Output = (Join-Path $PSScriptRoot 'artifacts\win-x64')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-WinForgeDotnet {
    param([Parameter(Mandatory)][string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) falhou com o codigo $LASTEXITCODE." }
}

if (-not [Environment]::Is64BitOperatingSystem -or $env:OS -ne 'Windows_NT') {
    throw 'Compile no Windows x64 com o SDK .NET 8 ou posterior.'
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Instale o SDK .NET 8 ou posterior.' }
$destination = [IO.Path]::GetFullPath($Output)
$previous = $env:DOTNET_ROLL_FORWARD
Push-Location -LiteralPath $PSScriptRoot
try {
    $common = @('-m:1','-nr:false','-p:UseSharedCompilation=false','--nologo')
    Invoke-WinForgeDotnet (@('restore','WinForgeStudio.sln') + $common)
    Invoke-WinForgeDotnet (@('build','WinForgeStudio.sln','-c',$Configuration,'--no-restore') + $common)
    # Permite executar o testhost em um runtime posterior quando o 8 nao esta instalado.
    $env:DOTNET_ROLL_FORWARD = 'Major'
    Invoke-WinForgeDotnet (@('test','WinForge.Tests\WinForge.Tests.csproj','-c',$Configuration,
        '--no-restore','--no-build','--logger','console;verbosity=normal',
        '--logger','trx;LogFileName=WinForge.trx','--results-directory',(Join-Path $PSScriptRoot 'artifacts\tests')) + $common)
    $env:DOTNET_ROLL_FORWARD = $previous
    # O pacote de fontes nao inclui .git. Use a mesma versao informativa ao publicar a partir dele.
    Invoke-WinForgeDotnet (@('publish','WinForge.UI\WinForge.UI.csproj','-c',$Configuration,
        '-r','win-x64','--self-contained','true','-o',$destination,
        '-p:IncludeSourceRevisionInInformationalVersion=false',
        '-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true','-p:PublishTrimmed=false','-p:DebugType=None',
        '-p:DebugSymbols=false') + $common)
    $exe = Join-Path $destination 'WinForge.Studio.exe'
    $digest = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    "$digest  WinForge.Studio.exe" | Set-Content -Encoding Ascii -LiteralPath "$exe.sha256"
    Write-Host "WinForge Studio: $exe"
    Write-Host "SHA-256: $digest"
}
finally {
    $env:DOTNET_ROLL_FORWARD = $previous
    Pop-Location
}
