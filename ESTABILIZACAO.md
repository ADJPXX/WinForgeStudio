# WinForge Studio • Estabilização

## Matriz atual

**30/12/2026.** A [validação](VALIDACAO.md#estado-atual) identifica o pacote e os testes. O [relatório dos lotes 5 a 7](docs/REVISAO-5-7.md) antecede a correção de boot e o [laboratório em Hyper-V](docs/HOMOLOGACAO.md). As evidências de instalação e boot em VM correspondem à publicação anterior, de hash iniciado em `BDE8169`. A revisão `DE25D66` foi verificada por automação, processos locais e ISOs sintéticas gravadas com IMAPI2. Ainda falta repetir os cenários de VM com esse executável.

| Área | Estado | Evidência e limite |
| --- | --- | --- |
| A • Imagem | [INCOMPLETO / PARCIAL / COM BUG] | Abertura, seleção de edições, montagem, cancelamento, commit e recuperação reais. A consulta Cloud Files bloqueou a pasta NTFS personalizada. Conversão ESD não ensaiada nesta mídia. |
| B • Aplicativos | [INCOMPLETO / PARCIAL / COM BUG] | Remoção do OneDriveSetup protegido e políticas verificadas. Sete famílias ausentes, inclusive após reinício com internet. Falta ensaio de exclusão de uma família inicialmente presente. |
| C • Programas | [IMPLEMENTADO MAS NÃO VALIDADO EM ISO REAL] | O leitor da fila validou o hash do manifesto, a retomada e o tratamento de falha no log secundário em PowerShell isolado. Na versão anterior, script e MSI foram instalados por FirstLogonCommands e SetupComplete em ensaios separados. PowerShell 7.6.11 executado. Outros instaladores e provedores de download exigem testes próprios. |
| D • Instalação | [IMPLEMENTADO MAS NÃO VALIDADO EM ISO REAL] | A preservação das opções confirmadas foi testada em automação. A VM anterior usou Pro 26300.9457 com conta local e OOBE com e sem rede. WinRE iniciou sem DVD após o plano GPT automático. Sem extrapolar para outras builds. |
| E • Registro e serviços | [INCOMPLETO / PARCIAL / COM BUG] | Políticas do OneDrive e de conteúdo conferidas antes e após o primeiro acesso e reinício. Os demais ajustes e serviços exigem validação individual. |
| F • Drivers e atualizações | [INCOMPLETO / PARCIAL / COM BUG] | Sem ensaio de assinatura, arquitetura, dependências, ordem e aplicabilidade de cada pacote na imagem de destino. |
| G • Perfis e mídia | [INCOMPLETO / PARCIAL / COM BUG] | Na revisão atual, os testes cobriram preservação do JSON, integridade da fila na UDF e gravação sintética acima de 8 GiB. No laboratório anterior foram verificados o perfil de seis apps, IMAPI2, dois índices, SWM e inicialização em VM. A mídia manual iniciou o Windows Setup em português em BIOS legado e em UEFI com Secure Boot. Foram duas instalações completas em UEFI. O ensaio em BIOS terminou na seleção de idioma. Oscdimg indisponível na VM de manutenção. |
| Inspetor e interface | [INCOMPLETO / PARCIAL / COM BUG] | Comandos, avisos e prévia cobertos por testes. Falta avaliação interativa de F1, DPI, teclado e fluidez nos monitores de destino. |
| Publicação local | [FUNCIONA E VERIFICADO] | SDK 10.0.404, suíte .NET 8.0.34 autocontida, 1.410 testes aprovados nas duas execuções finais e duas somas conferidas. |
| CI e distribuição | [INCOMPLETO / PARCIAL / COM BUG] | Configuração alinhada ao build local. O workflow manual e os anexos remotos ainda não foram executados nesta revisão. |

### Decisões preservadas

- O IMAPI2 continua no processo do aplicativo. Durante AddTree e CreateResultImage, o cancelamento aguarda o retorno do Windows. O relatório distingue gravador, fases, bytes e repetição.
- A divisão de disco fica desativada por padrão. A dupla confirmação autoriza o plano WinPE de uma única geração. A posição de Windows acompanha a ordem do plano. A reserva final de 1.536 MiB não comprova que o Windows ativou o WinRE.
- O perfil pessoal e o perfil original de promoções permanecem independentes da opção adicional. O ajuste legado de OneDrive não habilita silenciosamente as outras duas ações. A política de fixados substitui toda a lista nas edições compatíveis. O Home fica fora dessa política.
- O diagnóstico filtra o conteúdo antes de escrever o ZIP. O JSON de diagnóstico serve apenas para consulta. O perfil reutilizável continua disponível em **Salvar JSON**.

## Arquivo histórico

### Lotes 1 a 4

**Decisão de uso** — A publicação local pode seguir para avaliação em laboratório. O uso em máquina física continua pendente de instalação completa em VM com a mídia, a edição e a revisão pretendidas. A [auditoria inicial](AUDITORIA-FASE-1.md) descreve a situação anterior. Os ensaios históricos de [VALIDACAO.md](VALIDACAO.md) pertencem às respectivas versões.

### Matriz de aceite

| Área | Estado | Evidência que ainda falta |
| --- | --- | --- |
| A • Imagem | [IMPLEMENTADO MAS NÃO VALIDADO EM ISO REAL] | Reabrir exportações WIM e ESD com várias edições. Confirmar ordem, conteúdo, espaço e liberação do WimServ após cancelamento. |
| B • Apps e recursos | [INCOMPLETO / PARCIAL / COM BUG] | Conferir famílias, recursos e pacotes por edição. O primeiro acesso cobre o instante de execução do RunOnce. Ofertas posteriores à conexão podem reaparecer. |
| C • Programas | [INCOMPLETO / PARCIAL / COM BUG] | Validar downloads e os dois contextos de execução. A fila exige revisão manual de dependências e dos argumentos silenciosos. |
| D • Instalação | [IMPLEMENTADO MAS NÃO VALIDADO EM ISO REAL] | Validar XML, idiomas, conta local, LabConfig e telas do OOBE por edição e revisão, com e sem rede. |
| E • Registro e serviços | [IMPLEMENTADO MAS NÃO VALIDADO EM ISO REAL] | Reabrir as hives após o commit, verificar a descarga e comparar valores efetivos após OOBE, reinício e criação de outra conta. |
| F • Integrações | [INCOMPLETO / PARCIAL / COM BUG] | A validação dos arquivos não comprova assinatura, arquitetura de cada driver, dependências nem aplicabilidade de cada atualização. |
| G • Perfis e ISO | [INCOMPLETO / PARCIAL / COM BUG] | Validar mídia grande nos dois gravadores, instalação com SWM e boot nos firmwares compatíveis. Falta medir a experiência completa da interface em máquina física com perfis mistos e filas grandes. |
| Inspetor e WPF | [INCOMPLETO / PARCIAL / COM BUG] | Conferir F1, teclado, DPI, fluidez e avisos de compatibilidade. Faltam evidências do efeito individual das 261 fichas. |
| Publicação local | [FUNCIONA E VERIFICADO] | Escopo restrito ao executável autocontido win-x64 e aos arquivos de soma locais. |
| CI e release remoto | [INCOMPLETO / PARCIAL / COM BUG] | Executar o fluxo manual no GitHub Actions e conferir os três anexos da mesma publicação. |

### Causas e alterações por arquivo

Os caminhos curtos de motor, mídia e provisionamento partem de `WinForge.Core`. Os arquivos de cada grupo compartilham a correção indicada.

#### Lote 1 • Proteções e ciclo da mídia

- **Identidade de aplicativos** — `Media/DismFormat.cs`, `ImageAppInventory.cs` e `AppExclusions.cs` corrigem três riscos da auditoria. CBS e Core passam a integrar as proteções. O catálogo e o script por conta comparam a família com o publicador. Uma resposta Appx parcial pode ajudar na inspeção, mas bloqueia a remoção. `DesktopInventory.cs` e `StartInventory.cs` registram ausências de dados opcionais.
- **Cancelamento e recuperação** — `ProcessRunner.cs`, `Media/Mounts.cs`, `WimMountManager.cs`, `OrphanCleanupService.cs` e `StudioSession.cs` tratam o risco de interromper a própria desmontagem ou retirar o diário antes de liberar os auxiliares. O cancelamento vale até o início da liberação protegida. O motor reconfere o diário e conserva a pendência em caso de dúvida. A limpeza global exige a via manual e nova identificação de uma única montagem inválida.
- **Origem e destino** — A numeração dos índices podia coincidir após troca do arquivo avulso. `Media/Servicing.cs` reconfere conteúdo e metadados sob bloqueio de leitura. `MediaPathLease.cs`, `MediaEngine.cs`, `IsoSource.cs` e `StudioSession.cs` restringem caminhos redirecionados, estimam o pico por volume, conferem a cópia e revalidam o destino antes da publicação. Compressão e downloads ainda podem alterar o espaço necessário.
- **OneDrive** — O ajuste antigo cobria instaladores e sincronização. `Media/OneDriveInstaller.cs`, `WinForge.KnowledgeBase/Privacy.cs`, `Catalog.cs` e `WinForge.UI/AppControls.cs` separam o diagnóstico dos arquivos, o bloqueio de novas adesões ao backup de pastas e a família OneDriveSync. A ação completa exige confirmação. O marcador legado `priv-remove-onedrive` com valor `0` mantém o alcance original.
- **Integridade da ISO** — O catálogo de boot isolado deixava o conteúdo da mídia sem conferência. `Media/IsoMastering.cs`, `WindowsIso.cs` e `UdfVerifier.cs` conferem setores, entradas El Torito, bytes dos carregadores e conteúdo dos arquivos críticos na UDF antes de publicar. Chamadas COM síncronas podem adiar o cancelamento.

#### Lote 2 • Perfis e espera pelo DISM

- `Profiles.cs`, `WinForge.UI/ProfileActions.cs`, `ProfileApps.cs`, `Inventory.cs` e `Actions.cs` separam a abertura do JSON da inspeção que antes podia montar a mídia. Pedidos pendentes ficam em **Do JSON**. A sessão reaproveita leituras válidas da mesma ISO por edição. A geração reconfere os instaladores e o lote de componentes após as atualizações. Revise referências externas omitidas por indisponibilidade antes de salvar outra cópia.
- `Media/MountProgress.cs`, `MediaEngine.cs` e `WinForge.UI/Infrastructure.cs` reiniciam a indicação a cada comando DISM e informam a espera a cada 15 segundos sem mudança. Uma barra parada em 93% ou 94% por si só não demonstra travamento.

#### Lote 3 • Instalação, prévia e saída

- `Provision/Downloads.cs`, `Software.cs` e `Queue.cs` limitam downloads, rejeitam respostas incompletas e arquivos extras do WinGet e controlam a espera por instalador. A fila registra o retorno e usa marcadores por plano para pular etapas concluídas em nova execução. A limpeza opcional só começa após o sucesso da fila e preserva cópias alteradas.
- `Provision/SetupCompatibility.cs`, `SetupOptions.cs`, `Unattend.cs` e `WinForge.UI/Actions.cs` confrontam o XML compartilhado com arquitetura, idioma e índice de boot conhecidos. Há avisos de OOBE por versão e confirmação específica de apagamento. `Media/Servicing.cs` verifica as fontes de integração. A interface permite ordenar os itens de cada grupo. Ao editar install.wim, o motor integra MSU e CAB antes dos INF.
- `OfflineRegistry.cs`, `Media/RegistryPreview.cs` e `BuildPreview.cs` tratam a escolha do conjunto de controle e a ausência do valor anterior. A edição de serviço exige `Start` DWORD existente. **Conferir plano** pode montar a origem em leitura e mostra valores, comandos, fila e XML com senha mascarada. Uma atualização posterior pode mudar esse estado.
- `WinForge.KnowledgeBase/Compatibility.cs`, `Components.cs`, `Metadata.cs`, `TweakMetadata.cs`, `Referencias.md` e `Catalogo.json` incorporam limites conhecidos de edição e revisão, inclusive para o primeiro acesso. O alerta de suporte depende dos metadados disponíveis.
- `Media/SplitImage.cs`, `IsoMastering.cs` e `BuildReport.cs` acrescentam divisão de WIM na saída ISO, conferência da identidade e sequência dos segmentos, escolha de gravador, rótulo e relatório de etapas. A falha ao gravar `<saída>.report.json` preserva a mídia publicada e gera aviso.

#### Lote 4 • Resíduos, interface e publicação

- `IsolatedResidue.cs`, `Media/ResidueEntry.cs`, `ResidueOrigin.cs`, `ResidueTree.cs` e `WinForge.UI/Residues.cs` dão visibilidade às pastas isoladas após `0x80070091`. A exclusão permanente é separada e exige confirmação, procedência, identidade física, inventário estável, ausência de hives pendentes e duas consultas ao DISM. A recuperação automática preserva os resíduos.
- `WinForge.UI/MainWindow.xaml`, `MainWindow.xaml.cs`, `Guide.cs`, `Rows.cs`, `StudioViewModel.cs` e `Actions.cs` acrescentam filtro de primeiro acesso, comparação antes da troca de preset, avisos no inspetor e reciclagem de itens na fila, integrações e console.
- `WinForgeStudio.sln`, `WinForge.Core.csproj` e `tools/WinForge.HandleCheck/` corrigem a dependência ausente da ferramenta antes compilada à parte. `build.ps1` executa o diagnóstico curto, resolve a saída a partir da pasta de chamada e gera os dois arquivos de soma. `.github/workflows/release.yml` confere ambos antes de anexar o executável e as somas.
- `WinForge.Tests/` reúne as regressões de identidade, montagem, resíduos, perfis, fronteiras de mídia, fila, Setup, catálogo, UDF, SWM, relatório e publicação. [README.md](README.md), [GUIA.md](GUIA.md) e [VALIDACAO.md](VALIDACAO.md) distinguem operação, limites e histórico.

### Roteiro de homologação em laboratório

1. **Preparação** — Use uma VM de controle com mídia original e outra com snapshot e um único disco descartável. Registre versão, revisão, edição, arquitetura, idioma, perfil, gravador e índices. Separe Windows 10 e Windows 11 nas famílias 26100, 26200 e 26300. Valide o XML com a imagem correspondente. Use senha temporária exclusiva, pois o XML final a contém em texto legível.
2. **Manutenção** — Em cópias descartáveis, compare WIM e ESD, edição principal no índice 1 e adicionais preservadas. Simule cancelamento antes e durante a desmontagem, `Needs Remount` e `0x80070091`. Verifique a liberação de hives e processos, os diários pendentes e a preservação de pastas sem origem comprovada. Guarde `%LOCALAPPDATA%\WinForge\Logs` e o relatório da saída.
3. **Boot e instalação** — Compare IMAPI2 e Oscdimg quando disponível. Inclua uma mídia acima de 8 GiB e um WIM acima de 4 GiB. Teste a instalação com todas as partes SWM juntas em FAT32. Inicie em UEFI com e sem prompt, com Secure Boot quando aplicável, e em BIOS legado compatível em VM separada. Use particionamento manual. Confirme armazenamento, edição instalada e primeiro reinício sem retornar ao instalador.
4. **Primeira conta** — Faça instalações separadas com e sem rede no OOBE. Confira idioma, ABNT2, fuso, conta local, fim do logon automático, drivers e serviços. Registre separadamente provisionamento, pacotes da conta, atalhos e fixados de WhatsApp, Adobe Express, LinkedIn e Spotify. Guarde `WinForge.apps.json` e `%LOCALAPPDATA%\WinForge-Apps.log` por conta.
5. **OneDrive e rede** — Compare um plano legado e o completo. Confira `OneDriveSetup.exe` em `System32` e `SysWOW64`, `Run\OneDriveSetup`, `DisableFileSyncNGSC`, `KFMBlockOptIn` e `Microsoft.OneDriveSync_8wekyb3d8bbwe` conforme o plano. Pastas já redirecionadas devem permanecer no lugar. Conecte a rede, reinicie, aplique o Windows Update e crie uma segunda conta. Repita os inventários e diferencie uma oferta nova de um ícone residual. Confira Iniciar, Explorer, pesquisa, Configurações, Store e WinGet.
6. **Programas** — Em instalações distintas, compare `SetupComplete.cmd` e `FirstLogonCommands`. Confira ordem, retorno `3010`, dependência ausente, falha, prazo, retomada e limpeza. Consulte `%SystemRoot%\Temp\WinForge_Setup.log` ou `WinForge_Setup-<identificador>.log`. Verifique processos restantes antes de repetir uma etapa interrompida. `Scheduled` indica agendamento. `RemovalVerified` confirma a consulta offline. Registre o resultado observado no destino para cada edição.

### Evidências da revisão final

Todos os caminhos dos registros abaixo partem de `artifacts\auditoria-fase1-1798403841548`, uma pasta local de laboratório excluída do Git. Os arquivos de cada ponto de controle têm os sufixos `-build.log` e `-test.log`. Os relatórios xUnit estão em `tests\<identificador>.trx`. Só entram na tabela as execuções completas aprovadas de cada etapa. Cada contagem substitui a anterior.

| Lote | Registro | Aprovados | Escopo |
|---|---|---:|---|
| 1.1 | L1-1 | 1.117 | Identidade de pacotes e proteção de componentes |
| 1.2 | L1-2 | 1.133 | Montagem, processos e descarte |
| 1.3 | L1-3b | 1.150 | Fronteiras de arquivos, volumes e OneDrive |
| 1.4 | L1-4 | 1.183 | Gravação UDF e conferência do conteúdo |
| 2 | L2 | 1.198 | Perfis, trabalho adiado, sessão e progresso |
| 3.1 | L3-1b | 1.202 | Fila de aplicativos, logs e divisão SWM |
| 3.2 | L3-2 | 1.220 | Compatibilidade de instalação e integrações |
| 3.3 | L3-3 | 1.254 | Catálogo e restrições de edição e revisão |
| 3.4 | L3-4 | 1.261 | Prévia e relatório da geração |
| 4.1 | L4-1h | 1.285 | Resíduos, interface e teste concorrente |
| 4.2 | L4-2b | 1.288 | Solução com cinco projetos e publicação |
| 4.2, nova validação | L4-2c e net8-b | 1.288 | Inicialização do IMAPI2 no runtime disponível e no .NET 8 autocontido |
| 4.3 | L4-3 e net8-final | 1.289 | Gravação com verificação independente e modo opcional de 8 GiB |

#### A · Validação automatizada e simulada

- **Perfis.** O teste `MeasureReviewWithoutMountOrInstallerContentRead` em `tests\L2.trx` registrou 25 amostras aquecidas. Os tempos de mediana e P95 foram 0,29 e 0,37 ms no caso pequeno, 0,34 e 0,40 ms no caso misto e 10,10 e 23,30 ms com 200 referências ao mesmo arquivo bloqueado de 16 MiB. O ensaio mede a revisão de perfil com sessão controlada. Não inclui a abertura visual, o custo de um disco externo ou o DISM. O código mantém o inventário por edição apenas durante a sessão da ISO, sem preservar uma montagem ativa para cache. O perfil versionado ficou intacto. Nenhum JSON pessoal foi aberto.
- **Inventário.** `Catalogo.json` tem 261 IDs únicos, incluindo 96 fichas Appx, 22 recursos opcionais, 28 recursos sob demanda, 6 pacotes de sistema e 26 serviços. O restante cobre ajustes e comandos. Os quatro presets foram verificados. As 261 fichas não são uma previsão de quantos aplicativos haverá em cada ISO. Itens atuais são determinados pela leitura da imagem. Não é seguro concluir que um fixado corresponde a um pacote provisionado.
- **OneDrive.** O plano completo exige a confirmação das ações de `priv-remove-onedrive`, `priv-block-onedrive-folder-move` e `appx-onedrive-sync`. A última procura a família também no primeiro acesso. Preservar o valor legado `0` evita ampliar a remoção sem consentimento. O motor usa um handle para o instalador offline, com verificação do destino, tentativas limitadas para bloqueios e privilégio em token restrito à operação quando necessário. Ensaios com arquivos locais não reproduzem todas as ACLs de uma WIM.
- **Montagens.** `active_mounts.json` mantém caminho, índice e imagem por área de trabalho. O bloqueio exclusivo de `.winforge` determina se a sessão está ocupada, evitando depender de PID reutilizado. Erro de acesso não autoriza apagar. O isolamento preserva pastas cuja remoção não pôde ser confirmada. A exclusão separada exige origem comprovada e identidade de 128 bits em NTFS ou ReFS. Árvores com mais de 16.384 entradas, links ou dados divergentes permanecem protegidas. A área de montagem do Windows continua exigindo NTFS.
- **Registro e processos.** `Select\Default` tem precedência para o próximo boot e `Select\Current` é a alternativa. Sem ambos, o motor não assume 001. O descarte de hives e os erros de reg unload foram exercitados com acesso controlado. `Win32JobObject` e `MountProcessLifetime` permanecem. A linha de comando nativa é montada com regras de aspas do Windows para `CreateProcessW`. Não se usa `ProcessStartInfo.ArgumentList` nesse percurso. Os testes cobrem Unicode, aspas, barras finais, cancelamento, pipes e retenção de auxiliares. O comportamento do WimServ real continua pendente.
- **Integridade.** A revisão de arquivos rastreados e novos incluiu conflitos, espaços extras, capturas vazias, esperas, handles e uso de Registro. As aberturas de `RegistryKey` encontradas usam escopo local. Há testes imediatos de disponibilidade com `Wait(0)`. Permanecem adaptações síncronas de descarte em `OfflineRegistrySession.Dispose` e na saída de `App.xaml.cs`. Não há garantia estática contra travas externas. O relatório de build distingue trabalho offline de agendamento no destino, preserva segredos da conta e omite argumentos. Para uma fila com downloads, nem todo hash é conhecido no catálogo antes da preparação.

#### B · Execuções reais no Windows sem elevação

- **IMAPI2.** Em `L4-1f` e depois no ensaio `net8`, a criação COM chegou a falhar com `0xC0AAB138`. A segunda pilha aponta para o próprio construtor, antes de definir `WorkingDirectory`. A pasta exclusiva sozinha não cobria esse intervalo. `WindowsIso.WriteAsync` agora coordena a inicialização no processo, cria uma pasta por tentativa e permite uma repetição após 350 ms exclusivamente para esse código, antes de a saída existir. O teste e o motor usam a mesma função. A hipótese de disputa do temporário é compatível com as falhas observadas. Não se comprovou a causa interna do COM. Após a correção, cinco rodadas de 22 casos de gravação e UDF passaram no .NET 8, inclusive gravações simultâneas. Registros em `imapi-stress-1.log` até `imapi-stress-5.log`.
- **Arquivo grande.** Com `WINFORGE_TEST_LARGE_ISO=1`, o caso `StreamsUnalignedInstallAcrossBoundariesAndChecksBothDigests` em `tests\net8-final.trx` gravou uma ISO de 8.594.194.432 bytes com um arquivo de instalação sintético de 8.590.034.595 bytes. A UDF foi lida em blocos e os hashes do arquivo original, do conteúdo dentro da ISO e da saída foram conferidos. SHA-256 da **ISO sintética descartada** `15FDBDEFA54154D972CBC2B05FAB9E416A71BA16FABED7667C3B37F2BB5A0B4E`. Os bytes nos limites são aleatórios. O hash muda por execução. Os arquivos de boot são sintéticos. Não houve boot, inicialização do Windows, validação da cadeia de assinatura EFI ou uso de ADK. O procedimento repetível está em [VALIDACAO.md](VALIDACAO.md).
- **Processos.** O diagnóstico longo `HandleCheck-4.2.log` executou 24 aquecimentos e mais 240 comandos inofensivos pelo executor. Foram 261 handles após aquecimento e coleta, 313 nas quatro últimas medições sem coleta e 267 na coleta final. A diferença de +6 inclui o runtime. Esta amostra não demonstra ausência de vazamentos nem identifica por si só um vazamento.
- **PowerShell.** O teste em Windows PowerShell reproduziu a indisponibilidade de `Get-FileHash` com caminho de módulos herdado. `build.ps1` importa o módulo Utility do próprio Desktop PowerShell. A fila também explicita os módulos internos. Foram executados o script de compilação real e testes isolados de falha e retomada da fila. O controle de prazo da fila não assegura que um instalador de terceiros termine todos os processos que criou.
- **WPF.** O layout das nove telas foi medido sem mostrar a janela, com recursos reais e sessão de teste. Em 650 × 540, 1410 × 900 e 3840 × 2160, a lista de ajustes materializou 6, 10 e 30 de 83 itens. A fila materializou 3 de 200 nos três tamanhos e a revisão 1, 2 e 23 de 201. Isso verifica a reciclagem nas condições medidas, sem certificar escala, legibilidade ou latência visual.

#### Compilação e testes Release

SDK 10.0.404, alvo `net8.0-windows` x64. A solução usa o runtime disponível com `DOTNET_ROLL_FORWARD=Major` no ambiente de teste. A suíte autocontida adicional inclui Microsoft.NETCore.App e Microsoft.WindowsDesktop.App 8.0.34 e dispensa esse ajuste. Dependências locais e saídas isoladas. Os resumos a seguir são transcrições das últimas linhas. As saídas completas ficam em `L4-3-build.log`, `L4-3-test.log` e `suite-net8-final.log`.

```powershell
dotnet build WinForgeStudio.sln -c Release -m:1 -nr:false -p:UseSharedCompilation=false --nologo
dotnet test WinForgeStudio.sln -c Release --no-build --no-restore -m:1 -nr:false --nologo --logger "trx;LogFileName=L4-3.trx" --results-directory "$stage\tests"
```

```text
Compilação com êxito.
    0 Aviso(s)
    0 Erro(s)

Tempo Decorrido 00:00:02.86

Aprovado!  – Com falha:     0, Aprovado:  1289, Ignorado:     0, Total:  1289, Duração: 30 s - WinForge.Tests.dll (net8.0)
```

A execução estendida do projeto de testes com `-r win-x64 -p:SelfContained=true` e mídia grande terminou assim.

```text
Aprovado!  – Com falha:     0, Aprovado:  1289, Ignorado:     0, Total:  1289, Duração: 38 s - WinForge.Tests.dll (net8.0)
```

#### Executável publicado localmente

- `build.ps1 -Configuration Release` foi executado em `publicacao-e04f0cf7` com fontes conferidos por SHA-256 e saída independente. Consulte `publicacao-e04f0cf7\publicacao.log`. O script executou os 1.289 testes com sucesso, rodou `WinForge.HandleCheck --quick` com 24 processos e terminou a contagem curta em 263 handles, variação zero após coleta. A publicação autocontida usa o nome `WinForge.Studio.exe`, manifesto de elevação e `PerMonitorV2`.
- Arquivo final em `artifacts\win-x64\WinForge.Studio.exe`, 72.247.080 bytes. `WinForge.Studio.exe.sha256` e `SHA256SUMS.txt` conferidos novamente depois da cópia. O executável anterior e a soma estão em `publicacao-e04f0cf7\anterior`.
- SHA-256 do executável final `A29EE57D9092065237DE8F9A3F7EEB1037C46D98EBE3A384F22BA1EE479389BE`.
- O job do GitHub recebe a pasta `publish` pelo argumento `-Output`. O caminho padrão local é `artifacts\win-x64`. A validação local não criou tag, commit ou release remota.

#### C · O que continua pendente

Os lotes locais estão compilados e testados. O roteiro de homologação acima continua aberto. Nenhuma instalação com ISO oficial ou operação administrativa real foi feita nesta rodada. Antes de alegar compatibilidade com Windows 10, 11 24H2, 25H2 ou 26300.x, execute os ensaios na revisão pretendida e anexe os logs. Compare cada ajuste com uma imagem de controle, inclusive depois de atualizações. Instalação automática com apagamento de disco requer autorização específica e disco virtual descartável separado. Os resultados de laboratório não autorizam alterar o Windows em uso ou apagar dados.

O gravador automático só recorre ao ADK para indisponibilidade compatível da interface COM. Erro de dados, arquivo, espaço ou cancelamento não aciona outro gravador. O split para FAT32 atua sobre WIM em saída ISO, com conferência do conjunto SWM e dos limites de tamanho. O arquivo ISO resultante ainda pode exceder 4 GiB. Os testes do conjunto SWM não substituem dividir uma WIM real com DISM e concluir a instalação pelo pendrive.
