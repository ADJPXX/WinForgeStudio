#requires -Version 5.1
<#
.SYNOPSIS
Cria um relatório local dos aplicativos disponíveis na conta atual.
.DESCRIPTION
Execute no Windows instalado, de preferência na VM de teste após entrar na conta.
A elevação é opcional e permite consultar também o provisionamento do Windows.
Inclui dependências Appx e itens do Iniciar, que podem ser apenas atalhos.
Os nomes vêm dos próprios aplicativos. Revise o arquivo antes de compartilhá-lo.
.PARAMETER Output
Novo arquivo de destino. Por padrão, grava WinForge.apps.json ao lado do script.
.EXAMPLE
.\Export-WinForgeApps.ps1 -Output .\Teste.apps.json
#>
[CmdletBinding()]
param([ValidateNotNullOrEmpty()][string] $Output = (Join-Path $PSScriptRoot 'WinForge.apps.json'))

$ErrorActionPreference = 'Stop'
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if (Test-Path -LiteralPath $destination) {
    throw 'O destino já existe. Escolha um arquivo novo com -Output.'
}

$entries = [System.Collections.Generic.List[object]]::new()
$seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$warnings = [System.Collections.Generic.List[string]]::new()

function Add-WinForgeWarning([string] $Message) {
    if ($warnings.Count -lt 32 -and -not $warnings.Contains($Message)) {
        $warnings.Add($Message)
    }
}

function Get-WinForgeText($Value) {
    if ($Value -isnot [string]) { return '' }
    $text = $Value.Trim()
    # Não transportar caminhos, endereços, variáveis, identificadores de conta ou comandos.
    if ($text.Length -gt 512 -or $text -match '[\p{Cc}\p{Cf}\p{Zl}\p{Zp}\\/@|<>"%]' -or
        $text -match '[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]' -or
        $text -match '(?i)\bS-1-\d+-\d+|(?:^|\s)(?:cmd|powershell|pwsh|msiexec|wscript|cscript)(?:\.exe)?\s|\.(?:exe|cmd|bat|ps1)\s|(?:^|\s)--?\w') {
        Add-WinForgeWarning 'Alguns textos foram omitidos por privacidade, formato inválido ou excesso de caracteres.'
        return ''
    }
    return $text
}

function Add-WinForgeEntry([string] $Kind, $Name, [string] $Identity, $Version, $Publisher) {
    $label = Get-WinForgeText $Name
    if (-not $label) { return }
    if ($Kind -eq 'Appx' -or $Kind -eq 'Provisioned') {
        if ($Identity -notmatch '\A[A-Za-z0-9][A-Za-z0-9.-]{2,49}\z') {
            Add-WinForgeWarning 'Pacotes sem uma identidade Appx válida foram ignorados.'
            return
        }
        if ($Publisher -notmatch '\A[A-Za-z0-9]{13}\z') { $Publisher = '' }
    } elseif ($Kind -eq 'Start' -and $Identity -and
              ($Identity -notmatch '\A[A-Za-z0-9._!{}-]{1,512}\z' -or $Identity -match '\bS-1-\d+-\d+')) {
        $Identity = ''
        Add-WinForgeWarning 'Alguns atalhos do Iniciar aparecem apenas pelo nome para preservar a privacidade.'
    }

    $item = [ordered]@{
        Kind = $Kind
        Name = $label
        Identity = [string]$Identity
        Version = Get-WinForgeText $Version
        Publisher = Get-WinForgeText $Publisher
    }
    # As visualizações do Registro podem coincidir. Preserve origens, versões e publicadores distintos.
    $key = $item.Values -join [char]31
    if ($seen.Contains($key)) { return }
    if ($entries.Count -ge 16384) {
        Add-WinForgeWarning 'O limite de 16384 entradas foi atingido. O relatório está incompleto.'
        return
    }
    [void] $seen.Add($key)
    $entries.Add($item)
}

function Test-WinForgeAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $principal = [Security.Principal.WindowsPrincipal]::new($identity)
        return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } finally { $identity.Dispose() }
}

function Open-WinForgeUninstallKey([Microsoft.Win32.RegistryHive] $Hive, [Microsoft.Win32.RegistryView] $View) {
    $root = [Microsoft.Win32.RegistryKey]::OpenBaseKey($Hive, $View)
    try {
        return $root.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', $false)
    } finally { $root.Dispose() }
}

function Read-WinForgeDesktopApps($Hive, $View) {
    $uninstall = Open-WinForgeUninstallKey $Hive $View
    if ($null -eq $uninstall) { return }
    try {
        $options = [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames
        foreach ($id in $uninstall.GetSubKeyNames()) {
            $key = $null
            try {
                $key = $uninstall.OpenSubKey($id, $false)
                if ($null -eq $key) { continue }
                $name = $key.GetValue('DisplayName', '', $options)
                if (-not $name) { continue }
                $version = $key.GetValue('DisplayVersion', '', $options)
                $publisher = $key.GetValue('Publisher', '', $options)
                Add-WinForgeEntry 'Win32' $name '' $version $publisher
            } catch {
                Add-WinForgeWarning 'Alguns programas de desktop não puderam ser consultados.'
            } finally {
                if ($null -ne $key) { $key.Dispose() }
            }
        }
    } finally { $uninstall.Dispose() }
}

try {
    try {
        $packages = Get-AppxPackage -PackageTypeFilter Main,Framework,Resource,Bundle,Xap,Optional -ErrorAction Stop
    } catch [System.Management.Automation.ParameterBindingException] {
        Add-WinForgeWarning 'Esta versão do Windows não aceita todos os tipos de pacote Appx. A consulta usou os tipos compatíveis.'
        $packages = Get-AppxPackage -PackageTypeFilter Main,Framework,Resource,Bundle -ErrorAction Stop
    }
    foreach ($package in $packages) {
        Add-WinForgeEntry 'Appx' $package.Name $package.Name ([string]$package.Version) $package.PublisherId
    }
} catch {
    Add-WinForgeWarning 'Não foi possível concluir a consulta aos pacotes Appx da conta atual.'
}

try {
    if (Test-WinForgeAdministrator) {
        Get-AppxProvisionedPackage -Online -ErrorAction Stop | ForEach-Object {
            $parts = ([string]$_.PackageName).Split('_')
            $name = if ($parts.Length -eq 5) { $parts[0] } else { $_.DisplayName }
            $publisher = if ($parts.Length -eq 5) { $parts[4] } else { '' }
            Add-WinForgeEntry 'Provisioned' $name $name ([string]$_.Version) $publisher
        }
    } else {
        Add-WinForgeWarning 'A consulta aos pacotes provisionados requer execução como administrador e foi ignorada.'
    }
} catch {
    Add-WinForgeWarning 'Não foi possível concluir a consulta aos pacotes provisionados do Windows.'
}

try {
    Get-StartApps -ErrorAction Stop | ForEach-Object {
        Add-WinForgeEntry 'Start' $_.Name $_.AppID '' ''
    }
} catch {
    Add-WinForgeWarning 'Não foi possível concluir a consulta aos itens do menu Iniciar.'
}

$views = if ([Environment]::Is64BitOperatingSystem) { 'Registry64', 'Registry32' } else { 'Registry32' }
foreach ($hive in 'LocalMachine', 'CurrentUser') {
    foreach ($view in $views) {
        try { Read-WinForgeDesktopApps $hive $view }
        catch { Add-WinForgeWarning 'Uma das listas de programas de desktop não pôde ser consultada.' }
    }
}

$report = [ordered]@{
    Format = 'WinForge.Apps.v1'
    Entries = $entries.ToArray()
    Warnings = $warnings.ToArray()
}
$json = ConvertTo-Json -InputObject $report -Depth 4 -Compress
$bytes = [Text.UTF8Encoding]::new($false, $true).GetBytes($json)
if ($bytes.Length -gt 16MB) { throw 'O relatório excederia o limite de 16 MiB do WinForge. Nenhum arquivo foi criado.' }

# CreateNew impede sobrescrita mesmo que o destino surja durante a coleta.
$stream = [IO.File]::Open($destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try { $stream.Write($bytes, 0, $bytes.Length) }
finally { $stream.Dispose() }
Write-Host "Relatório salvo com $($entries.Count) entradas e $($warnings.Count) avisos."
