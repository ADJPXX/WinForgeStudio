#requires -Version 7.4
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location -LiteralPath $PSScriptRoot
try {
    $project = 'WinForge.KnowledgeBase'
    & dotnet build $project -c Release -m:1 -nr:false -p:UseSharedCompilation=false --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar a base de conhecimento.' }
    $dll = Join-Path $PSScriptRoot "$project\bin\Release\net8.0-windows\$project.dll"
    $ctx = [System.Runtime.Loader.AssemblyLoadContext]::new("WinForgeExport", $true)
    try {
        # Carregar em memória libera o arquivo para compilar e publicar na mesma sessão.
        $stream = [IO.MemoryStream]::new([IO.File]::ReadAllBytes($dll), $false)
        try { $assembly = $ctx.LoadFromStream($stream) }
        finally { $stream.Dispose() }
        $catalog = $assembly.GetType('WinForge.KnowledgeBase.Catalog', $true)
        $json = $catalog.GetMethod('ExportJson').Invoke($null, $null)
        $records = $json | ConvertFrom-Json -Depth 32
        $target = Join-Path $PSScriptRoot 'Catalogo.json'
        [IO.File]::WriteAllText($target, $json + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
        Write-Host "$($records.Count) fichas em $target"
    }
    finally { $ctx.Unload() }
}
finally { Pop-Location }
