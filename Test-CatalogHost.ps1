#requires -Version 7.4
<#
.SYNOPSIS
Compara as identidades do catálogo com os metadados locais do Windows em modo de leitura.
.DESCRIPTION
Ausência de um modelo, chave ou manifesto nesta máquina não comprova erro no catálogo.
A comparação não abre imagens, não testa a aplicação de uma política e não exige DISM.
.PARAMETER SomenteCatalogo
Confere a estrutura das fichas e conta as comparações previstas por ID, sem consultar
o Windows instalado. Nenhuma dessas contagens confirma presença ou efeito no destino.
.EXAMPLE
.\Test-CatalogHost.ps1 -SomenteCatalogo | Group-Object Tipo
#>
[CmdletBinding()]
param([switch]$SomenteCatalogo)
$ErrorActionPreference = 'Stop'
$policyPattern = '(^|\\)Policies\\'

function Test-WinForgeCatalog([object[]]$Entries) {
    if (-not $Entries.Count) { throw 'Catálogo vazio.' }
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $minimum = @{ Title=1; Category=1; Subcategory=1; WhatItDoes=65; Benefits=50; RisksAndDependencies=60 }
    $targets = @{
        Appx       = @('AppxProvisionedPackage', '\A[-A-Za-z0-9.]+_\*\z')
        Feature    = @('FeatureName', '\A[-A-Za-z0-9._]+\z')
        Capability = @('CapabilityName', '\A[-A-Za-z0-9.]+~~~(\{idioma\})?~(\d+(\.\d+){3})?\z')
        Package    = @('PackageName', '\A[-A-Za-z0-9._]+~\*\z')
    }
    foreach ($entry in $Entries) {
        $id = $entry.Id
        if ($id -isnot [string] -or $id -cnotmatch '\A[a-z][a-z0-9]*(-[a-z0-9]+)*\z' -or !$ids.Add($id)) {
            throw "ID inválido ou repetido no catálogo. $id"
        }
        foreach ($field in $minimum.Keys) {
            if ($entry.$field -isnot [string] -or $entry.$field.Trim().Length -lt $minimum[$field]) {
                throw "$id • $field ausente ou insuficiente."
            }
        }
        if ($entry.RiskLevel -cnotin 'Seguro','Moderado','AvancadoAgressivo' -or
            $entry.SupportedOS -isnot [array] -or !$entry.SupportedOS.Count -or
            @($entry.SupportedOS | Where-Object { $_ -cnotin 'Win10','Win11','Win11_24H2_Plus' }).Count -or
            $entry.SearchKeywords -isnot [array] -or $entry.SearchKeywords.Count -lt 4 -or
            @($entry.SearchKeywords | Where-Object { $_ -isnot [string] -or [string]::IsNullOrWhiteSpace($_) }).Count) {
            throw "$id • Confira risco, sistemas compatíveis e palavras-chave."
        }
        $action = $entry.TechnicalImplementation
        $kind = $action.Kind
        if ($kind -isnot [string] -or $kind -cnotin 'Registry','Service','PowerCfg','Appx','Feature','Capability','Package') {
            throw "$id • Tipo de ação técnica ausente ou desconhecido."
        }
        if ($targets.ContainsKey($kind)) {
            $field, $pattern = $targets[$kind]
            if ($action.$field -isnot [string] -or $action.$field -cnotmatch $pattern -or
                $action.$field -cne $action.DismIdentity) {
                throw "$id • Identidade DISM inconsistente em $field."
            }
        }
        $count = 0
        $reason = ''
        switch ($kind) {
            'Appx' { $reason = 'Requer o inventário de provisionamento da imagem.' }
            'Feature' { $reason = 'Requer a consulta de recursos da imagem.' }
            'PowerCfg' {
                if ($action.Command -isnot [string] -or $action.Command -notmatch '\Apowercfg\.exe /\S+') {
                    throw "$id • Comando de energia ausente ou inválido."
                }
                $reason = 'O script não executa comandos de energia.'
            }
            'Capability' { $count = 1 }
            'Package' { $count = 1 }
            'Service' {
                if ($action.Registry -isnot [array] -or $action.Registry.Count -ne 1) {
                    throw "$id • Ação de serviço ausente ou duplicada."
                }
                $edit = $action.Registry[0]
                if ($action.ServiceName -notmatch '\A[-A-Za-z0-9._]+\z' -or $action.Start -notin 2,3,4 -or
                    $edit.Hive -ne 'SYSTEM' -or $edit.Type -ne 'DWORD' -or
                    $edit.Subkey -ne "CurrentControlSet\Services\$($action.ServiceName)" -or $edit.ValueName -ne 'Start' -or
                    $edit.WhenEnabled.Operation -ne 'SetValue' -or $edit.WhenEnabled.Data -ne $action.Start) {
                    throw "$id • Inicialização de serviço inconsistente."
                }
                $count = 1
            }
            'Registry' {
                if ($action.Registry -isnot [array] -or !$action.Registry.Count) { throw "$id • Registro sem ações." }
                foreach ($edit in $action.Registry) {
                    if ($edit.Hive -cnotin 'SOFTWARE','SYSTEM','DEFAULT','NTUSER' -or
                        [string]::IsNullOrWhiteSpace($edit.Subkey) -or $edit.ValueName -isnot [string] -or
                        $edit.Type -cnotin 'DWORD','QWORD','String','ExpandString','Binary' -or
                        $edit.WhenEnabled.Operation -ne 'SetValue' -or $null -eq $edit.WhenEnabled.Data -or
                        $edit.WhenDisabled.Operation -notin 'SetValue','DeleteOverride','DeleteValue','RestoreOriginal' -or
                        ($edit.WhenDisabled.Operation -eq 'SetValue' -and $null -eq $edit.WhenDisabled.Data)) {
                        throw "$id • Ação incompleta de Registro."
                    }
                    if ($edit.Subkey -match $policyPattern) { $count++ }
                }
                if ($count -lt $action.Registry.Count) { $reason = 'Só valores sob Policies admitem comparação com ADMX.' }
            }
        }
        [pscustomobject]@{ Id=$id; Tipo=$kind; ComparacoesLocais=$count; Motivo=$reason }
    }
}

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

$entries = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Catalogo.json') -Raw | ConvertFrom-Json -NoEnumerate
if ($entries -isnot [array]) { throw 'O catálogo deve conter uma lista de fichas.' }
$coverage = @(Test-WinForgeCatalog $entries)
if ($SomenteCatalogo) { return $coverage }
if (-not $IsWindows) { throw 'Execute em Windows com PowerShell 7.4 ou posterior.' }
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
$manifests = @()
try {
    if (Test-Path -LiteralPath $cache -PathType Container) {
        $manifests = @(Get-ChildItem -LiteralPath $cache -Filter '*.mum' -File)
    }
} catch [System.Security.SecurityException], [UnauthorizedAccessException], [System.IO.IOException] {
    Write-Warning "Falha ao ler os metadados FoD. $($_.Exception.Message)"
}
if (!$manifests.Count) { Write-Warning 'Sem metadados FoD acessíveis. A comparação desses recursos ficou indeterminada.' }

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
                if ($edit.Subkey -notmatch $policyPattern) { continue }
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
            if (!$manifests.Count) {
                New-WinForgeResult $entry 'FoD' $id $null
                continue
            }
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
