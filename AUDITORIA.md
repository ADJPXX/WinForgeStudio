# Relatório de auditoria do WinForge Studio

**Escopo** — ciclo de vida de processos, Registro offline, montagem, cópias temporárias, fila de provisionamento e fechamento da interface. A revisão abrange o Core, a base de conhecimento, os perfis, a interface WPF e o fluxo de publicação. O executável local é x64, autossuficiente, sem assinatura digital e solicita elevação pelo UAC.

## Revisão de confiabilidade e desempenho

| Situação identificada | Correção aplicada | Como verificar |
| --- | --- | --- |
| A tela Construir recriava os controles de todas as alterações a cada escolha. | A lista virtualizada mantém o cabeçalho e as linhas em uma área de rolagem. Os dois modelos visuais têm controles diferentes, por isso a lista não recicla o cabeçalho como resultado. | [Medição da interface](VALIDACAO.md#desempenho-com-inventário-carregado) e `UiPerformanceTests` |
| Várias mensagens consecutivas geravam atualizações de tela e os filtros repetiam a ordenação da mesma lista. | O console entrega um lote por agendamento do WPF, mantendo o histórico de exportação. A lista ordenada é renovada quando o inventário ou o filtro muda. | `UiPerformanceTests` |
| Um inventário parcial podia omitir aplicativos do perfil. Um programa repetido na fila era lido várias vezes. | A importação tenta completar o inventário se faltam identidades solicitadas. Cada arquivo local válido é examinado uma vez por resolução, com verificação do hash declarado em cada entrada. | `ImageWorkflowTests` e `ProfilePerformanceTests` |
| Erros em listagens extensas podiam ocasionar outro pico de memória. | O diagnóstico consulta o fim da saída e prioriza os erros. A captura usada em consultas bem-sucedidas mantém os limites anteriores. | `MediaOutputTests` |
| A preparação da ISO consultava o mesmo arquivo várias vezes. Uma falha ao excluir temporários podia ocultar o resultado já publicado. | A cópia reutiliza um único buffer e confere os tamanhos. A falha posterior à publicação indica o caminho e, no caso da ISO, o hash. A recuperação identifica apenas os nomes de cópias que pode liberar. | `MediaStagingTests` |
| Uma falha ao abrir outra mídia podia deixar a sessão sem a imagem anterior. | O aplicativo prepara e valida a candidata em pasta independente antes de liberar a anterior. Durante a troca, as duas cópias podem ocupar espaço em disco. | `ImageWorkflowTests` e `AuditRegressionTests` |
| Uma exportação sem alteração no conteúdo do Windows passava por trabalho intermediário desnecessário. | O Core exporta os índices escolhidos diretamente na ordem solicitada quando a imagem de instalação não precisa de edição. Mantém a etapa de compactação após modificações. | `AuditRegressionTests` |
| Um erro tardio de seleção, arquitetura ou conflito de automação podia invalidar uma edição já iniciada. | A preparação verifica os alvos DISM em lote, a arquitetura dos programas e os arquivos de automação já existentes antes das alterações correspondentes. | `MediaTests` e `ProvisionTests` |
| Um caminho estendido podia ocultar uma coincidência entre pastas. Uma resposta incompleta do DISM podia tornar a limpeza ambígua. | A validação compara caminhos equivalentes, verifica a propriedade da área de trabalho e preserva o diário se não houver confirmação suficiente para liberar a montagem. | `WimMountManagerTests`, `MediaTests` e `OfflineRegistrySessionTests` |
| O encerramento concorrente podia invalidar um identificador de processo ainda em espera. | A espera conserva uma cópia própria do identificador. O executor valida o tamanho da linha de comando antes de iniciar o processo. A espera por finalizadores pendentes é compartilhada. | `ProcessRunnerTests`, `MountProcessTests` e `OfflineRegistrySessionTests` |
| Arquivos incompletos ou setores de inicialização incorretos podiam passar pela verificação da mídia. | A cópia confere os tamanhos. A verificação da ISO compara os registros El Torito e os bytes dos carregadores BIOS e UEFI com a origem antes de liberar a saída. | `WindowsIsoTests` com mídia sintética |
| Um perfil podia repetir campos e uma gravação interrompida podia comprometer o destino. | O leitor rejeita propriedades repetidas. Perfis e exportações de log usam arquivo temporário na mesma pasta. O destino é substituído somente após o fechamento e a verificação de cancelamento. | `AuditRegressionTests` e `ProfileReuseTests` |
| A busca repetia a normalização a cada tecla e podia apontar para outra variante de idioma com o mesmo título. | A busca reaproveita termos indexados e abre o componente pela identidade completa. A interface mostra a identidade quando os títulos coincidem. | `AuditRegressionTests` e [medição local](VALIDACAO.md#desempenho-da-busca) |
| A proteção por nome bloqueava dois recursos opcionais de impressão mesmo quando eram alvos válidos. | A exceção aceita somente os nomes exatos `Printing-Foundation-Features` e `Printing-Foundation-InternetPrinting-Client` entre esses recursos. Pacotes críticos permanecem bloqueados. | `MediaTests` e `AuditRegressionTests` |
| O provisionamento relia instaladores grandes e repetia a busca pelo WinGet. | A preparação calcula SHA-256 durante a cópia, estabiliza a fila e publica cada arquivo gerado após a gravação. O script resolve o WinGet uma vez por fila e mantém a conferência antes da instalação. | `ProvisionTests` |
| O fluxo manual de publicação podia divergir da compilação local. | O workflow chama `build.ps1` e exige o executável e o arquivo SHA-256 antes de criar a release. | Compilação e testes locais. A execução remota no GitHub ainda precisa de validação. |

## Achados e correções

| Prioridade | Condição observada no código anterior | Correção e comportamento em falha |
| --- | --- | --- |
| Crítica | O encerramento do job após a saída normal de `dism.exe` também podia encerrar o `WimServ` de uma montagem em uso. A consulta seguinte indicava `Needs Remount` e o log registrava falha RPC `0x800706BA`. | [MountProcessLifetime](WinForge.Core/MountProcessLifetime.cs) conserva o job de montagem ou remontagem bem-sucedida durante a manutenção e recuperação. O fechamento do aplicativo continua protegido por `KILL_ON_JOB_CLOSE`. |
| Alta | O estado `Needs Remount` persistente depois de uma remontagem encerrava a recuperação antes de tentar o descarte. | O motor repete as consultas após 250, 500 e 1.000 ms. Na recuperação, tenta até três descartes direcionados com identidade conferida. Esse estado não autoriza commit nem limpeza global. |
| Crítica | A manutenção e os downloads iniciavam processos de forma independente. A saída abrupta do pai podia deixar descendentes ativos. | [ProcessRunner](WinForge.Core/ProcessRunner.cs) e [Win32JobObject](WinForge.Core/Win32JobObject.cs) criam um job por comando e associam o filho na criação. Se a associação falhar, o comando não roda solto. |
| Crítica | O cancelamento de várias gravações DISM e das chamadas de Registro dependia de término espontâneo. Um descendente podia reter um pipe depois da saída do pai. | O cancelamento normal solicita `Kill(entireProcessTree: true)`. O executor aguarda a saída da raiz, encerra membros restantes do job e consulta o número de processos ativos. Sem confirmação, sinaliza `ProcessCleanupException`. O Core não apaga os arquivos dessa operação e bloqueia a reutilização da sessão. |
| Alta | As chaves examinadas já tinham blocos `using`, mas o código mantinha a chave raiz durante todo o lote. O descarregamento usava quatro tentativas e podia ocultar a falha de escrita. | [OfflineRegistrySession](WinForge.Core/OfflineRegistrySession.cs) tem descarte síncrono e assíncrono idempotente. [OfflineRegistry](WinForge.Core/OfflineRegistry.cs) abre cada chave por operação. Uma falha registra a chave e o nome do valor, interrompe o lote e preserva ambos os diagnósticos se a descarga falhar. |
| Crítica | O marcador anterior era gravado diretamente. O sucesso do comando de desmontagem nem sempre era confirmado no inventário. Uma saída desconhecida do DISM podia parecer uma lista vazia. | [WimMountManager](WinForge.Core/Media/WimMountManager.cs) publica o diário antes de chamar o DISM. [DismFormat](WinForge.Core/Media/DismFormat.cs) exige a resposta completa em inglês. [OrphanCleanupService](WinForge.Core/Media/OrphanCleanupService.cs) confirma a identidade e consulta novamente o inventário antes de remover o registro. |
| Alta | A remoção de uma sessão da tabela de montagens não esperava uma operação do motor iniciada sem `await`. | [Servicing](WinForge.Core/Media/Servicing.cs) recusa trabalho novo, aguarda a operação registrada e propaga eventual erro antes do commit. Um leitor externo aberto pelo próprio chamador continua sob responsabilidade dele. |
| Alta | A sinalização visual de ocupação não garantia exclusão mútua para chamadas diretas, encerramento e recuperação. | [OperationGate](WinForge.Core/OperationGate.cs), [StudioSession](WinForge.Core/StudioSession.cs) e [Infrastructure](WinForge.UI/Infrastructure.cs) usam `SemaphoreSlim(1, 1)`. As operações concorrentes são rejeitadas. O fechamento espera o trabalho em curso e a liberação ocorre uma vez. |
| Alta | A limpeza de cópias podia mascarar o erro original. Uma árvore de drivers ancestral da montagem poderia incluir os próprios arquivos que estavam sendo editados. | [Failure](WinForge.Core/Failure.cs) conserva a causa primária e a secundária. [TemporaryTree](WinForge.Core/TemporaryTree.cs) valida o destino imediato, não segue links e preserva diários pendentes. A pesquisa de drivers rejeita sobreposição nos dois sentidos. |
| Média | A UI podia enfileirar um evento por linha, com histórico integral sem limite. | A fila do Dispatcher limita os lotes e a exibição. O histórico de exportação informa a omissão de linhas antigas. O limite é de 25 mil linhas ou 4 milhões de caracteres. |

## Contratos de liberação

### Registro offline

Cada arquivo recebe um identificador aleatório `HKLM\WinForge_<GUID>`. O marcador `.hive-<GUID>.lock` fica fora da árvore montada e é persistido antes de `reg load`. O código só recupera os identificadores vinculados ao trabalho e recusa marcadores ativos ou inválidos. Uma chave homônima inesperada não autoriza descarregar hives alheias.

O motor usa `SOFTWARE`, `SYSTEM`, `DEFAULT` e `Users\Default\NTUSER.DAT`. Nenhum campo da sessão contém `RegistryKey`. A consulta opcional ao ADK em [IsoMastering](WinForge.Core/Media/IsoMastering.cs) também tem escopo local. Ao finalizar, o código aguarda as escritas, fecha as chaves, executa `GC.Collect()`, `GC.WaitForPendingFinalizers()` e `GC.Collect()` numa tarefa separada. O tempo de espera é limitado a 10 segundos porque [a espera de finalizadores pode não terminar](https://learn.microsoft.com/en-us/dotnet/api/system.gc.waitforpendingfinalizers?view=net-8.0). Se excedido, a interface recebe um aviso e a recuperação prossegue.

O [reg unload](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/reg-unload) tem até seis tentativas. Os cinco intervalos são de 250, 500, 1.000, 2.000 e 2.000 ms. A confirmação enumera os nomes em HKLM sem reabrir a hive. Se ainda estiver presente, o marcador continua no disco e bloqueia a desmontagem.

### Instalador do OneDrive

Uma gravação da política de sincronização pode ser bem-sucedida mesmo quando o Windows nega a exclusão de `OneDriveSetup.exe` com o código `0x80070005`. [OneDriveInstaller](WinForge.Core/Media/OneDriveInstaller.cs) exige uma montagem ativa do próprio motor e limita a exclusão aos nomes em `Windows\System32` e `Windows\SysWOW64`. Se a abertura comum indicar acesso negado, a rotina usa o [privilégio de restauração](https://learn.microsoft.com/en-us/windows/win32/secauthz/privilege-constants) em uma cópia do token somente durante a abertura desse arquivo. A permissão do processo permanece inalterada.

A rotina confere o caminho final, os atributos e a marca de nova análise no mesmo identificador usado para [solicitar a exclusão](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle). O proprietário, as permissões e o atributo de somente leitura de outros hardlinks são preservados. O WinForge libera o identificador e confere a ausência do instalador. Erros de compartilhamento têm novas tentativas. A impossibilidade de confirmar a remoção impede o commit.

### Processos e arquivos

A [lista de atributos de criação](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute) associa o job antes de executar a ferramenta e limita a herança aos três canais padrão. O handle do job fica no pai. O [comportamento de encerramento do Job Object](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects) cobre seus membros quando o último handle é fechado. A espera pelo processo usa o sinal do kernel e `WaitForExitAsync`. A [contabilidade do job](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_basic_accounting_information) verifica os descendentes.

| Etapa | Limite por execução |
| --- | ---: |
| Registro | 45 segundos |
| Consulta do WinGet pelo PowerShell | 2 minutos |
| Descarte, remontagem e limpeza via DISM | 10 minutos |
| Consultas DISM | 15 minutos |
| Download via WinGet | 45 minutos |
| Demais operações DISM e geração pelo Oscdimg | 4 horas |
| Confirmação de encerramento do job | 30 segundos |
| Drenagem final dos canais | 15 segundos em geral. Após uma montagem ou remontagem bem-sucedida, 1 segundo quando o servidor mantém o canal aberto. |

São limites por chamada. Uma recuperação pode precisar de várias chamadas. Os leitores de saída e erro trabalham separadamente. Uma linha superior a 1.048.576 caracteres ou uma listagem integral superior a 67.108.864 caracteres interrompe a operação para evitar interpretar dados truncados.

O executor atende DISM, reg.exe, Oscdimg, WinGet e a consulta fixa do PowerShell. A abertura da pasta de logs usa o shell do Windows. A fila executada no Windows de destino é independente do processo que construiu a mídia.

[WindowsIso](WinForge.Core/Media/WindowsIso.cs) cria o UDF e o catálogo de inicialização com IMAPI2FS em segundo plano. A pasta de origem e os arquivos de boot usam caminhos absolutos estendidos, inclusive quando apenas um arquivo dentro de uma subpasta ultrapassa o limite dos caminhos convencionais. O gravador libera os objetos COM em ordem inversa e fecha o fluxo de saída antes da verificação estrutural. O arquivo temporário só recebe o nome definitivo quando as verificações passam. O Oscdimg permanece opcional para falhas COM.

Os streams de extração, cópia, hash e provisionamento têm escopos de descarte. O disco virtual da ISO usa `SafeFileHandle`. O motor não cria `FileSystemWatcher` na montagem. O arquivo de exclusão mútua da instância, o marcador do trabalho e os marcadores de hive ficam **fora** de `mount-<GUID>`.

### Recuperação de imagens

1. O aplicativo adquire a trava de instância em `%ProgramFiles%\WinForge Studio\Jobs`. O diário `active_mounts.json` fica na subpasta protegida do trabalho, ao lado da pasta de montagem. A área já tinha ACL para Administradores e SYSTEM. Isso evita usar um arquivo editável por um usuário comum como autorização para um processo elevado.
2. O gerenciador grava `Image`, `Index` e `Mount` em arquivo temporário, força a gravação e o renomeia no mesmo volume. Cada trabalho admite uma montagem por vez. O ESD de entrada é exportado para uma cópia WIM antes da manutenção.
   A inspeção de `install.wim` dentro de `Original\sources` usa `/ReadOnly /Optimize`. [WimPath](WinForge.Core/Media/WimPath.cs) verifica a [marca de nova análise do WIM](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-fscc/c8e77b37-3909-4fe6-a4ea-2b9d423b1ee4) dentro da imagem. Junções, links simbólicos e marcas desconhecidas continuam bloqueados.
3. A recuperação automática e o botão **Limpar montagens** na barra lateral liberam hives, verificam os marcadores antigos e novos, consultam o DISM e conferem diretório, imagem e índice. Se necessário, tentam `/Remount-Image` e depois `/Unmount-Image /Discard`. Uma operação de descarte já iniciada usa um token independente do cancelamento da interface. Para resíduos com diário validado e erro 145, a segunda consulta deve confirmar a ausência de montagens em toda a sessão. O isolamento move a pasta inteira para fora da sessão. Uma falha preserva o diário.
4. Somente se o alvo continuar inválido e for a única montagem identificada, o serviço tenta [/Cleanup-Mountpoints](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism-image-management-command-line-options-s14?view=windows-11#cleanup-mountpoints). O comando legado `/Cleanup-Wim` é a alternativa caso um novo inventário ainda comprove essa condição. Uma resposta desconhecida, hive pendente, montagem alheia conflitante ou pasta não vazia preserva os dados para diagnóstico.
5. A pasta de montagem só é apagada **sem recursão**. A recuperação manual do projeto atual mantém `Original` e as seleções. As cópias interrompidas de inspeção e construção podem ser excluídas após a confirmação.

![Recuperação no painel Imagem](docs/recuperacao.png)

## Testes e limites

A revisão de confiabilidade adicionou **64 casos xUnit** aos 792 anteriores. Os **856 testes** passaram no VSTest com .NET 10.0.15 e no xUnit com .NET 8.0.34 x64. A ampliação posterior do inventário e das opções do primeiro acesso foi validada separadamente. O [relatório de validação](VALIDACAO.md) discrimina as contagens e diferencia esses testes dos ensaios anteriores com Windows real. Para reproduzir a suíte com o runtime disponível, execute `.\build.ps1` na raiz da solução.

| Arquivo | Evidência |
| --- | --- |
| [ProcessRunnerTests.cs](WinForge.Tests/ProcessRunnerTests.cs) | Processos reais sem elevação, término do pai e neto, fechamento do job, cancelamento, timeout e pressão simultânea em stdout e stderr. |
| [MountProcessTests.cs](WinForge.Tests/MountProcessTests.cs) | Auxiliar real com canal herdado, saídas 0, 3010 e 87, falha de leitura, cancelamento e escopo restrito a montagem e remontagem. |
| [OfflineRegistrySessionTests.cs](WinForge.Tests/OfflineRegistrySessionTests.cs) | Marcadores reais em pasta temporária e acesso simulado a hives. Descarte concorrente, sequência de coleta, falhas de escrita, tentativas e confirmação da descarga. |
| [WimMountManagerTests.cs](WinForge.Tests/WimMountManagerTests.cs) | DISM simulado, falsos sucessos, erros de commit, diário legado, exclusão mútua e proteção de montagens alheias. |
| [ResilienceTests.cs](WinForge.Tests/ResilienceTests.cs) | 32 concorrentes, arquivo real mantido aberto, limpeza após bloqueio, espera por leitor, cópias interrompidas, proteção de caminhos e respostas incompletas. |
| [UiRecoveryTests.cs](WinForge.Tests/UiRecoveryTests.cs) | Ocupação, cancelamento único, fechamento durante trabalho, falhas compostas e limites do console e gravação do log de sessão. |

### Medição de handles

O [utilitário de medição](tools/WinForge.HandleCheck/Program.cs) usa o mesmo código do executor. Ele chama apenas `cmd.exe /d /c exit 0`. Para repetir em Windows x64 com o SDK do .NET, execute na pasta da solução o comando abaixo.

```powershell
dotnet run --project .\tools\WinForge.HandleCheck -c Release
```

Cada execução isolada faz 24 chamadas de aquecimento e dez lotes de 24 processos. A contagem inclui o runtime e o próprio diagnóstico.

| Ensaio | Após aquecimento e coleta | Após 240 processos, antes da coleta | Após coleta final |
| --- | ---: | ---: | ---: |
| 1 | 256 | 289 | 259 |
| 2 | 250 | 309 | 253 |
| 3 | 250 | 295 | 253 |

A diferença após a coleta foi de três handles nos três ensaios. A medição agregada não identifica os proprietários desses três handles e não prova ausência absoluta de vazamentos. As verificações de saída de processos e de liberação de arquivos são independentes dessa contagem.

### Homologação pendente

A correção de `Needs Remount` foi validada em uma sessão real de inspeção interrompida. O auxiliar permaneceu disponível após a remontagem e recebeu o pedido de descarte. O DISM concluiu a desmontagem e o aplicativo removeu a área temporária após conferir o inventário. Não houve carga de hive real nem encerramento forçado do aplicativo elevado nesse teste. Antivírus, filtros de sistema de arquivos, outros processos e uma ferramenta DISM externa iniciada entre a consulta e uma limpeza global ainda podem interferir. A trava do WinForge coordena as próprias sessões. Nenhum teste garante a liberação de handles pertencentes a terceiros.

Para validar em VM descartável, use uma cópia de mídia oficial, registre o inventário de referência, interrompa separadamente inspeção e edição e verifique a recuperação na reabertura. Compare `dism.exe /English /Get-MountedImageInfo` e as chaves temporárias do WinForge antes e depois. Teste também com um arquivo mantido aberto pelo laboratório, libere-o e repita a recuperação. Preserve diários e logs se persistir o erro `0xc1420117`. Valide o boot e a instalação conforme o [guia de homologação](GUIA.md#roteiro-de-homologação-em-vm).
