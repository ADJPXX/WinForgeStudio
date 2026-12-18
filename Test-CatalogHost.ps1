#requires -Version 7.4
<#
.SYNOPSIS
Compara as identidades do catálogo com os metadados locais do Windows em modo de leitura.
.DESCRIPTION
Ausência de um modelo, chave ou manifesto nesta máquina não comprova erro no catálogo.
A comparação não abre imagens, não testa a aplicação de uma política e não exige DISM.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Execute em Windows com PowerShell 7.4 ou posterior.' }

function Read-WinForgeXml([string]$Path) {
    $document = [xml]::new()
    $document.XmlResolver = $null
    $document.Load($Path)
    return $document
}

function New-WinForgeResult($Entry, $Source, $Name, [Nullable[bool]]$Found) {
    [pscustomobject]@{
        Id = $Entry.Id
        Fonte = $Source
        Alvo = $Name
        Encontrado = $Found
    }
}

$entries = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Catalogo.json') -Raw | ConvertFrom-Json
$policies = @{}
foreach ($file in Get-ChildItem -LiteralPath "$env:windir\PolicyDefinitions" -Filter '*.admx' -File) {
    $xml = Read-WinForgeXml $file.FullName
    foreach ($policy in $xml.SelectNodes("//*[local-name()='policy']")) {
        foreach ($value in $policy.SelectNodes('descendant-or-self::*[@valueName]')) {
            $key = $value.GetAttribute('key')
            if (-not $key) { $key = $policy.GetAttribute('key') }
            $class = $policy.GetAttribute('class')
            $policies["$class|$key|$($value.GetAttribute('valueName'))"] = $true
        }
    }
}

$packages = (Get-ChildItem -LiteralPath "$env:windir\servicing\Packages" -Filter '*.mum' -File).BaseName
$cache = "$env:windir\servicing\InboxFodMetadataCache\metadata"
$manifests = if (Test-Path -LiteralPath $cache) { Get-ChildItem -LiteralPath $cache -Filter '*.mum' -File }

foreach ($entry in $entries) {
    $action = $entry.TechnicalImplementation
    switch ($action.Kind) {
        'Service' {
            $name = $action.ServiceName
            $key = $null
            try {
                $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SYSTEM\CurrentControlSet\Services\$name", $false)
                $match = $null -ne $key -and $key.GetValueNames() -contains 'Start' -and $key.GetValueKind('Start') -eq 'DWord'
                New-WinForgeResult $entry 'Serviço' $name $match
            } catch [System.Security.SecurityException], [UnauthorizedAccessException] {
                Write-Warning "A leitura do serviço $name não foi autorizada."
                New-WinForgeResult $entry 'Serviço' $name $null
            } finally { if ($key) { $key.Dispose() } }
        }
        'Registry' {
            foreach ($edit in $action.Registry) {
                if ($edit.Subkey -notmatch '(^|\\)Policies\\') { continue }
                $scope = if ($edit.Hive -eq 'NTUSER') { 'User' } else { 'Machine' }
                $key = if ($scope -eq 'User') { $edit.Subkey } else { "$($edit.Hive)\$($edit.Subkey)" }
                $name = "$key|$($edit.ValueName)"
                $match = $policies.ContainsKey("$scope|$name") -or $policies.ContainsKey("Both|$name")
                New-WinForgeResult $entry 'ADMX' "$scope|$name" $match
            }
        }
        'Package' {
            $patterns = @($action.PackageName)
            if ($action.VersionedPackageName) { $patterns += $action.VersionedPackageName }
            $match = $false
            foreach ($pattern in $patterns) {
                $prefix = [regex]::Escape($pattern.TrimEnd('*')).Replace([regex]::Escape('{revisao}'), '[0-9]+')
                if ($packages -match "^$prefix") { $match = $true; break }
            }
            New-WinForgeResult $entry 'CBS' ($patterns -join ' / ') $match
        }
        'Capability' {
            $id = $action.CapabilityName
            $name = $id.Split('~')[0]
            $match = $false
            foreach ($file in $manifests) {
                if (-not $file.Name.StartsWith("$name~", [StringComparison]::OrdinalIgnoreCase)) { continue }
                $xml = Read-WinForgeXml $file.FullName
                $identity = $xml.SelectSingleNode("//*[local-name()='declareCapability']//*[local-name()='capabilityIdentity']")
                if (-not $identity) { continue }
                $version = $identity.GetAttribute('version')
                if ($version -match '^\d+\.\d+$') { $version = "0.0.$version" }
                $lang = $identity.GetAttribute('language')
                if ($lang -and $id.Contains('{idioma}')) { $lang = '{idioma}' }
                $match = "$($identity.GetAttribute('name'))~~~$lang~$version" -eq $id
                if ($match) { break }
            }
            New-WinForgeResult $entry 'FoD' $id $match
        }
    }
}
