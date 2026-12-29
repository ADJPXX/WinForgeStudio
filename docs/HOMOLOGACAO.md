# Homologação em VM • WinForge Studio

**Ensaio de 29/12/2026.** A [validação da versão corrigida](../VALIDACAO.md#estado-atual) registra as duas instalações da Pro 26300.9457. A mídia manual iniciou o Windows Setup em português em BIOS legado e em UEFI com Secure Boot. Foram duas instalações completas em UEFI. O ensaio em BIOS terminou na seleção de idioma.

## Roteiro para uma nova execução autorizada

Nenhum dos procedimentos elevados abaixo integra a compilação. Faça a preparação em uma VM de manutenção descartável, sem acesso a discos físicos do usuário. Faça o boot em outra VM descartável com um único disco virtual vazio. Não conecte a ISO com resposta automática a um PC em uso.

## Ambiente e material

Use uma cópia autorizada da mídia pt-BR x64 `Windows11_Client_x64_pt-br_26300_9457.iso`, Windows 11 Pro, compilação 26300.9457. A entrada do laboratório teve SHA-256 D9AC87C1E9E47E0EB34EED443E5691C31781074E67608A51AEE50D7C7039F684. Confira a procedência separadamente. Repetir separadamente com mídia oficial 26100.x e 26200.x. Registrar o hash de origem, a versão do DISM, a edição, o índice e a arquitetura em cada ensaio. Não inferir o índice a partir do nome da ISO.

Usar o mesmo caminho de repositório em um volume **NTFS da VM** com espaço para as cópias, o trabalho e as saídas. O volume E: do ensaio automatizado era ReFS. Não alterar o formato do disco do usuário. Usar Windows x64 atualizado com DISM compatível, conta de laboratório e um ponto de restauração da VM antes de iniciar. Manter o ADK opcional na VM de comparação. Não usar senha real, perfil pessoal ou pastas sincronizadas.

### 1. Preparar uma execução nova

Apenas na VM de manutenção, em PowerShell elevado, após autorização e conferência das somas. O laboratório recebe previamente uma cópia em `artifacts\lab-entrada`. O código interrompe a execução em erro de ferramenta nativa.

```powershell
$ErrorActionPreference = 'Stop'
$repo = 'E:\Repositories\C#\WinForgeStudio'
$exe = Join-Path $repo 'artifacts\win-x64\WinForge.Studio.exe'
$base = Join-Path $repo 'artifacts\lab-entrada\Windows11_Client_x64_pt-br_26300_9457.iso'
if (([IO.DriveInfo]::new('E')).DriveFormat -ne 'NTFS') { throw 'Use a VM de laboratório NTFS.' }
$lab = Join-Path $repo ('artifacts\lab-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $lab
'entrada','trabalho','saida','split','verificacao' | ForEach-Object {
    $null = New-Item -ItemType Directory -Path (Join-Path $lab $_)
}
$src = Join-Path $lab 'entrada\original-copia.iso'
$origem = (Get-FileHash -LiteralPath $base).Hash
Copy-Item -LiteralPath $base -Destination $src
if ((Get-FileHash -LiteralPath $src).Hash -ne $origem) { throw 'Cópia divergente.' }
Get-FileHash -LiteralPath $exe, $src
function Invoke-LabDism {
    & "$env:SystemRoot\System32\dism.exe" /English @args
    if ($LASTEXITCODE -ne 0) { throw "DISM encerrou com código $LASTEXITCODE." }
}
Invoke-LabDism /Get-MountedImageInfo
Start-Process -FilePath $exe -Verb RunAs
```

No WinForge, selecionar `$lab\trabalho` em **Pasta de trabalho** e reabrir o executável com o último comando. Confirmar a subpasta reservada, espaço e ausência de sobreposição. Abrir `$src`, selecionar Pro pelos metadados e executar **Conferir apps**. Cancelar durante uma montagem e depois durante uma alteração em cópia separada. Repetir com a recuperação ligada e desligada. Em uma execução distinta, interromper a aplicação pela VM ao atingir uma montagem ativa. Após cada tentativa, executar `Invoke-LabDism /Get-MountedImageInfo` e conferir o log, os processos da sessão e o diário. Reabrir, usar **Limpar agora** e repetir a consulta. Qualquer montagem externa ou divergência impede a exclusão. Não fazer limpeza global do DISM.

Em **Resíduos → Atualizar**, registrar volume, tamanho, total e bloqueios. Se sobrar um WinSxS legítimo isolado pelo aplicativo, confirmar procedência e ausência da montagem. Testar cancelamento antes da exclusão e a confirmação individual com dupla verificação. Não forjar marcadores, não remover bloqueios de hardlinks ou junções. Se não houver resíduo real, anotar o caso como pendente. Com a VM desligada, uma segunda unidade virtual removível permite testar a preferência indisponível e a preservação das sessões da pasta padrão.

### 2. Gerar e comparar as mídias

Na interface, carregar a cópia do perfil de seis aplicativos, marcar explicitamente **Ativar remoção completa (3 ações)** do OneDrive e conferir o plano. Incluir um instalador MSI de laboratório assinado e conhecido com hash conferido. Usar conta local descartável. Conferir o aviso de escopo com Pro principal e outra edição mantida. Fazer execuções separadas, sempre partindo da cópia original, registrando os logs e os arquivos `.report.json`.

| Saída em `$lab\saida` | Escolhas |
| --- | --- |
| `pro.iso` | IMAPI2, WIM, sem divisão, UEFI, fila no primeiro logon, automação GPT apenas para o disco virtual 0 com dupla confirmação no WinForge |
| `fat32.iso` | IMAPI2, divisão SWM ativada, ESD desmarcado, WIM acima de 4 GiB |
| `adk.iso` | Oscdimg quando instalado, comparar UEFI sem prompt e comportamento da fila em SetupComplete |
| `manual.iso` | Particionamento manual, sem apagamento, para teste de boot BIOS e UEFI |

O índice 1 de saída é a edição principal. A outra deve conservar o conteúdo offline original, com XML, boot.wim e fila da mídia compartilhados. No relatório conferir operações aplicadas e ignoradas, durações, bytes, gravador e eventual repetição. Confirmar que os dados de conta não aparecem no relatório ou na prévia. Não imprimir o XML inteiro.

### 3. Reabrir, conferir hashes e separar SWM

Usar a mesma sessão de laboratório. Cada montagem temporária deve ser exclusiva. Havendo erro ao desmontar, preservar a VM para diagnóstico e interromper o ensaio.

```powershell
function Read-LabIso([string]$iso, [scriptblock]$check) {
    if ((Get-DiskImage -ImagePath $iso).Attached) { throw 'A ISO já estava montada.' }
    $disk = Mount-DiskImage -ImagePath $iso -Access ReadOnly -PassThru
    try {
        $volume = @($disk | Get-Volume)
        if ($volume.Count -ne 1 -or !$volume[0].DriveLetter) { throw 'Volume inesperado.' }
        & $check ($volume[0].DriveLetter + ':\')
    } finally { Dismount-DiskImage -ImagePath $iso }
}
function Read-LabWim([string]$wim, [int]$index, [scriptblock]$check) {
    $mnt = Join-Path $lab ('verificacao\' + [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $mnt
    Invoke-LabDism /Mount-Image "/ImageFile:$wim" "/Index:$index" "/MountDir:$mnt" /ReadOnly
    try { & $check $mnt }
    finally { Invoke-LabDism /Unmount-Image "/MountDir:$mnt" /Discard }
}
$pro = Join-Path $lab 'saida\pro.iso'
Get-ChildItem (Join-Path $lab 'saida') -Filter *.iso | Get-FileHash
Read-LabIso $pro {
    param($dvd)
    $install = Join-Path $dvd 'sources\install.wim'
    $boot = Join-Path $dvd 'sources\boot.wim'
    Invoke-LabDism /Get-ImageInfo "/ImageFile:$install"
    Invoke-LabDism /Get-ImageInfo "/ImageFile:$boot"
    Get-FileHash -LiteralPath $install, $boot, (Join-Path $dvd 'sources\$OEM$\$$\Setup\Scripts\WinForge.ps1')
    Get-ChildItem -LiteralPath (Join-Path $dvd 'sources\$OEM$\$1\Setup\Apps') -File | Get-FileHash
    [xml]$answer = Get-Content -LiteralPath (Join-Path $dvd 'autounattend.xml') -Raw
    $answer.SelectNodes("//*[local-name()='InstallTo']/* | //*[local-name()='InstallFrom']/*[local-name()='MetaData']/*") |
        ForEach-Object { $_.LocalName + ' ' + $_.InnerText }
    if (!$answer.SelectSingleNode("//*[local-name()='Path' and contains(.,'WinForge-Partition.cmd')]")) { throw 'Plano ausente.' }
    Invoke-LabDism /Split-Image "/ImageFile:$install" "/SWMFile:$lab\split\install.swm" /FileSize:3800 /CheckIntegrity
    Read-LabWim $install 1 {
        param($img)
        Invoke-LabDism "/Image:$img" /Get-ProvisionedAppxPackages
        'System32','SysWOW64' | ForEach-Object {
            if (Test-Path -LiteralPath "$img\Windows\$_\OneDriveSetup.exe") { throw "Instalador restante em $_." }
        }
        Get-FileHash -LiteralPath "$img\Windows\WinForge\FirstSignInApps.ps1"
        Copy-Item -LiteralPath "$img\Windows\System32\config\SOFTWARE" -Destination "$lab\verificacao\SOFTWARE"
        Copy-Item -LiteralPath "$img\Users\Default\NTUSER.DAT" -Destination "$lab\verificacao\NTUSER.DAT"
    }
}
```

Confirmar a ausência de `Microsoft.OneDriveSync` e das famílias selecionadas que existiam no inventário. Para o boot, informar o índice de **Microsoft Windows Setup** lido acima. Para os SWM, comparar o conteúdo aplicado no diretório novo da VM. A divisão de controle e a da segunda geração podem produzir bytes diferentes.

```powershell
$setupIndex = [int](Read-Host 'Índice de Microsoft Windows Setup confirmado no boot.wim')
if ($setupIndex -lt 1) { throw 'Índice inválido.' }
Read-LabIso $pro {
    param($dvd)
    Read-LabWim "$dvd\sources\boot.wim" $setupIndex {
        param($img)
        Get-FileHash -LiteralPath "$img\Windows\System32\WinForge-Partition.cmd"
        Get-Content -LiteralPath "$img\Windows\System32\WinForge-Partition.txt"
    }
}
Read-LabIso "$lab\saida\fat32.iso" {
    param($dvd)
    $parts = @(Get-ChildItem -LiteralPath "$dvd\sources" -Filter 'install*.swm' -File)
    if ($parts.Count -lt 2 -or ($parts | Where-Object Length -ge 4GB)) { throw 'Revisar divisão SWM.' }
    $parts | Get-FileHash
    $apply = Join-Path $lab ('verificacao\' + [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $apply
    Invoke-LabDism /Apply-Image "/ImageFile:$dvd\sources\install.swm" "/SWMFile:$dvd\sources\install*.swm" /Index:1 "/ApplyDir:$apply" /CheckIntegrity
    Get-FileHash -LiteralPath "$apply\Windows\WinForge\FirstSignInApps.ps1"
}
Get-ChildItem -LiteralPath "$lab\saida" -Filter *.iso | ForEach-Object {
    $report = Get-Content -LiteralPath ($_.FullName + '.report.json') -Raw | ConvertFrom-Json
    if ($report.Output.Sha256 -ne (Get-FileHash -LiteralPath $_.FullName).Hash) { throw 'Hash de saída divergente.' }
    $report.IsoMastering
}
if ((Get-FileHash -LiteralPath $base).Hash -ne $origem) { throw 'Origem divergente.' }
Invoke-LabDism /Get-MountedImageInfo
```

O XML deve apontar para `/IMAGE/INDEX` 1 e para a posição da partição Windows, atualmente 3. Confirmar no plano a ordem EFI, MSR, Windows e Recovery. A rotina do Windows PE prepara o disco antes da aplicação da imagem. Não executar os arquivos de particionamento manualmente. Conferir a edição secundária com `Read-LabWim` e comparar o inventário com seu índice na origem.

### 4. Consultar apenas as cópias das hives na VM

Cada carga usa um nome novo e a consulta roda em processo separado. Não executar se houver qualquer dúvida quanto à origem dos arquivos. Uma falha na descarga interrompe o ensaio e exige preservar o ambiente para investigar.

```powershell
function Read-LabHive([ValidateSet('SOFTWARE','NTUSER.DAT')]$file, [string[][]]$queries) {
    $key = 'HKLM\WinForge_' + [guid]::NewGuid().ToString('N')
    $copy = Join-Path $lab "verificacao\$file"
    & reg.exe load $key $copy
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao carregar a cópia offline.' }
    try {
        foreach ($query in $queries) {
            & reg.exe query "$key\$($query[0])" /v $query[1]
            if ($LASTEXITCODE -ne 0) { throw "Valor ausente em $file." }
        }
    } finally {
        & reg.exe unload $key
        if ($LASTEXITCODE -ne 0) { throw "Manter a VM para análise da chave $key." }
    }
}
Read-LabHive SOFTWARE @(
    @('Policies\Microsoft\Windows\OneDrive','DisableFileSyncNGSC'),
    @('Policies\Microsoft\OneDrive','KFMBlockOptIn')
)
Read-LabHive NTUSER.DAT @(
    @('Software\Microsoft\Windows\CurrentVersion\Run','OneDriveSetup'),
    @('Software\Microsoft\Windows\CurrentVersion\RunOnce','WinForgeApps')
)
```

Exigir ambos os DWORD em 1, OneDriveSetup vazio e comando de primeiro acesso apontando ao script esperado no Windows de destino. Registrar desvios por edição e revisão.

## Checklist de instalação em VM descartável

1. Testar UEFI com a mídia automática, depois UEFI com SWM. Usar só o disco virtual vazio confirmado. Para BIOS, usar a mídia manual em outra VM e registrar o alcance do boot conforme suporte da edição. Conferir também a opção UEFI sem prompt. Desconectar a mídia no primeiro reinício para evitar novo boot pelo instalador.
2. Repetir a instalação limpa com e sem rede. Conferir a conta local, teclado, idioma e avisos de OOBE. Registrar eventuais exigências de conta Microsoft por build.
3. Na VM instalada, executar `reagentc /info` e `Get-Partition -DiskNumber 0 | Format-Table PartitionNumber,Type,GptType,Size,Offset`. Exigir Windows RE habilitado e apontando à partição final. Conferir EFI 300 MiB, MSR 16 MiB, Windows e Recovery no final com reserva de 1.536 MiB, tipo `DE94BBA4-06D1-4D40-A16A-BFD50179D6AC` e atributos `0x8000000000000001`. Para conferir os atributos no DiskPart, usar apenas `select disk 0`, `select partition 4` após validar seu número, `detail partition` e `exit`. Testar inicialização da recuperação pela opção de inicialização avançada.
4. Conferir OneDrive, WhatsApp, Adobe Express, LinkedIn, Spotify, TikTok e Netflix no primeiro acesso e após rede e reinício. Distinguir pacote, atalho e sugestão da Store. Conferir Iniciar, Configurações, Store e instalação de aplicativo. Testar fixados em Pro compatível e a preservação no Home.
5. Confirmar que os instaladores de `$OEM$` foram verificados e executados uma vez no contexto selecionado. Conferir `C:\Windows\Temp\WinForge_Setup.log`, `%SystemRoot%\Temp\WinForge_Apps_Summary.log`, `%LOCALAPPDATA%\WinForge-Apps.log` e `%LOCALAPPDATA%\WinForge-Apps.state.json`. Consultar `powershell.exe -NoProfile -File "$env:SystemRoot\WinForge\FirstSignInApps.ps1" -Status` na mesma conta. Após interromper uma execução controlada, retomar sem `-Status` e verificar se o estado converge. Testar outra conta.
6. Anotar por mídia o SHA-256, o firmware, a edição efetiva, a rede, as divergências e a evidência. Descartar as VMs de laboratório depois de preservar os relatórios sanitizados. Uma aprovação em uma revisão não certifica outra.
