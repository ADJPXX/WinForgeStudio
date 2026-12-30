# Relatório de validação do WinForge Studio

## Estado atual

**30/12/2026 • perfis, fila e integridade da mídia**. A solução foi compilada em Release com o SDK 10.0.404 e testada em Windows x64 com .NET 8.0.34 autocontido. A restauração usou o cache local e a auditoria online do NuGet ficou desativada nos processos de validação. O histórico de instalações em Hyper-V pertence a outra publicação.

| Verificação | Resultado desta revisão |
| --- | --- |
| Execução inicial | 1.395 aprovados |
| Perfis, fila, releitura, mídia e integridade da preparação | 1.399, 1.403, 1.404, 1.407 e 1.410 aprovados, respectivamente |
| Compilação final e publicação local via `build.ps1` | Zero avisos e erros. Nas duas execuções finais, 1.410 aprovados, zero falhas e zero ignorados |
| `artifacts\win-x64\WinForge.Studio.exe` | 72.309.684 bytes, SHA-256 `DE25D66984C6F3A5D2F1D3BE79357BE41EA581788843C6D612C9F88C55883D6A` |
| `SHA256SUMS.txt` e `WinForge.Studio.exe.sha256` | Os dois arquivos identificam o executável acima. O SHA-256 de cada arquivo de soma é `CF5BA88A47249C85811EF12731266709509BC3CA94EA9279643670C370206ECF`. |

### O que foi conferido

- **Perfis e inventário simulado.** Nas versões 1 e 2, a importação rejeitou componentes sem ação explícita. Uma consulta incompleta do DISM manteve as escolhas. Em releitura completa da mesma edição com versão Appx diferente e família ausente, a recusa preservou os dois itens no JSON. A confirmação aceitou a troca e a retirada.
- **Windows e PowerShell em diretórios descartáveis.** Os testes usaram junção, caminho com mais de 260 caracteres, tentativas de renomear diretórios durante a cópia e após liberar os handles. O script gerado recusou o manifesto alterado mesmo com um marcador de conclusão correspondente. Um log secundário inacessível não impediu a retomada nem ocultou a falta do manifesto no log principal. Nenhum instalador real foi executado nesse ensaio.
- **IMAPI2 e UDF 1.02.** Em mídias sintéticas, a publicação foi interrompida após mudança do XML ou do instalador e após remoção do manifesto, mesmo quando a gravação refletia a pasta alterada. Após restaurar as referências, a repetição publicou a ISO. Em ensaio separado, o arquivo sintético de 8.590.034.595 bytes resultou em uma ISO de 8.594.194.432 bytes. A comparação da UDF e o recálculo do SHA-256 passaram. Os arquivos de boot sintéticos não permitem validar inicialização.
- **Handles.** Em `--ramp`, foram 260 após aquecer e 262, 263 e 263 após os blocos de 50, 200 e 500 comandos. O último bloco terminou com a mesma contagem do anterior. O ensaio rápido da publicação começou e terminou com 260 handles após a coleta. A medição inclui o runtime e não exercita uma montagem real.
- **Pendente.** Validar a nova publicação em uma instalação completa com DISM e VM, o download via WinGet, o Oscdimg, a pasta NTFS personalizada com Cloud Files e o workflow remoto. O hash no script da fila confere a correspondência do manifesto. A procedência da mídia continua dependendo de uma fonte confiável.

Uma compilação incremental encontrou a referência gerada da interface sem metadados válidos (CS0009). A recompilação com `--no-incremental` regenerou a referência. Os lotes seguintes e a compilação normal do script de publicação terminaram com sucesso.

As evidências locais estão em `artifacts\auditoria-1798598330813`. Consulte `preparo-build.log`, `preparo-tests.log`, `preparo.trx`, `midia-8gib.trx`, `handles-ramp.log`, `publicacao.log` e `publicacao.trx`. Os relatórios com sufixo `-antes` documentam as reproduções anteriores às correções. A pasta `anterior-10B5116` conserva a publicação anterior e as duas somas.

## Histórico da revisão de 29/12/2026

**29/12/2026 • revisão posterior ao laboratório Hyper-V**. A compilação Release e a publicação local com `build.ps1` terminaram sem erros ou avisos. O SDK 10.0.404 compilou para `net8.0-windows`. As duas execuções da suíte x64 autocontida usaram .NET 8.0.34. A restauração usou pacotes disponíveis localmente, com auditoria online do NuGet desativada apenas nos processos de validação.

| Verificação | Resultado |
| --- | --- |
| Execução inicial | 1.380 aprovados |
| Após recuperação, DISM, perfis, fila, desempenho e publicação, nessa ordem | 1.385, 1.386, 1.388, 1.390, 1.392 e 1.395 aprovados |
| Publicação com nova execução da suíte | 1.395 aprovados, 0 falhas, 0 ignorados |
| `artifacts\win-x64\WinForge.Studio.exe` | 72.306.728 bytes, SHA-256 `10B51169332679011B12D9F74C2C0225A7D8E0397F46D0A6817EDA22EA062FFB` |
| `SHA256SUMS.txt` e `WinForge.Studio.exe.sha256` | Ambos identificam o executável acima. O SHA-256 de cada arquivo de soma é `9FE34AEA3760B734F82C3685252C69817FA0289338FD1C1B842C0AB79643A751`. |

### O que foi verificado nesta revisão

- **Automação com inventários simulados.** O motor mantém o diário após falha de identificação, impede a limpeza de uma montagem desconhecida e respeita o cancelamento após o descarte. O teste de dependências reproduz a reativação de um recurso pai e distingue estados pendentes no relatório. Nos fluxos de interface, a seleção manual sobrevive à conferência de um perfil misto e a busca não abre uma imagem ao sair de Promoções para Serviços.
- **Arquivos e processos reais do Windows.** Os ensaios locais usaram diretórios descartáveis, junção, hard link, executáveis inertes e Windows PowerShell. O script de instalação recusou manifestos ausentes, truncados, vazios ou inconsistentes e registrou a falha. O teste rápido terminou com 260 handles, o mesmo valor do aquecimento. Em outro processo, `--ramp` mediu 264 após aquecer e 267, 269 e 269 após os blocos de 50, 200 e 500 comandos. Essa medição inclui o runtime e não cobre o DISM em uma montagem real.
- **Importação de JSON.** Foram 25 medições por cenário após uma rodada de aquecimento, sem renderização WPF. Com dois componentes e 200 referências ao mesmo instalador bloqueado de 16 MiB, a mediana passou de 72,92 para 2,58 ms e o P95 de 92,08 para 3,15 ms. Na repetição de publicação a mediana foi 2,82 ms. Com dois componentes sem fila, a mediana foi de 0,42 para 0,39 ms. O ensaio não mede 200 instaladores diferentes, leitura de uma ISO ou tempo de montagem.
- **Pendente em laboratório.** Repetir nesta versão a recuperação após interrupção, a conferência de dependências no DISM e as duas rotas de instalação de programas em VM. Validar interativamente a interface em diferentes escalas. O problema de Cloud Files descrito abaixo continua pendente. Não houve nova montagem administrativa, edição de ISO real, instalação de Windows ou execução no GitHub Actions nesta rodada.

As evidências locais estão em `artifacts\rev-1798595436562`. Consulte `baseline.trx`, `release-build.log`, `release-tests.log`, `release.trx`, `publicacao.log`, `publicacao.trx` e `handles-ramp.log`. A pasta `anterior-BDE8169` preserva a publicação anterior com as duas somas.

## Histórico de laboratório em Hyper-V • pacote anterior

**29/12/2026 • seleção de boot e ensaios em Hyper-V.** A [matriz](ESTABILIZACAO.md#matriz-atual) mostra o alcance de cada teste. O [roteiro](docs/HOMOLOGACAO.md) descreve as verificações reproduzíveis.

### Automação e publicação local

| Verificação | Resultado |
| --- | --- |
| SDK e runtime | SDK 10.0.404, destino net8.0-windows, testes autocontidos x64 no .NET 8.0.34 |
| Release | 0 avisos, 0 erros. Suíte com 1.380 aprovados, 0 falhas e 0 ignorados. A publicação repetiu a suíte com o mesmo resultado. |
| WinForge.Studio.exe | 72.302.632 bytes, SHA-256 `BDE81691182F245C0EC5E33D6080FA2C3EFF8A6E72A9D2F8FE8931DD2DF3A520` |
| SHA256SUMS.txt e WinForge.Studio.exe.sha256 | SHA-256 de cada arquivo de soma `67BD7CB0515DEE926F7DE4172F2E8BD7B53F91EAE4793F70C52ED08F8438305C` |

**Windows sem elevação.** O HandleCheck mediu 265 handles depois de aquecer, 269 após 50 comandos, 270 após mais 200 e 270 após mais 500. A contagem estabilizou no último bloco. Isso não mede os handles do DISM dentro da VM.

**Evidências locais.** Em `artifacts\iso-lab-1798486279164`, consulte `RELATORIO.md`, `build-boot2.log`, `test-boot2.log`, `release-boot.log`, `ramp-boot.log` e `publicacao-confirmada.log`. A pasta de evidências e o backup anterior-D789 são locais e ignorados pelo Git.

### Windows real em laboratório

A mídia pt-BR x64 26300.9457 fornecida para teste tinha seis edições. Pro estava no índice 4 e Home no 1. O DISM indicava `WIM Bootable : No` para os dois índices de boot.wim, mas o cabeçalho MSWIM apontava o índice 2. A correção em `BootImage.cs`, `DismFormat.cs` e `StudioSession.cs` valida esse índice antes e depois do commit. `SetupCompatibilityTests.cs` cobre o caso real e entradas inconsistentes.

- A recuperação de montagens reais foi repetida com a preferência ligada e desligada. Uma interrupção forçada reproduziu Needs Remount. As conferências finais não encontraram montagens nem diários pendentes. A seleção de outra pasta NTFS retornou 0x80070001 na consulta Cloud Files. Usou-se a pasta padrão dentro da VM. Dois resíduos com ponto de nova análise ficaram bloqueados.
- O motor gerou UDF por IMAPI2. A Pro foi exportada para o índice 1 e a Home para o 2. A comparação das 48 identidades da Home conferiu o inventário, sem instalar essa edição. Os dois segmentos SWM foram aplicados com DISM e verificação de integridade.
- A Pro sem rede inicializou com Secure Boot, conta local, pt-BR e ABNT2. O WinRE instalado no disco iniciou sem DVD. O plano automático criou EFI de 300 MiB, MSR de 16 MiB, Windows na terceira partição e recuperação de 1.536 MiB na quarta. Foram conferidos o tipo e os atributos GPT. O script de controle e o MSI retornaram zero no primeiro logon. A retomada do script de aplicativos e o primeiro acesso de um segundo usuário comum funcionaram.
- A Pro com rede iniciou pela mídia SWM sem prompt e aceitou a conta local. O Windows Setup criou uma partição de recuperação de 902 MiB em modo manual. O WinRE ficou ativo. SetupComplete instalou o PowerShell 7.6.11. A Microsoft Store instalou o Diário Microsoft, preservado após reiniciar.
- As políticas do OneDrive persistiram após reiniciar. As sete famílias estavam ausentes na origem. O resultado comprova ausência nos cenários observados e remoção do instalador protegido em System32. A oferta de backup da conta Microsoft em Configurações e a publicidade interna da Store ainda apareceram.
- A mídia manual iniciou o Windows Setup em português em BIOS legado e em UEFI com Secure Boot. Foram duas instalações completas em UEFI. O ensaio em BIOS terminou na seleção de idioma.

**Pendente.** Não havia Oscdimg na VM. Também faltam pendrive FAT32 físico, conversão de ESD, teste de remoção de uma família já instalada, exclusão de resíduo WinSxS elegível, drivers e atualizações do usuário, outras builds e execução remota da CI. As instalações testaram o motor com um perfil de laboratório. Não houve avaliação completa dos controles WPF nem validação no Windows SIM.

## Histórico dos lotes 5 a 7 • antes dos testes em VM

**Lotes 5 a 7 • 28/12/2026.** Publicação local win-x64. A [matriz](ESTABILIZACAO.md#matriz-atual) e o [inventário de mudanças](docs/REVISAO-5-7.md) delimitam o que foi conferido. Naquele checkpoint, o laboratório aguardava autorização.

| Identidade | Evidência desta revisão |
| --- | --- |
| SDK | 10.0.404. Alvo net8.0-windows. Microsoft.NETCore.App e Microsoft.WindowsDesktop.App 8.0.34 autocontidos no testhost x64. |
| `dotnet build -c Release` | 0 avisos, 0 erros. |
| `dotnet test -c Release` | 1.379 aprovados, 0 falhas, 0 ignorados. RuntimeIdentifier=win-x64 e SelfContained=true no ambiente do teste. Sem roll-forward para .NET 10. |
| `.\build.ps1 -Configuration Release` | 1.379 aprovados de novo, HandleCheck curto de 266 para 266 após GC, 168 arquivos conferidos por hash na cópia de publicação, exceto documentação Markdown. |
| `artifacts\win-x64\WinForge.Studio.exe` | 72.301.952 bytes. SHA-256 `D7892598E22E20293FC9BAFC2E3ADAE36EAF77E10A948D185CF75DB3A84D3B28` |
| `SHA256SUMS.txt` e `WinForge.Studio.exe.sha256` | Os dois contêm o hash do executável e seu nome. SHA-256 de cada arquivo de soma `B91242A6BE013D137A3C32BA99E9611A5CCD7742909AE64DE667164452DE2A38` |

As saídas literais estão em `artifacts\operacao-5a7-1798448595831\evidencias.txt` nesta cópia de trabalho. O diretório é ignorado pelo Git. Inclui os logs individuais da compilação, testes, quatro rampas e script de publicação. O relatório da publicação está em `tests\L7-4-publicacao.trx` dentro desse diretório. O executável anterior foi preservado em `anterior-A29EE57D`.

### A · Automação e simulações

Os resultados em cada checkpoint abaixo são de suítes completas. Não somar execuções repetidas. Testes menores de diagnóstico detectaram uma divergência na validação das ACLs, a seleção indevida de cultura do recurso de código C# e uma expectativa de conservar o código de uma linha sensível. As verificações completas foram repetidas após as correções.

| Checkpoint | Testes aprovados em Release |
| --- | --- |
| 5.1 a 5.5 | 1.293 · 1.325 · 1.335 · 1.337 · 1.339 |
| 6.1 a 6.3 | 1.356 · 1.359 · 1.368 |
| 7.1 a 7.4 | 1.371 · 1.371 · 1.377 · 1.379 |

As simulações cobrem inventários e estados do DISM, falhas de descarga, retomada com substitutos de Appx, conteúdo de respostas HTTP, falha COM induzida e ações da interface. Os testes de XML verificam o contrato gerado pelo WinForge. Não houve validação pelo Windows SIM. `.\Test-CatalogHost.ps1 -SomenteCatalogo` conferiu 261 identificadores únicos, com 96 Appx, 28 capabilities, 22 recursos opcionais, 6 pacotes, 2 ações de energia, 81 fichas de Registro e 26 serviços. Há 111 comparações locais possíveis em 100 fichas. O modo de consulta do sistema instalado não foi executado.

### B · Windows real sem elevação e arquivos sintéticos

- Em E: com ReFS, a árvore de teste com **250.256 entradas** levou 80,4 s incluindo criação, leitura, verificação e exclusão dos arquivos temporários. O processo tinha 411 handles antes da inspeção e 477 na segunda consulta simulada. A árvore utilizava arquivos vazios e não reproduzia as ACLs ou os hardlinks do WinSxS instalado.
- O IMAPI2 gerou UDF 1.02 de **8.594.194.432 bytes** com carga sintética de 8.590.034.595 bytes. O verificador conferiu o conteúdo, e a releitura da imagem confirmou `6F815D15BE17CFF7CBAFAFFF4342F7328AD8AFFEB4BC822B6D2340D30710F05E`. As duas verificações de escala foram repetições de testes existentes, registradas em `tests\L7-4-escala.trx`. Os arquivos de boot eram sintéticos.
- O Windows PowerShell executou as rotinas de coordenação e o ensaio de prazo excedido com processos inofensivos. O teste verificou o encerramento de um descendente mesmo se o pai saísse antes. O arquivo ZIP foi gerado e reaberto com registros de teste, inclusive com fonte bloqueada.
- `WinForge.HandleCheck --ramp` usou três processos independentes no lote 7.2 e um quarto com a compilação de publicação. Cada processo executou 50 comandos de aquecimento e mais 750. Não houve crescimento líquido no último bloco. O resultado mede o processo inteiro e não garante ausência de vazamentos durante manutenção DISM.

| Execução | Aquecimento | +50 após GC | +200 após GC | +500 após GC | Delta final do último bloco |
| --- | ---: | ---: | ---: | ---: | ---: |
| 1 | 267 | 270 | 272 | 272 | 0 |
| 2 | 260 | 262 | 263 | 263 | 0 |
| 3 | 261 | 265 | 266 | 266 | 0 |
| 4 · publicação | 261 | 262 | 263 | 263 | 0 |

### C · Pendências daquele checkpoint

Permaneciam sem execução naquele checkpoint o UAC, a reserva NTFS administrativa, a operação em WIM real, o commit e a recuperação do DISM, o efeito das políticas e dos aplicativos por edição, os downloads externos, a divisão SWM real, o Oscdimg, o boot, o OOBE com e sem rede, a ativação de WinRE e a publicação remota. Validar em VM antes de considerar uso físico. Nenhum resultado histórico abaixo foi contado como confirmação para esta versão.

## Ensaio opcional de mídia grande

O teste de streaming usa cerca de 8 MiB de conteúdo sintético por padrão. Para exercitar o IMAPI2 com mais de 8 GiB, use uma sessão sem elevação em Windows x64 com pelo menos 30 GiB livres na unidade temporária. O ensaio cria arquivos descartáveis, confere o hash do conteúdo da UDF e recalcula o hash da ISO. Não instala o Windows nem invoca DISM. Os arquivos de boot sintéticos não inicializam uma VM.

```powershell
$anterior = $env:WINFORGE_TEST_LARGE_ISO
try {
    $env:WINFORGE_TEST_LARGE_ISO = '1'
    dotnet test WinForge.Tests\WinForge.Tests.csproj -c Release -r win-x64 -p:SelfContained=true --filter 'FullyQualifiedName~StreamsUnalignedInstallAcrossBoundariesAndChecksBothDigests' --logger 'console;verbosity=detailed'
    if ($LASTEXITCODE) { throw 'Falha no ensaio de mídia grande.' }
} finally {
    $env:WINFORGE_TEST_LARGE_ISO = $anterior
}
```

## Roteiro de regressão para a versão atual

Registre cada caso como aprovado, reprovado ou pendente. Use dados de laboratório e reserve uma VM descartável para os testes de instalação. Consulte o [guia de uso](GUIA.md) para os controles e limites.

| Fluxo | O que conferir | Evidência a guardar |
| --- | --- | --- |
| Perfil portátil | Abra um JSON sem mídia, com Appx, recursos e famílias de primeiro acesso. Verifique se a revisão aparece sem extração nem montagem. Repita com instalador ausente e com cópia de conteúdo alterado. | Pedidos **Do JSON** preservados, aviso de ausência na importação e bloqueio de hash divergente na geração. |
| Inventário | Retorne a uma edição da mesma ISO e force **Atualizar apps**. Troque de mídia e simule resposta Appx parcial. | Cache só da sessão da ISO, leitura atualizada e remoção impedida se o DISM não confirmar o lote. |
| Identidades e OneDrive | Compare o ajuste legado com o plano completo. Inclua no inventário um homônimo com outro publicador e componentes protegidos CBS e Core. | Uma ou três ações conforme a escolha. Registre as famílias preservadas, o provisionamento final e o log por conta. |
| Inspetor e Registro | Compare edição e revisão acima e abaixo de um requisito do catálogo. Em **Conferir plano**, compare valor ausente, DWORD e serviço sem `Start` válido. | Aviso de suporte, valor anterior, escrita proposta e bloqueio do serviço inválido ao aplicar. |
| Setup e integrações | Confira índice de boot, arquitetura, idioma das edições mantidas, ordem de MSU e CAB e destino dos INF. Teste o OOBE com e sem rede. | XML com credenciais ocultadas na cópia de revisão, avisos por edição e resultado observado na VM. |
| Fila | Teste separadamente primeiro logon e `SetupComplete.cmd`, código 3010, falha, prazo esgotado e limpeza opcional. | `%SystemRoot%\Temp\WinForge_Setup.log` ou `WinForge_Setup-<identificador>.log`. Confira a ordem, os itens pulados e a preservação das cópias alteradas. |
| Mídia | Compare IMAPI2 e Oscdimg quando instalado. Para FAT32, teste um WIM que caiba e outro acima do limite, com ESD desmarcado. | Rótulo, gravador efetivo, sequência SWM, verificação de UDF e El Torito, SHA-256, índices e `<saída>.report.json`. Confirme o boot separadamente. |
| Cancelamento e recuperação | Simule interrupção antes e durante a desmontagem, diário divergente, `Needs Remount` e pasta não vazia. | Log da liberação ou da pendência, preservação de resíduos sem prova de titularidade e ausência de limpeza global automática. |
| Resíduos | Compare uma pasta isolada identificada com outra sem registro de origem. Simule alteração da pasta entre a listagem e a confirmação. | Tamanho e motivo de bloqueio, preservação da pasta sem procedência e nova verificação do DISM antes de qualquer exclusão confirmada. |

`Scheduled` no relatório da mídia indica uma etapa preparada para o destino. Para conferir o resultado da instalação, compare os logs do destino e o [inventário da conta](GUIA.md#conferir-o-windows-instalado) com o plano. `RemovalVerified` registra a remoção Appx confirmada no inventário offline.

## Arquivo histórico

Os registros a seguir pertencem às respectivas versões anteriores. A [auditoria da fase 1](AUDITORIA-FASE-1.md) corresponde à referência `9f30c72`.

### Resultado histórico da compilação e dos testes

Na referência anterior, a solução foi compilada em Release para Windows x64 com SDK .NET 10.0.404 e alvo `net8.0-windows`. O VSTest executou **1.113 testes aprovados, nenhuma falha e nenhum teste ignorado** com .NET 10.0.15. A compilação teve zero avisos e erros. O executável autossuficiente inclui o .NET 8. O [relatório de auditoria](AUDITORIA.md) registra a etapa anterior de revisão.

| Conjunto | Testes | Escopo |
| --- | ---: | --- |
| AllAppsTests | 11 | Catálogo sem filtro, identidades externas, busca por apelidos, seleção condicional, relatório da VM e exportação do coletor |
| AppExclusionTests | 24 | Identidades exatas, perfis, lista de fixados, famílias por publicador, proteção de pacotes e conferência após remoção |
| AuditRegressionTests | 23 | Perfis ambíguos, escrita atômica, caminhos estendidos, seleção de componentes, busca e exportação direta |
| AutomaticRecoveryTests | 25 | Bloqueios transitórios, limites de tentativas, exclusão mútua, cancelamento, falhas simultâneas e preservação do erro ao gerar |
| AutomaticRecoveryUiTests | 11 | Botão manual, resultado da verificação, mensagens repetidas, preferência na inicialização, arquivo JSON bloqueado e inventário Appx parcial |
| CatalogTests | 272 | Fichas, operações de Registro, serviços, componentes e perfis |
| DesktopInventoryTests | 13 | Hives SOFTWARE e NTUSER do perfil padrão, entradas Win32 de 32 e 64 bits, cancelamento e isolamento de falhas |
| MetadataTests | 272 | Contrato de cada ficha, distribuição, duplicatas, compatibilidade, busca, migração e exportação |
| MediaTests | 46 | Argumentos e interpretação do DISM, proteções e mídia |
| MediaOutputTests | 10 | Percentuais de progresso e diagnóstico limitado em listagens grandes do DISM |
| MediaStagingTests | 11 | Cópia, cancelamento, preservação de arquivos, identificação de resíduos e falhas depois da publicação |
| ImageAppsTests | 34 | Formatos do inventário, identificação de pacotes, manifestos, OneDrive, atalhos e falhas de leitura |
| ImageWorkflowTests | 21 | Escolha da edição, cache por ISO, importação com e sem montagem, troca de mídia, pesquisa, conferência de versões e atualização da fila |
| InstalledAppReportTests | 30 | Tipo de arquivo, contrato do relatório, limites, UTF-8, rejeição de campos inválidos e cancelamento |
| ProfileReuseTests | 26 | Elegibilidade do perfil, verificação do lote antes das remoções, perfis antigos, gravação segura e correspondência entre mídias |
| ProfilePerformanceTests | 8 | Reutilização na mesma leitura, argumentos, validação individual do hash, nova leitura na geração e cancelamento |
| ProvisionTests | 47 | XML, argumentos de instalação e provisionamento |
| SessionTests | 49 | Validação, sessões, recuperação e perfis |
| StartInventoryTests | 6 | Atalhos do perfil padrão e da máquina, fixados JSON e XML, deduplicação, limites e cancelamento |
| ViewModelTests | 13 | Navegação inicial, catálogo sem imagem, pesquisa, seleções, XML e revisão |
| ProcessRunnerTests | 12 | Processos reais, descendentes, falha de leitor, limites de saída e tempo |
| MountProcessTests | 11 | Escopo dos auxiliares, pipes herdados, cancelamento, códigos de sucesso e erro |
| MountProgressTests | 6 | Avisos durante montagem e desmontagem, percentual real, encerramento e cancelamento com relógio simulado |
| OfflineRegistrySessionTests | 29 | Encerramento, recuperação de hives, marcas WIM e remoção do OneDrive com bloqueios, cancelamento, hardlinks, diretórios e montagens de outra sessão |
| WimMountManagerTests | 48 | Diário, inventário, bloqueios, conflitos, transições de Needs Remount, isolamento de resíduos e falhas simuladas do DISM |
| RecoveryPreferencesTests | 12 | Leitura e gravação da preferência local, integridade do arquivo e rejeição de formatos inválidos |
| ResilienceTests | 23 | Semáforos, fechamento, arquivos em uso, pastas e propagação de erros |
| UiPerformanceTests | 4 | Lotes no Dispatcher, filtros, plano sem componentes e validação prévia do destino |
| UiRecoveryTests | 6 | Comandos WPF, cancelamento, fechamento, histórico limitado, persistência do log, falha de gravação e ocultação de senha |
| WindowsIsoTests | 10 | Geração nativa, conteúdo em caminhos longos, boot BIOS e UEFI, carregador sem confirmação, hash, cancelamento e critérios de inspeção de WIM |

Para executar a suíte da revisão em uso, consulte [Compilar e testar](README.md#compilar-e-testar). A quantidade de casos pode variar por revisão. Confira o resultado da execução correspondente em `artifacts\tests\WinForge.trx`.

Os testes de remoção usam arquivos temporários. O teste de preservação do arquivo compartilhado cria dois nomes para o mesmo arquivo em NTFS. Ambientes isolados que proíbem hardlinks podem recusar essa criação. O ensaio no Windows preservou o conteúdo e o atributo de somente leitura do segundo nome.

### Histórico de desempenho e interface

As medições a seguir antecedem a revisão do fluxo de perfis. A importação atual permite revisar o JSON sem escolher ou montar uma mídia. A abertura da imagem e a leitura do inventário são operações separadas.

#### Importação rápida de perfis Appx

Uma sessão anterior de Windows 11 Pro x64 registrou 20 ms até a leitura do perfil, 144,46 s de montagem, 4,45 s de consulta de aplicativos e 113,95 s de desmontagem. O processo chegou a 94% e permaneceu 127,47 s sem atualizar esse percentual. O tempo total de importação registrado foi de 263,3 s.

O fluxo da época foi medido em WPF com um perfil local de 26 ajustes e 11 remoções Appx, usando uma sessão simulada com os metadados de uma mídia já aberta. O teste falharia se o aplicativo solicitasse uma montagem de inspeção. Até a revisão das 37 alterações, a primeira importação levou 79,1 ms e a mediana das seis repetições foi de aproximadamente 25 ms. A medição exclui abertura da ISO, interação humana e geração. A conferência final pelo DISM na montagem de trabalho continua obrigatória. Esta validação não gerou uma ISO real.

#### Desempenho com inventário carregado

Comparamos o estado anterior à revisão com a versão final no mesmo PC, em Release com .NET 8.0.34. A janela WPF foi medida e organizada sem exibição na tela, em 1280 × 800, com uma sessão simulada de 120 aplicativos e 900 recursos. Para cada operação, descartamos uma rodada de aquecimento e registramos a mediana das cinco seguintes com `Stopwatch`. Usamos arquivos temporários em E:.

| Operação | Antes | Depois |
| --- | ---: | ---: |
| Importar JSON local com 120 remoções e exibir a revisão | 200,69 ms | 26,21 ms |
| Alternar compressão ESD e atualizar a revisão | 152,85 ms | 11,79 ms |
| Aplicar oito filtros sucessivos e consultar os resultados | 9,85 ms | 3,62 ms |
| Receber 600 mensagens de progresso com o console recolhido | 43,35 ms | 3,00 ms |
| Preparar e retirar uma cópia de teste com 300 arquivos de 4 KiB e um de 32 MiB | 150,85 ms | 113,80 ms |

A importação manteve as 120 alterações e a sequência de filtros produziu a mesma soma de 4.074 resultados. Na revisão, o WPF preparou inicialmente quatro elementos visuais para 121 entradas, contando o cabeçalho. A troca de opção passou de 15.317.480 para 1.082.688 bytes alocados na thread da interface, medidos com `GC.GetAllocatedBytesForCurrentThread`.

Na verificação de rolagem, o teste alcançou a última linha e voltou ao cabeçalho em 634 × 501, 830 × 550, 1024 × 700 e 1400 × 860. Também exercitou a alteração de uma opção pelo controle WPF, o console expandido com 2.000 mensagens e o relógio durante uma operação simulada. O rastreamento de associações de dados não indicou avisos.

O inventário já estava disponível. A medição da importação inclui leitura do JSON, conferência na sessão e atualização visual. O ensaio de cópia usa dados artificiais e inclui a remoção do diretório temporário. As durações variam conforme o computador e a carga. Esta rodada não mediu uma montagem real, alteração de uma instalação do Windows ou geração de uma ISO oficial pelo DISM.

#### Medição anterior de desempenho da busca

Foram comparados o pacote de fontes anterior e o código revisado em cópias WPF isoladas no mesmo computador, com .NET 8.0.34 e sem imagem carregada. Cada rodada atribuiu 100 consultas a `StudioViewModel.Query` e leu `Results.Count`. A sequência repetiu dez vezes os termos “telemetria”, “onedrive”, “impressora”, “câmera”, “disk”, “Store”, “xbox”, “windows”, “clipchamp” e “recall”. A primeira rodada serviu de aquecimento. A tabela apresenta a mediana das três rodadas seguintes, com tempo medido por `Stopwatch` e alocações por `GC.GetAllocatedBytesForCurrentThread`.

| Versão | Tempo por 100 consultas | Bytes alocados na thread | Resultados acumulados |
| --- | ---: | ---: | ---: |
| Anterior | 289,09 ms | 52.738.680 | 3.670 |
| Revisada | 4,51 ms | 156.840 | 3.670 |

A medição cobre o processamento da busca após o aquecimento. O tempo de desenho da janela, de importação do JSON e de montagem por DISM fica fora desse ensaio. A igualdade das contagens é uma conferência adicional. Os testes de regressão verificam também a identidade de componentes com nomes repetidos.

#### Interface adaptável

Na versão anterior, o teste gráfico produziu 308 renderizações WPF com dados de exemplo, em processo isolado e sem abrir a janela de produção. Foram 22 estados em cada uma das 14 áreas de conteúdo, de 634 × 501 a 2560 × 1400 unidades lógicas. A área de conteúdo exclui as bordas e a barra de título da janela. O tamanho mínimo da janela é de 650 × 540.

O teste percorreu as nove seções, a pesquisa, o console, o estado ocupado e as telas com e sem imagem. Também abriu os detalhes do OneDrive, verificou que a seleção anterior foi mantida e conferiu o nome da edição no seletor. A coleta não registrou avisos de vinculação de dados. Confira a [tela inicial compacta](docs/compacta.png) e o [inspetor sobreposto](docs/inspetor.png).

As renderizações verificam o conteúdo e a disposição dos controles. A interação com janelas nativas, a troca entre monitores com escalas diferentes e o fluxo completo de elevação do executável não foram exercitados nesse teste.

### Histórico de recuperação automática

Os testes simularam sessões com pendências, falhas de leitura e erros do DISM. O descarte direcionado de uma montagem inválida preservou o diário quando a liberação falhou, sem recorrer à limpeza global na tentativa adicional. O cancelamento durante a espera interrompeu as tentativas. Uma falha ao gravar a imagem continuou visível após a limpeza e a geração só foi chamada uma vez.

O teste de perfil abriu um arquivo JSON temporário com acesso exclusivo, liberou o bloqueio após o aviso no log e confirmou a leitura sem repetir a caixa de diálogo. A preferência foi recarregada antes da inicialização de uma nova sessão de teste.

O controle foi renderizado em WPF nos estados ativado e desativado em 634 × 501, 830 × 550, 1024 × 700 e 1400 × 860, sem avisos de associação de dados. A verificação usou uma sessão simulada.

#### Pasta não vazia após o cancelamento de uma montagem

Os testes reproduzem o cancelamento antes de o DISM registrar uma montagem e a recuperação posterior de um diário válido com arquivos residuais. Conferem a preservação dos arquivos, a repetição da limpeza sem nova movimentação e a interrupção se surgir uma hive pendente, se o diário mudar ou se outra montagem passar a usar a imagem.

Também executamos a versão publicada com elevação em uma máquina Windows 11 com falha real `0x80070091`. O log anterior registrou o cancelamento de uma montagem de leitura aos 93%. O WinForge confirmou novamente a ausência de montagens da sessão, isolou a pasta com resíduos e verificou a área antes de liberar a cópia de trabalho. O log confirmou uma sessão recuperada e uma pasta isolada em 2,3 s. A janela permaneceu responsiva. Esse ensaio não incluiu montar novamente a ISO ou gerar uma mídia.

### Histórico de aplicativos e perfis JSON

A tela [Todos os aplicativos](docs/catalogo-apps.png) abriu com as 96 fichas Appx e exibiu 218 linhas após receber uma edição simulada com 120 pacotes extras e dois itens do Iniciar. Foram verificadas 20 renderizações WPF em .NET 8.0.34. As larguras de 634, 830, 1024 e 1400 unidades lógicas cobriram catálogo, imagem, pesquisa por Adobe, atalhos e relatório do Windows instalado. Nenhuma falha de vínculo foi registrada.

O coletor foi exercitado em Windows PowerShell 5.1 com fontes simuladas, incluindo falta de elevação, falhas de consulta e limites de tamanho. O leitor em .NET 8 abriu os arquivos exportados com 12 e 16.384 entradas. Os ensaios desta ampliação não usaram uma VM ou uma ISO real. O inventário da edição e o relatório de outra instalação permanecem separados.

Uma ampliação anterior de Apps da ISO acrescentou 96 casos ao conjunto de 856 testes. A suíte cobre a seleção por filtro, o perfil de exemplo e o plano de construção. O cenário de primeiro acesso foi testado também com Windows PowerShell 5.1 e nove pacotes simulados. Somente os três alvos esperados foram selecionados. O ensaio preservou uma variante beta, outro aplicativo da Adobe, um publicador diferente, um framework, um recurso e um pacote não removível. Os comandos de consulta e remoção foram simulados. Nenhum aplicativo do computador foi removido.

A tela **Iniciar e promoções** foi renderizada em processo WPF isolado no .NET 8.0.34, sem abrir a janela elevada. Oito renderizações cobriram 634 × 501, 830 × 550, 1024 × 700 e 1400 × 860 unidades lógicas, com a lista completa e com a pesquisa por WhatsApp. Foram exibidas 88 linhas sem filtro e três com filtro, sem avisos de vinculação. A tela usou dados de catálogo, sem carregar uma ISO.

Os testes usaram saídas representativas do DISM, árvores de diretórios temporárias, manifestos de exemplo e arquivos JSON gravados em disco. Uma sessão simulada de imagem permitiu abrir duas mídias com índices de Home, Pro e boot diferentes, comparar versões do Copilot, recuperar a remoção do OneDrive e conferir a solicitação enviada à construção. A recusa de uma alteração de versão preservou as escolhas anteriores. O WinForge também foi testado com um instalador alterado e com arquivos ausentes.

As capturas de [Apps da ISO](docs/aplicativos.png) e [Perfis](docs/perfis.png) mostram a interface WPF renderizada com dados de exemplo. Essas capturas usam um inventário simulado. Para validar em mídia real, confira o inventário antes de marcar aplicativos, salve o perfil, reabra a imagem em outra sessão e compare a revisão das seleções restauradas com a original.

### Cobertura do catálogo

- O [catálogo atual](Catalogo.json) contém **261 fichas** com identificadores, descrição, benefício, risco, suporte declarado e ação técnica. A nova política de redirecionamento das pastas do OneDrive tem ficha própria. A presença de metadados não confirma o efeito no Windows instalado.
- **62 seguras, 127 moderadas e 72 avançadas**. A classificação informa o impacto potencial. A Microsoft Store, o componente de IA compartilhado e o WebView2 estão entre as identidades protegidas pelo motor.
- **68 referências resolvidas** nos presets. São 12 no Recomendado, 11 no Gamer, 13 no Workstation e 32 no Ultra-Lite. Um mesmo ajuste pode pertencer a vários presets.
- Para verificar a exportação, compare o documento JSON inteiro com as definições compiladas. Consulte os testes [MetadataTests](WinForge.Tests/MetadataTests.cs) e [CatalogCompatibilityTests](WinForge.Tests/CatalogCompatibilityTests.cs).
- O inspetor usa os limites conhecidos de versão, revisão e edição. Separe a política do Recall do recurso opcional e confira o limite de versão do Portal de Realidade Misturada tanto no provisionamento quanto no primeiro acesso. [Veja a busca de exemplo](docs/recall.png).

### Histórico de ensaios com o Windows

Os ensaios abaixo pertencem a versões anteriores. As referências a uma versão corrigida ou publicada descrevem a versão usada em cada ensaio.

### Conferência local em modo de leitura

O script opcional [Test-CatalogHost.ps1](Test-CatalogHost.ps1) usa PowerShell 7.4 ou posterior. Ele compara endereços e identidades com dados do Windows em execução. Nenhuma configuração é gravada. O resultado abaixo depende do computador, da edição e da atualização instalada.

| Origem local | Correspondências | Limites observados |
| --- | ---: | --- |
| Modelos de política ADMX | 47 de 48 valores | A política de remoção gerenciada do Edge Update não apareceu nos modelos locais. A comparação confere escopo, subchave e nome do valor. |
| Serviços | 24 de 26 | O serviço Fax não foi encontrado. A leitura de TrkWks foi recusada. A verificação exige a chave do serviço e o tipo DWORD do valor Start. |
| Metadados de recursos sob demanda | 25 de 28 | Não foram encontrados WordPad, Assistência Rápida legada e o pacote de componentes do shell do Windows 10. A comparação confere nome e versão e aceita um idioma disponível para identidades localizadas. |
| Manifestos de pacotes CBS | 6 de 6 | A verificação inclui o nome da pilha de manutenção com revisão numérica. Encontrar um manifesto não comprova que o pacote pode ser removido. |

```powershell
$resultados = .\Test-CatalogHost.ps1
$resultados | Group-Object Fonte, Encontrado | Select-Object Count, Name
$resultados | Where-Object { $_.Encontrado -ne $true } | Format-Table -Wrap
```

`Encontrado` vale `True` quando houve correspondência, `False` quando não houve e fica vazio quando a leitura do serviço foi negada. A ausência local não invalida uma ficha de outra versão. O script não examina o provisionamento Appx, os recursos opcionais, as preferências pessoais ou a execução de comandos de energia. A conferência de Appx do usuário atual também não pôde ser realizada por restrição de acesso.

### Recuperação em uma montagem real

Em 17 de dezembro de 2026, uma cópia de inspeção de índice 1 permaneceu em `Needs Remount` após tentativas de recuperação. O log do DISM registrou `0x800706BA` nas consultas que seguiam a remontagem. A versão corrigida iniciou o servidor WIM, confirmou a disponibilidade e executou `/Unmount-Image /Discard` apenas para a pasta registrada. O servidor recebeu o pedido, concluiu a desmontagem e encerrou. A recuperação levou cerca de dois minutos. Depois de duas verificações do inventário, a pasta da sessão foi liberada. Não houve commit, limpeza global nem necessidade de reinicialização.

Esse ensaio cobriu a recuperação da cópia temporária de inspeção.

### Ensaios com arquivos temporários no Windows

**DISM e Registro offline.** O teste elevado usou uma WIM pequena, hives de laboratório e um arquivo de texto chamado `OneDriveSetup.exe`. A primeira execução reproduziu uma falha ao validar a pasta `Windows` de uma montagem otimizada. A verificação tratava a marca do filtro WIM como se fosse um link externo. Depois da correção, o ensaio passou pela leitura com [`/Optimize /ReadOnly`](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism-image-management-command-line-options-s14?view=windows-11), exportação, montagem para escrita, aplicação dos ajustes, descarga das hives, commit e reabertura. A nova leitura confirmou `DisableFileSyncNGSC = 1` e a ausência do instalador fictício. Ao final a montagem foi liberada. As permissões de arquivos de sistema de uma imagem Windows completa podem ser diferentes.

**Geração de ISO sem o ADK.** O gravador integrado criou uma ISO de 4.299.292.672 bytes com arquivos de inicialização BIOS e UEFI, um arquivo oculto com acento no nome e um arquivo sintético de mais de 4 GiB no lugar de `install.wim`. A releitura confirmou o SHA-256. O Windows montou a mídia em modo de leitura e permitiu conferir o arquivo oculto e os últimos bytes do arquivo grande. Os testes automatizados também verificaram a estrutura El Torito e a correspondência dos bytes dos dois carregadores.

**Desempenho.** Os testes de fluxo verificam quantas inspeções são solicitadas. Um perfil com remoções para a edição Pro pode abrir a ISO e consultar apenas a Pro, sem passar primeiro pela Home. Um perfil só de ajustes dispensa essa consulta. O tempo da primeira leitura ainda depende da mídia, do DISM, do armazenamento e dos filtros de arquivos.

### Verificação com Windows 11 Pro

O motor processou uma imagem Windows 11 Pro x64 em português do Brasil da build 26300.9457. O perfil continha 26 ajustes de Registro e 11 remoções de aplicativos provisionados. Essa edição era o índice 4 da mídia de origem. A tentativa inicial havia falhado na exclusão de `Windows\System32\OneDriveSetup.exe` com acesso negado. A versão corrigida removeu o instalador protegido da imagem montada.

Uma interrupção na desmontagem exigiu recuperar a sessão antes da exportação final. O verificador preservou uma cópia da WIM e confirmou a liberação com o DISM. A gravação nativa também revelou uma falha em `AddTree` com um caminho de origem de 261 caracteres. A correção usa caminhos estendidos ao entregar a árvore e os carregadores ao IMAPI2FS.

A ISO foi gravada sem ADK e reaberta em modo de leitura. A verificação conferiu o SHA-256, o catálogo El Torito, o arquivo de boot, a edição única no índice 1 e a igualdade entre a WIM exportada e a WIM contida na ISO. A leitura das hives da mídia final confirmou o tipo e o conteúdo de todos os 28 valores correspondentes aos 26 ajustes, incluindo `DisableFileSyncNGSC = 1` e o comando `OneDriveSetup` vazio no perfil padrão.

Na montagem final em modo de leitura, o DISM listou 36 aplicativos provisionados, ante 47 na origem. As 11 identidades solicitadas estavam ausentes. A lista também não continha pacotes com OneDrive no nome. A inspeção confirmou a ausência de `OneDriveSetup.exe` em `Windows\System32` e `Windows\SysWOW64`. Esses resultados descrevem a mídia offline. Instalações posteriores e atualizações do Windows podem modificar o conteúdo.

### O que ainda precisa de homologação

Ainda falta homologar a versão atual em mídia oficial, incluindo instalação, BIOS e UEFI, Secure Boot, drivers, aplicativos, atualizações e efeitos individuais das 261 fichas. Não há medições de FPS nesta revisão. Siga o [roteiro em VM](GUIA.md#roteiro-de-homologação-em-vm) para cada edição e revisão de Windows 10 ou 11 pretendida. Consulte as [referências técnicas](WinForge.KnowledgeBase/Referencias.md) para avaliar restrições e dependências.
