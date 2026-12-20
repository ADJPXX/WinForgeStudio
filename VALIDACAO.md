# Relatório de validação do WinForge Studio

## Resultado da compilação e dos testes

A solução foi compilada em Release para Windows x64 com SDK .NET 10.0.404 e alvo `net8.0-windows`. O VSTest executou **998 testes aprovados, nenhuma falha e nenhum teste ignorado** com .NET 10.0.15. A compilação teve zero avisos e erros. O executável autossuficiente inclui o .NET 8. O [relatório de auditoria](AUDITORIA.md) registra a etapa anterior de revisão.

| Conjunto | Testes | Escopo |
| --- | ---: | --- |
| AppExclusionTests | 24 | Identidades exatas, perfis, lista de fixados, famílias por publicador, proteção de pacotes e conferência após remoção |
| AuditRegressionTests | 23 | Perfis ambíguos, escrita atômica, caminhos estendidos, seleção de componentes, busca e exportação direta |
| AutomaticRecoveryTests | 25 | Bloqueios transitórios, limites de tentativas, exclusão mútua, cancelamento, falhas simultâneas e preservação do erro ao gerar |
| AutomaticRecoveryUiTests | 8 | Comando WPF, preferência na inicialização, arquivo JSON bloqueado e inventário Appx parcial |
| CatalogTests | 272 | Fichas, operações de Registro, serviços, componentes e perfis |
| DesktopInventoryTests | 9 | Leitura offline das duas chaves Uninstall em hives de teste, cancelamento e entradas inválidas |
| MetadataTests | 272 | Contrato de cada ficha, distribuição, duplicatas, compatibilidade, busca, migração e exportação |
| MediaTests | 46 | Argumentos e interpretação do DISM, proteções e mídia |
| ImageAppsTests | 33 | Formatos do inventário, identificação de pacotes, manifestos, OneDrive e falhas de leitura |
| ImageWorkflowTests | 14 | Escolha da edição antes da inspeção, cache por ISO, troca de mídia, pesquisa, salvamento e restauração do perfil |
| ProfileReuseTests | 18 | Perfis antigos e atuais, gravação segura, arquivos ausentes ou alterados e correspondência entre mídias |
| ProvisionTests | 47 | XML, argumentos de instalação e provisionamento |
| SessionTests | 49 | Validação, sessões, recuperação e perfis |
| ViewModelTests | 13 | Navegação inicial, catálogo sem imagem, pesquisa, seleções, XML e revisão |
| ProcessRunnerTests | 12 | Processos reais, descendentes, falha de leitor, limites de saída e tempo |
| MountProcessTests | 11 | Escopo dos auxiliares, pipes herdados, cancelamento, códigos de sucesso e erro |
| OfflineRegistrySessionTests | 29 | Encerramento, recuperação de hives, marcas WIM e remoção do OneDrive com bloqueios, cancelamento, hardlinks, diretórios e montagens de outra sessão |
| WimMountManagerTests | 42 | Diário, inventário, bloqueios, conflitos, transições de Needs Remount e falhas simuladas do DISM |
| RecoveryPreferencesTests | 12 | Leitura e gravação da preferência local, integridade do arquivo e rejeição de formatos inválidos |
| ResilienceTests | 23 | Semáforos, fechamento, arquivos em uso, pastas e propagação de erros |
| UiRecoveryTests | 6 | Comandos WPF, cancelamento, fechamento, histórico limitado, persistência do log, falha de gravação e ocultação de senha |
| WindowsIsoTests | 10 | Geração nativa, conteúdo em caminhos longos, boot BIOS e UEFI, carregador sem confirmação, hash, cancelamento e critérios de inspeção de WIM |

Para reproduzir a execução, use `.\build.ps1` na pasta da solução. O resultado detalhado fica em `artifacts\tests\WinForge.trx`. O VSTest pode informar que usou uma pasta temporária para seus arquivos auxiliares. O relatório TRX é gravado no caminho indicado pelo script.

Os testes de remoção usam arquivos temporários. O teste de preservação do arquivo compartilhado cria dois nomes para o mesmo arquivo em NTFS. Ambientes isolados que proíbem hardlinks podem recusar essa criação. O ensaio no Windows preservou o conteúdo e o atributo de somente leitura do segundo nome.

## Medição anterior de desempenho da busca

Foram comparados o pacote de fontes anterior e o código revisado em cópias WPF isoladas no mesmo computador, com .NET 8.0.34 e sem imagem carregada. Cada rodada atribuiu 100 consultas a `StudioViewModel.Query` e leu `Results.Count`. A sequência repetiu dez vezes os termos “telemetria”, “onedrive”, “impressora”, “câmera”, “disk”, “Store”, “xbox”, “windows”, “clipchamp” e “recall”. A primeira rodada serviu de aquecimento. A tabela apresenta a mediana das três rodadas seguintes, com tempo medido por `Stopwatch` e alocações por `GC.GetAllocatedBytesForCurrentThread`.

| Versão | Tempo por 100 consultas | Bytes alocados na thread | Resultados acumulados |
| --- | ---: | ---: | ---: |
| Anterior | 289,09 ms | 52.738.680 | 3.670 |
| Revisada | 4,51 ms | 156.840 | 3.670 |

A medição cobre o processamento da busca após o aquecimento. O tempo de desenho da janela, de importação do JSON e de montagem por DISM fica fora desse ensaio. A igualdade das contagens é uma conferência adicional. Os testes de regressão verificam também a identidade de componentes com nomes repetidos.

## Interface adaptável

Na versão anterior, o teste gráfico produziu 308 renderizações WPF com dados de exemplo, em processo isolado e sem abrir a janela de produção. Foram 22 estados em cada uma das 14 áreas de conteúdo, de 634 × 501 a 2560 × 1400 unidades lógicas. A área de conteúdo exclui as bordas e a barra de título da janela. O tamanho mínimo da janela é de 650 × 540.

O teste percorreu as nove seções, a pesquisa, o console, o estado ocupado e as telas com e sem imagem. Também abriu os detalhes do OneDrive, verificou que a seleção anterior foi mantida e conferiu o nome da edição no seletor. A coleta não registrou avisos de vinculação de dados. Confira a [tela inicial compacta](docs/compacta.png) e o [inspetor sobreposto](docs/inspetor.png).

As renderizações verificam o conteúdo e a disposição dos controles. A interação com janelas nativas, a troca entre monitores com escalas diferentes e o fluxo completo de elevação do executável não foram exercitados nesse teste.

## Recuperação automática

Os testes simularam sessões com pendências, falhas de leitura e erros do DISM. O descarte direcionado de uma montagem inválida preservou o diário quando a liberação falhou, sem recorrer à limpeza global na tentativa adicional. O cancelamento durante a espera interrompeu as tentativas. Uma falha ao gravar a imagem continuou visível após a limpeza e a geração só foi chamada uma vez.

O teste de perfil abriu um arquivo JSON temporário com acesso exclusivo, liberou o bloqueio após o aviso no log e confirmou a leitura sem repetir a caixa de diálogo. A preferência foi recarregada antes da inicialização de uma nova sessão de teste.

O controle foi renderizado em WPF nos estados ativado e desativado em 634 × 501, 830 × 550, 1024 × 700 e 1400 × 860, sem avisos de associação de dados. A verificação usou uma sessão simulada. Não houve nova montagem elevada de uma imagem real para testar esta opção.

## Aplicativos e perfis JSON

A ampliação de Apps da ISO acrescentou 96 casos ao conjunto de 856 testes. A suíte cobre a seleção por filtro, o perfil de exemplo e o plano de construção. O cenário de primeiro acesso foi testado também com Windows PowerShell 5.1 e nove pacotes simulados. Somente os três alvos esperados foram selecionados. O ensaio preservou uma variante beta, outro aplicativo da Adobe, um publicador diferente, um framework, um recurso e um pacote não removível. Os comandos de consulta e remoção foram simulados. Nenhum aplicativo do computador foi removido.

A tela **Iniciar e promoções** foi renderizada em processo WPF isolado no .NET 8.0.34, sem abrir a janela elevada. Oito renderizações cobriram 634 × 501, 830 × 550, 1024 × 700 e 1400 × 860 unidades lógicas, com a lista completa e com a pesquisa por WhatsApp. Foram exibidas 88 linhas sem filtro e três com filtro, sem avisos de vinculação. A tela usou dados de catálogo, sem carregar uma ISO.

Os testes usaram saídas representativas do DISM, árvores de diretórios temporárias, manifestos de exemplo e arquivos JSON gravados em disco. Uma sessão simulada de imagem permitiu abrir duas mídias com índices de Home, Pro e boot diferentes, comparar versões do Copilot, recuperar a remoção do OneDrive e conferir a solicitação enviada à construção. A recusa de uma alteração de versão preservou as escolhas anteriores. O WinForge também foi testado com um instalador alterado e com arquivos ausentes.

As capturas de [Apps da ISO](docs/aplicativos.png) e [Perfis](docs/perfis.png) mostram a interface WPF renderizada com dados de exemplo. Essas capturas usam um inventário simulado. Para validar em mídia real, confira o inventário antes de marcar aplicativos, salve o perfil, reabra a imagem em outra sessão e compare a revisão das seleções restauradas com a original.

## Cobertura do catálogo

- **260 fichas** com IDs em kebab-case, títulos distintos, explicações de efeito, benefício e risco, suporte declarado e ação técnica. Os testes rejeitam textos vazios, repetições, frases genéricas conhecidas e marcadores de omissão. Essas regras detectam problemas de preenchimento. A precisão técnica também exige revisão das fontes e validação no ambiente de destino.
- **62 seguras, 126 moderadas e 72 avançadas**. A classificação informa o impacto potencial. A Microsoft Store, o componente de IA compartilhado e o WebView2 estão entre as identidades protegidas pelo motor.
- **68 referências resolvidas** nos presets. São 12 no Recomendado, 11 no Gamer, 13 no Workstation e 32 no Ultra-Lite. Um mesmo ajuste pode pertencer a vários presets.
- **Exportação** comparada campo a campo com as definições compiladas. O teste verifica a igualdade do documento JSON inteiro.
- **Compatibilidade simulada** com as builds 19045, 22631, 26100 e 26200 nas fichas de Recall e WordPad. Os testes cobrem a indicação no inspetor. A interface WPF também foi renderizada fora da tela com dados de exemplo, nas nove páginas, em buscas e em largura reduzida. Veja a [busca de exemplo](docs/recall.png).

## Histórico de ensaios com o Windows

As verificações de mídia, recuperação e geração com Windows real descritas a seguir pertencem a versões anteriores. A revisão atual usou arquivos temporários, processos locais, mídia sintética e simulações de DISM. Não repetiu a geração com uma ISO oficial, o download e a execução dos instaladores ou a inicialização em máquina virtual ou física.

## Conferência local em modo de leitura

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

## Recuperação em uma montagem real

Em 17 de dezembro de 2026, uma cópia de inspeção de índice 1 permaneceu em `Needs Remount` após tentativas de recuperação. O log do DISM registrou `0x800706BA` nas consultas que seguiam a remontagem. A versão corrigida iniciou o servidor WIM, confirmou a disponibilidade e executou `/Unmount-Image /Discard` apenas para a pasta registrada. O servidor recebeu o pedido, concluiu a desmontagem e encerrou. A recuperação levou cerca de dois minutos. Depois de duas verificações do inventário, a pasta da sessão foi liberada. Não houve commit, limpeza global nem necessidade de reinicialização.

Esse ensaio cobriu a recuperação da cópia temporária de inspeção.

## Ensaios com arquivos temporários no Windows

**DISM e Registro offline.** O teste elevado usou uma WIM pequena, hives de laboratório e um arquivo de texto chamado `OneDriveSetup.exe`. A primeira execução reproduziu uma falha ao validar a pasta `Windows` de uma montagem otimizada. A verificação tratava a marca do filtro WIM como se fosse um link externo. Depois da correção, o ensaio passou pela leitura com [`/Optimize /ReadOnly`](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism-image-management-command-line-options-s14?view=windows-11), exportação, montagem para escrita, aplicação dos ajustes, descarga das hives, commit e reabertura. A nova leitura confirmou `DisableFileSyncNGSC = 1` e a ausência do instalador fictício. Ao final a montagem foi liberada. As permissões de arquivos de sistema de uma imagem Windows completa podem ser diferentes.

**Geração de ISO sem o ADK.** O gravador integrado criou uma ISO de 4.299.292.672 bytes com arquivos de inicialização BIOS e UEFI, um arquivo oculto com acento no nome e um arquivo sintético de mais de 4 GiB no lugar de `install.wim`. A releitura confirmou o SHA-256. O Windows montou a mídia em modo de leitura e permitiu conferir o arquivo oculto e os últimos bytes do arquivo grande. Os testes automatizados também verificaram a estrutura El Torito e a correspondência dos bytes dos dois carregadores.

**Desempenho.** Os testes de fluxo verificam quantas inspeções são solicitadas. Um perfil com remoções para a edição Pro pode abrir a ISO e consultar apenas a Pro, sem passar primeiro pela Home. Um perfil só de ajustes dispensa essa consulta. O tempo da primeira leitura ainda depende da mídia, do DISM, do armazenamento e dos filtros de arquivos.

## Verificação com Windows 11 Pro

O motor processou uma imagem Windows 11 Pro x64 em português do Brasil da build 26300.9457. O perfil continha 26 ajustes de Registro e 11 remoções de aplicativos provisionados. Essa edição era o índice 4 da mídia de origem. A tentativa inicial havia falhado na exclusão de `Windows\System32\OneDriveSetup.exe` com acesso negado. A versão corrigida removeu o instalador protegido da imagem montada.

Uma interrupção na desmontagem exigiu recuperar a sessão antes da exportação final. O verificador preservou uma cópia da WIM e confirmou a liberação com o DISM. A gravação nativa também revelou uma falha em `AddTree` com um caminho de origem de 261 caracteres. A correção usa caminhos estendidos ao entregar a árvore e os carregadores ao IMAPI2FS.

A ISO foi gravada sem ADK e reaberta em modo de leitura. A verificação conferiu o SHA-256, o catálogo El Torito, o arquivo de boot, a edição única no índice 1 e a igualdade entre a WIM exportada e a WIM contida na ISO. A leitura das hives da mídia final confirmou o tipo e o conteúdo de todos os 28 valores correspondentes aos 26 ajustes, incluindo `DisableFileSyncNGSC = 1` e o comando `OneDriveSetup` vazio no perfil padrão.

Na montagem final em modo de leitura, o DISM listou 36 aplicativos provisionados, ante 47 na origem. As 11 identidades solicitadas estavam ausentes. A lista também não continha pacotes com OneDrive no nome. A inspeção confirmou a ausência de `OneDriveSetup.exe` em `Windows\System32` e `Windows\SysWOW64`. Esses resultados descrevem a mídia offline. Instalações posteriores e atualizações do Windows podem modificar o conteúdo.

## O que ainda precisa de homologação

Não houve instalação em máquina virtual ou hardware, validação funcional individual dos 260 itens, medição de FPS ou boot BIOS/UEFI. Antes de distribuir uma ISO, siga o [roteiro do guia](GUIA.md#roteiro-de-homologação-em-vm) para cada edição de Windows 10 e Windows 11 pretendida, incluindo 24H2 e 25H2. Consulte as [referências técnicas](WinForge.KnowledgeBase/Referencias.md) para avaliar restrições de versão e dependências.
