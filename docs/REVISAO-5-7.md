# Revisão por arquivo • lotes 5 a 7

A referência é a cópia local no início do lote 5. O repositório já tinha alterações dos lotes 1 a 4. A [matriz de aceite](../ESTABILIZACAO.md) e as [evidências](../VALIDACAO.md) distinguem o checkpoint desses lotes dos testes posteriores em VM. A correção de leitura do BootIndex e os resultados com a Pro 26300.9457 estão em [Estado atual](../VALIDACAO.md#estado-atual). As mudanças de arquivos compartilhados estão reunidas em uma linha por arquivo.

## Motor e catálogo

| Arquivo | Mudança e motivo |
| --- | --- |
| `WinForge.Core/Media/ResidueTree.cs` | Substitui o inventário inteiro em memória por percurso incremental, contagem, impressão digital e manifesto temporário privado para exclusão. Limita a profundidade a 256, o total a 4 milhões e o manifesto a 2 GiB. Reconfere a árvore antes de excluir. |
| `WinForge.Core/Media/ResidueEntry.cs` | Compara identidade física, metadados e hardlinks pelos handles. Permite leitura limitada de comprovantes e consultas de diagnóstico. |
| `WinForge.Core/IsolatedResidue.cs` | Varre as raízes conhecidas, informa contagem, progresso e falhas de medição. Confere procedência e consultas ao DISM antes da remoção explícita. |
| `WinForge.Core/WorkspaceStorage.cs` | Exige NTFS local, separação e espaço. Cria a raiz reservada com ACL administrativa desde o primeiro instante. Verifica marcador, proprietário, volume, ID de 128 bits e sincronização. Falha desconhecida de Cloud Files impede adotar o local. |
| `WinForge.Core/WorkspaceSession.cs` | Valida referências persistidas, conserva a raiz padrão e raízes anteriores, evita adotar caminhos arbitrários e separa recuperação manual da anterior. |
| `WinForge.Core/OperationGate.cs` | Compartilha a mesma exclusão mútua entre escolha de pasta, ações assíncronas e encerramento. |
| `WinForge.Core/StudioSession.cs` | Mantém reservas e valida caminhos de trabalho, origem e saída. Ao voltar à raiz padrão por falha, preserva sessões anteriores até a limpeza manual. Calcula o escopo das edições e integra avisos de automação, fixados e telemetria da ISO. |
| `WinForge.Core/Media/MediaEngine.cs` | Inclui a edição de boot.wim por particionamento na estimativa de espaço para construir a mídia. |
| `WinForge.Core/Provision/WinRe.cs` | Gera o plano de EFI, MSR, Windows e recuperação de 1.536 MiB com tipo e atributos GPT. Obtém o número de Windows da ordem do plano. Exige WinPE, UEFI e identificação do disco confirmado. |
| `WinForge.Core/Provision/Unattend.cs` | Usa RunSynchronous de windowsPE para o plano de disco, instala a edição de saída 1 na partição calculada e valida a resposta gerada. |
| `WinForge.Core/Provision/AnswerValidator.cs` | Confere o subconjunto gerado de componentes, passes, atributos, ordem, comandos e valores. Rejeita estruturas ou destinos inesperados. Não substitui o Windows SIM. |
| `WinForge.Core/Provision/SetupCompatibility.cs` | Cruza edição, idioma, arquitetura e build com as opções compartilhadas. Sinaliza incerteza de conta local e rede em builds recentes. |
| `WinForge.Core/Provision/SetupOptions.cs` | Revê validação de cultura e teclado, confirmação de disco, riscos do OOBE e explicação da limpeza da fila. |
| `WinForge.Core/BuildPreview.cs` | Explicita edição alterada, edições preservadas, efeitos compartilhados, plano de disco, fixados, programas e avisos. Oculta argumentos e senha. |
| `WinForge.Core/BuildReport.cs` | Registra edição de origem e de saída, avisos, política aplicável, gravador, bytes, fases em ms e repetição de 0xC0AAB138. Mantém dados pessoais fora da projeção. |
| `WinForge.Core/Profiles.cs` | Mantém leitura de perfis anteriores, valida os identificadores de fixados e rejeita resumos de diagnóstico na importação. |
| `WinForge.KnowledgeBase/StartPins.cs` | Define os seis destinos aceitos e gera ConfigureStartPins com applyOnce. Preserva a opção original com Configurações e Explorador. |
| `WinForge.KnowledgeBase/Metadata.cs` | Alinha a descrição e o detalhe técnico dos fixados à ação gerada. |
| `profiles/Win11-sem-promocoes-6-apps.json` | Acrescenta um perfil opcional com redução de sugestões e seis famílias no primeiro acesso. Mantém os fixados e o arquivo anterior. |
| `WinForge.Core/Media/AppExclusions.cs` | Gera estado atômico por usuário, consulta por -Status, retomada, contadores, logs cruzados e coordenação com a fila. Omite a política de fixados onde não há suporte identificado. |
| `WinForge.Core/Provision/InstallerJob.cs.txt` | Código incorporado para o Windows PowerShell. Usa Job Object para conter descendentes, aguardar conclusão e registrar PIDs no esgotamento de tempo. |
| `WinForge.Core/WinForge.Core.csproj` | Incorpora o código do Job sem inferir idioma do sufixo .cs no nome do recurso. |
| `WinForge.Core/Provision/Queue.cs` | Integra o Job, coordena scripts no primeiro acesso, registra falhas e mantém o modo de limpeza somente após sucesso da fila inteira. |
| `WinForge.Core/Provision/Downloads.cs` | Controla destinos HTTPS, redirecionamento, versão, tamanho, integridade e cancelamento. Indica a alternativa de arquivo local diante de erro. |
| `WinForge.Core/Provision/Software.cs` | Identifica a fonte comunitária do Visual C++ AIO e os limites de versão e dependências do WinGet. |
| `WinForge.Core/Media/IsoTelemetry.cs` | Centraliza medições de cada geração, repetição, gravador e aviso sobre chamadas COM síncronas. |
| `WinForge.Core/Media/WindowsIso.cs` | Mede AddTree, CreateResultImage, Stream e hash incremental. Confere cancelamento nas fronteiras das chamadas COM e relata o avanço em bytes. |
| `WinForge.Core/Media/IsoMastering.cs` | Consolida verificação UDF, escolha efetiva do gravador, segunda tentativa e alternativa Oscdimg quando compatível. |
| `WinForge.Core/DiagnosticBundle.cs` | Gera ZIP novo com limites de leitura, eventos filtrados, contexto de falhas e perfil reduzido. Linhas suspeitas de conter credenciais são descartadas inteiras. |
| `WinForge.Core/DiagnosticInventory.cs` | Consulta sessões e resíduos sem manutenção, com dados reduzidos e avisos de fontes indisponíveis. |
| `WinForge.Core/Media/WimMountManager.cs` | Disponibiliza dados do diário para a coleta em modo de leitura. |
| `WinForge.Core/OfflineRegistrySession.cs` | Documenta a descarga compartilhada por Dispose e DisposeAsync fora do contexto do chamador. |

## Interface

| Arquivo | Mudança e motivo |
| --- | --- |
| `WinForge.UI/Residues.cs` | Atualização explícita, progresso, totais medidos por volume, indicação de pastas incompletas, confirmação e diagnóstico copiável. |
| `WinForge.UI/WorkspacePreferences.cs` | Escolha de diretório e retorno ao padrão, espaço disponível e distinção entre área em uso e próxima abertura. |
| `WinForge.UI/RecoveryPreferences.cs` | Persiste as raízes junto à preferência anterior de recuperação e preserva compatibilidade de leitura. |
| `WinForge.UI/AppControls.cs` | Detecta seleções incompletas do OneDrive e oferece as três ações sem ampliar automaticamente um perfil legado. |
| `WinForge.UI/ProfileActions.cs` | Restaura e salva a seleção de fixados do perfil. |
| `WinForge.UI/Actions.cs` | Integra a confirmação destrutiva, as edições, o plano, os fixados e as ressalvas do OOBE. |
| `WinForge.UI/Rows.cs` | Mostra a restrição de edição e a substituição de todos os fixados diretamente na opção. |
| `WinForge.UI/Guide.cs` | Explica resíduos, área de trabalho, programas e diagnóstico no inspetor. |
| `WinForge.UI/StudioViewModel.cs` | Atualiza avisos, escopo da edição, compatibilidade e seleção quando muda o projeto. |
| `WinForge.UI/Infrastructure.cs` | Coordena progresso, aviso de espera pelo COM, comandos de diagnóstico e operações de disco sem reentrada. |
| `WinForge.UI/MainWindow.xaml` | Liga os comandos e avisos às telas de imagem, aplicativos, instalação, programas, construção e suporte. |
| `WinForge.UI/MainWindow.xaml.cs` | Integra seleção de pasta e fechamento da janela com o ciclo de vida da sessão. |
| `WinForge.UI/App.xaml.cs` | Evita que o descarte dos serviços dependa do Dispatcher quando o WPF já está saindo. Registra falhas e sinaliza erro no encerramento. |

## Testes e ferramentas

| Arquivo | O que verifica ou altera |
| --- | --- |
| `WinForge.Tests/ResidueSessionTests.cs` | Árvore grande, contagem, cancelamento, concorrência no sistema de arquivos e liberação de handles antes da segunda consulta. |
| `WinForge.Tests/AutomaticRecoveryUiTests.cs` | Comandos de manutenção e apresentação das evidências dos resíduos. |
| `WinForge.Tests/WorkspaceStorageTests.cs` | Separação de diretórios, sincronização, descritor de segurança e vínculo do comprovante à identidade real. |
| `WinForge.Tests/WorkspaceRecoveryTests.cs` | Recuperação entre raízes, contingência para SSD indisponível, marcadores inválidos, pastas homônimas e consulta diagnóstica. |
| `WinForge.Tests/RecoveryPreferencesTests.cs` | Persistência de pastas sem perder a preferência anterior. |
| `WinForge.Tests/WinReTests.cs` | Ordem do layout, espaço de recuperação, identificador, atributos, firmware, arquivo de respostas e destino da instalação. |
| `WinForge.Tests/SetupCompatibilityTests.cs` | Edições mantidas, restrições de build, arquitetura e idioma. |
| `WinForge.Tests/AnswerValidatorTests.cs` | Muta XML gerado para testar rejeição de componentes, passes, campos, comandos e destinos não autorizados. |
| `WinForge.Tests/ViewModelTests.cs` | Correspondência entre opções, prévia e fluxo de confirmação. |
| `WinForge.Tests/SessionTests.cs` | Liga o plano de instalação ao ciclo de geração da sessão. |
| `WinForge.Tests/ImageWorkflowTests.cs` | Escopo multi-edição, aviso de OneDrive, persistência dos fixados e restrições de instalação. |
| `WinForge.Tests/AppExclusionTests.cs` | Seleção do perfil de seis aplicativos, políticas e compatibilidade dos fixados. |
| `WinForge.Tests/WinForge.Tests.csproj` | Disponibiliza o perfil adicional à suíte. |
| `WinForge.Tests/ProvisionTests.cs` | Verifica o XML e o conteúdo efetivo dos scripts e da fila. |
| `WinForge.Tests/QueueProcessTests.cs` | Executa o PowerShell com processos inofensivos, inclusive um filho cujo pai termina antes do prazo. |
| `WinForge.Tests/FirstSignInStateTests.cs` | Executa a persistência e a retomada por família, contenção e logs com substitutos locais das operações Appx. |
| `WinForge.Tests/DownloadTests.cs` | Injeta respostas HTTP para verificar versão divergente, troca de destino, truncamento, hash, 404 e cancelamento. |
| `WinForge.Tests/BuildReportTests.cs` | Confere relatório, seleção de gravador, duração e ausência de dados privados. |
| `WinForge.Tests/WindowsIsoTests.cs` | Exercita o gravador do Windows com conteúdo sintético, telemetria e segunda tentativa induzida. |
| `WinForge.Tests/DiagnosticBundleTests.cs` | Reabre o ZIP, confere arquivos inacessíveis, cancelamento, não substituição e filtragem de segredos inclusive em forma de HRESULT. |
| `WinForge.Tests/UiRecoveryTests.cs` | Estado da UI, avisos e exportação durante o fluxo de recuperação. |
| `WinForge.Tests/OfflineRegistrySessionTests.cs` | Fechamento síncrono e assíncrono sem depender do contexto bloqueado. |
| `WinForge.Tests/ShutdownTests.cs` | Descarte de serviços durante o encerramento do WPF. |
| `WinForge.Tests/BuildScriptTests.cs` | Verifica argumentos do testhost autocontido, falhas que impedem publicação e arquivos de soma. |
| `tools/WinForge.HandleCheck/Program.cs` | Adiciona --ramp com aquecimento e três blocos medidos antes e depois de GC completo. |
| `Test-CatalogHost.ps1` | Acrescenta -SomenteCatalogo, confere cobertura e identidades sem consultar o Windows instalado. |
| `build.ps1` | Executa os testes autocontidos no runtime de destino antes do diagnóstico curto e da publicação. Restaura a variável de roll-forward. |
| `.github/workflows/release.yml` | Declara instalação das versões 8 e 10, chama o script compartilhado e confere os dois arquivos de soma antes dos anexos. |

## Documentação

| Arquivo | Conteúdo |
| --- | --- |
| `README.md` | Compilação, diagnóstico, perfil opcional e links de uso. |
| `GUIA.md` | Passos e limitações das operações novas, incluindo os dois scripts e o comportamento do gravador. |
| `ESTABILIZACAO.md` | Matriz atual de aceite e separação dos lotes anteriores. |
| `VALIDACAO.md` | Evidências da revisão, identidade do executável e arquivo histórico. |
| `docs/HOMOLOGACAO.md` | Proposta de laboratório com comandos que dependem de autorização e checklist da VM. |
| `docs/REVISAO-5-7.md` | Inventário de mudanças a partir da referência local do início do lote 5. |
