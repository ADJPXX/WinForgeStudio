# WinForge Studio • Guia de uso e homologação

O WinForge Studio prepara cópias de imagens do Windows 10 e 11. Para o primeiro ensaio, use uma ISO oficial x64, mantenha uma só edição e altere apenas a exibição das extensões de arquivo. Instale a cópia em uma máquina virtual descartável antes de combinar outras alterações.

> **Risco de perda de dados.** O particionamento automático grava na mídia uma instrução para apagar um disco inteiro do computador que iniciar o instalador. Se usar esse recurso em laboratório, conecte à VM apenas um disco virtual vazio. Nunca use um disco físico repassado pelo hipervisor.

## Preparar o ambiente

- Execute o aplicativo em Windows x64 como administrador. O controle de conta de usuário solicita elevação. Trabalhe com uma instância por vez.
- Para compilar e testar o código-fonte, o script `build.ps1` usa o SDK .NET 8 ou superior. Consulte o [README](README.md).
- Use uma unidade NTFS local para a área de trabalho em `%ProgramFiles%\WinForge Studio\Jobs`. Reserve espaço para a extração, o WIM de trabalho, as cópias de saída e os programas. O pico depende dos índices escolhidos e da compressão. As verificações de espaço ocorrem em etapas e podem interromper o trabalho se o volume encher.
- O aplicativo chama o DISM de `System32`. Confira a [compatibilidade do DISM com a imagem de destino](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/dism-supported-platforms?view=windows-11), especialmente ao preparar uma versão mais nova do Windows.
- Para **gerar uma ISO**, use uma mídia de instalação completa com os arquivos de boot. A gravação usa a [API de criação de imagens do Windows](https://learn.microsoft.com/en-us/windows/win32/api/imapi2fs/nf-imapi2fs-ifilesystemimage2-get_bootimageoptionsarray). O Windows ADK é opcional. Se a operação COM falhar e o `oscdimg.exe` estiver instalado, o WinForge pode tentar a gravação com ele.
- Obtenha mídias, drivers e atualizações de fornecedores confiáveis. Compare o hash da ISO original com o publicado pela Microsoft, quando disponível. Confira as licenças de instalação e redistribuição antes de incorporar ou compartilhar qualquer programa.

## Navegar na interface

Na [tela inicial](docs/imagem.png), escolha **Abrir imagem** para começar ou **Abrir JSON** para [retomar um perfil salvo](#salvar-e-abrir-um-perfil-json). Se quiser comparar as configurações incluídas no WinForge, use **Ver perfis**. As capturas deste guia mostram a interface WPF com dados de exemplo.

Na [janela compacta](docs/compacta.png), a barra lateral mostra apenas ícones. Passe o ponteiro sobre um deles para identificar a seção. Os comandos de abrir e salvar JSON também podem aparecer só como ícones na barra superior. Use o botão de informações na linha de uma opção para [consultar os detalhes](docs/inspetor.png) sem alterar sua seleção.

| Atalho | Ação |
| --- | --- |
| **Ctrl+K** | Focar a busca global e selecionar o texto atual. |
| **Ctrl+O** | Abrir um perfil JSON. Para selecionar uma ISO, use **Abrir imagem**. |
| **Ctrl+S** | Salvar as configurações em um perfil JSON. |
| **F1** | Mostrar ou ocultar o inspetor da opção em foco. |
| **Esc** | Fechar o inspetor sobreposto. Se estiver fechado, limpar a busca ou recolher o console quando a busca estiver vazia. |

## Primeira imagem

1. Em **Imagem**, escolha **Abrir imagem**. Para uma ISO, o WinForge abre o disco em modo de leitura e copia seu conteúdo. Mantenha o arquivo de origem acessível até o fim da sessão. Ao trocar de imagem, reserve espaço para as duas cópias durante a validação. Se a leitura da nova mídia falhar, a imagem anterior continuará disponível.
2. Confira nome, versão, arquitetura, tamanho e índice das edições. Selecione a principal e desmarque as demais para produzir uma imagem de edição única. Ao mudar de principal, a seleção anterior pode continuar entre as edições mantidas.
3. Busque por **extensões** e abra o resultado dos ajustes do Explorer. Leia o inspetor antes de marcar a opção. Clique em **Revisar** na barra superior para conferir o resumo em **Construir**.
4. Escolha uma saída ISO com nome novo. Acompanhe a etapa atual no console. Salve o log e o SHA-256 exibido depois da geração.
5. Faça o teste de boot descrito no fim deste guia. Na primeira sessão, crie um arquivo de texto e confira se a extensão `.txt` aparece no Explorer.

### Escopo por formato

| Origem | Saídas | Particularidades |
| --- | --- | --- |
| ISO oficial | ISO, WIM ou ESD | Para a ISO, são necessários `sources\boot.wim` e um único `sources\install.wim` ou `sources\install.esd`. Imagens divididas em SWM ficam fora deste fluxo. |
| WIM ou ESD avulso | WIM ou ESD | Permite exportar índices, converter o formato e personalizar internamente a edição principal. |

A edição principal torna-se o **índice 1** e recebe as alterações internas. Os demais índices mantidos são exportados com o conteúdo original. O Windows Setup, o arquivo de respostas e a pasta `$OEM$` são comuns a toda a ISO. Para aplicar personalizações internas diferentes a várias edições, prepare saídas separadas.

O motor exporta o conteúdo para um WIM antes da manutenção. Para converter ESD em WIM ou vice-versa, escolha o formato de saída em **Construir**. Na geração da ISO, **Compressão ESD** usa compressão de recuperação. Ela costuma reduzir o tamanho e aumentar o tempo de processamento. Não há garantia de que o arquivo caiba em FAT32.

A saída avulsa não comporta a fila de programas, os comandos de energia agendados, o XML ou as alterações no ambiente de instalação. Se uma seleção exigir esses recursos, escolha ISO ou remova as opções indicadas.

## Investigar antes de alterar

Passe o ponteiro sobre uma opção ou leve o foco até ela com o teclado. O inspetor descreve o efeito, os benefícios, os riscos e as dependências. Leia a ficha antes de marcar a opção. Uma política já existente na imagem ou na organização pode mudar o resultado observado.

Na tela inicial e em janelas menores, o inspetor começa recolhido. Para abri-lo, pressione **F1** ou clique no botão do inspetor no canto superior direito. Nas linhas com o ícone de informação, clique nele para consultar a ficha sem modificar a seleção. Se o painel cobrir parte da lista, pressione **Esc** para voltar a ela.

- **Seguro** indica efeitos normalmente localizados. Confira se a preferência combina com o público da imagem.
- **Moderado** pede verificação das dependências, da edição e dos aplicativos usados.
- **Avançado** exige um teste isolado. Uma escolha pode afetar inicialização, segurança, atualizações ou os dados do usuário.

Use **Ctrl+K** para procurar por nome, consequência, termo técnico ou palavra-chave em português ou inglês. Experimente **impressora**, **print spooler**, **IA**, **telemetria** ou **OneDrive**. Os filtros restringem a visualização sem desfazer as seleções.

Um resultado marcado como **Referência** permite estudar a ficha antes de abrir uma imagem. Para selecionar um componente presente na edição, leia o inventário. O inspetor avisa quando a compilação está fora da faixa prevista. A edição, as atualizações, o hardware e as políticas em vigor também podem influir na disponibilidade.

![Busca pelo Recall e inspeção da política de capturas](docs/recall.png)

Expanda **Alteração técnica** para conferir a chave, o tipo e o valor de Registro, a identidade DISM ou o trecho de XML previsto. Para os ajustes de Registro, **Referência para reversão** explica o que seria necessário para desfazer a mudança. No [catálogo JSON](Catalogo.json), esses dados aparecem em `WhenEnabled` e `WhenDisabled`. Desmarcar um ajuste antes da construção preserva a configuração de origem. Para recuperar dados anteriores ou arquivos excluídos, mantenha a mídia original. Consulte os [critérios de reversão](WinForge.KnowledgeBase/Referencias.md#como-desfazer-alterações).

## Apps da ISO e componentes

Em **Apps da ISO**, a lista **Todos os aplicativos** abre mesmo sem escolher uma imagem. Mostra os 96 apps do catálogo e destaca WhatsApp, Adobe Express, LinkedIn e Spotify. Um item de catálogo pode estar ausente no Windows instalado. Marcar uma linha condicional solicita uma tentativa de remoção se o app for encontrado.

![Lista do catálogo antes de abrir a imagem](docs/catalogo-apps.png)

Escolha a edição principal em **Imagem** e clique em **Ver apps** ou entre em **Apps da ISO**. A leitura da imagem pode demorar alguns minutos. Se há remoções do perfil aguardando conferência, você pode editá-las nessa tela antes de iniciar a leitura com **Conferir apps**.

**Importação rápida.** Quando edição, arquitetura e versão coincidem e os componentes do perfil são apenas remoções Appx elegíveis, a tela **Construir** permite revisar o plano sem montar a imagem. Em **Apps da ISO**, as linhas **Do JSON** podem ser desmarcadas e gravadas novamente com **Salvar JSON**. A indicação **Do JSON** identifica um pedido que ainda precisa ser conferido. Trocar a edição principal limpa esses pedidos.

- **Conferir apps** é opcional. O WinForge lê o inventário e pede confirmação se houver substituições ou pacotes que precisem ser ignorados. Se você recusar, as escolhas continuam no perfil aberto.
- Ao gerar diretamente, o WinForge consulta o DISM na montagem de trabalho e confere o lote inteiro antes da primeira remoção. Uma identidade incompatível, ausente ou protegida interrompe a geração. Confira as diferenças antes de tentar novamente.
- O inventário já disponível na sessão tem prioridade. O WinForge pode fazer a leitura durante a importação se faltarem dados da edição, a versão mudar ou o perfil incluir recursos, pacotes de sistema ou famílias de primeiro acesso que dependam da mídia.

O percentual exibido pertence à etapa indicada. Durante a montagem ou desmontagem, o DISM pode demorar a atualizar esse número. Após 15 segundos sem atualização, o console informa o tempo da etapa e mantém o último percentual real.

Para o `install.wim` extraído de uma ISO, o WinForge monta o índice em modo de leitura na própria cópia privada. Para ESD e arquivos avulsos, o programa prepara um WIM de inspeção. Depois da consulta, libera a montagem. O inventário completo da edição fica em memória durante a sessão da ISO. Trocar a mídia limpa essa memória. **Atualizar apps** força uma nova leitura.

![Exemplo de inventário simulado com Copilot, OneDrive e Clipchamp](docs/aplicativos.png)

O filtro **Só na imagem** reúne pacotes Appx, manifestos, programas de desktop e o instalador do OneDrive detectados. A leitura inclui produtos e famílias sem ficha no catálogo. Se o DISM confirmar um aplicativo, sua linha de remoção offline tem prioridade. A opção independente de primeiro acesso continua em **Iniciar e promoções**. Quando já está marcada, a lista avisa na linha do pacote.

**Copilot, OneDrive e Clipchamp** ganham destaque quando encontrados. O filtro de texto pesquisa a lista atual. Ao trocar de edição, os pacotes antigos saem da seleção. Os ajustes gerais, incluindo a política do OneDrive, continuam no projeto. **Atualizar apps** refaz a consulta e conserva as seleções que ainda correspondem à mesma identidade e ao mesmo estado. Use esse botão também depois de um cancelamento.

- **Appx provisionado** indica um pacote listado pelo [DISM na imagem offline](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/take-inventory-of-an-image-or-component-using-dism). Marcar a linha solicita a retirada do provisionamento. O inspetor mostra a identidade completa que será revalidada na geração.
- **Instalador de desktop** indica que a edição contém `OneDriveSetup.exe` em `Windows\System32` ou `Windows\SysWOW64`. A mesma opção aparece em **Ajustes**. Ela também bloqueia a sincronização. Se a integração Appx do OneDrive estiver presente, terá uma linha própria.
- **Apenas arquivos** indica uma aplicação com manifesto verificado em `Program Files\WindowsApps`. A busca inclui nomes fora do catálogo. O manifesto sozinho não autoriza um comando de remoção offline.
- **Apps do sistema** mostra aplicativos identificados por manifesto em `Windows\SystemApps`. Os componentes protegidos ficam disponíveis para consulta.
- **Programas Win32** inclui o OneDrive e as entradas de desinstalação de 32 e 64 bits em `SOFTWARE` e `Users\Default\NTUSER.DAT`. Essas entradas podem ser residuais. Programas portáteis e instalações em outros perfis podem ficar de fora. O WinForge mantém os desinstaladores inativos.
- **Atalhos e fixados** mostra os arquivos `.lnk`, `.url` e `.appref-ms` do menu comum e do perfil padrão, além dos itens declarados nos layouts JSON e XML reconhecidos. O inspetor informa a origem. O WinForge não abre os destinos. Ícones e aplicativos têm registros separados. Um [fixado pode ser entregue dinamicamente pelo Windows](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/customize-the-windows-11-start-menu#pinned-section).
- **Apps removíveis** restringe a lista aos pacotes Appx liberados e ao instalador do OneDrive, quando presente. **Marcar filtrados** e **Desmarcar filtrados** respeitam a busca e o filtro de risco. Confirme os itens e confira o impacto antes de construir.
- **Só no catálogo** reúne as fichas de consulta sem detecção na edição, incluindo recursos. Escolha **Todos os aplicativos** para voltar à lista principal.
- **Leitura parcial** pede uma conferência no console. Se a consulta Appx do DISM retornar erro, o WinForge ainda procura o instalador de desktop e os manifestos. O motor exige uma identidade completa do DISM para retirar o provisionamento offline.

Use **Ler recursos e pacotes** e escolha a categoria na lista à esquerda do filtro. Essa leitura adicional fica separada da identificação automática de aplicativos.

| Tipo | Efeito da seleção | Verificação recomendada |
| --- | --- | --- |
| Appx | Remove o pacote provisionado para novos perfis. | Teste entrada em serviços, Store e aplicativos dependentes em um usuário novo. |
| Feature | Ativa ou desativa um recurso opcional. A ativação pode habilitar pré-requisitos. | Confira o estado indicado na linha e a fonte de arquivos. |
| Capability | Adiciona ou remove um recurso sob demanda. | Use um repositório de Features on Demand compatível com versão, idioma e arquitetura. |
| Package | Remove um pacote do sistema instalado, se liberado na sessão. | Verifique a cadeia de manutenção e teste o Windows Update. Preserve itens desconhecidos. |

As ativações usam `/LimitAccess`. Se faltar conteúdo, indique a pasta de origem apropriada. Para recursos opcionais, o aplicativo procura `sources\sxs` na ISO quando a fonte foi deixada em branco. A lista reflete a imagem real. Edge, Recall, Copilot ou outros componentes podem estar ausentes, protegidos ou disponíveis por outro mecanismo da edição.

**Liberar pacotes do sistema** aparece em **Pacotes do sistema** e **Todos os tipos**. Identidades essenciais reconhecidas e estados pendentes continuam bloqueados. Essa proteção não cobre todas as dependências. Para importar remoções desse tipo, selecione antes a edição correspondente e libere os pacotes nessa sessão. Sem essa autorização, a importação oferece ignorar essas remoções.

### Conferir o Windows instalado

Para investigar aplicativos que apareceram na VM, consulte a instalação depois do primeiro acesso.

1. Em **Apps da ISO → Windows instalado**, escolha **Salvar script** e grave `Export-WinForgeApps.ps1` em uma pasta nova. O mesmo [script](Export-WinForgeApps.ps1) está na raiz do projeto.
2. Leve-o para uma pasta gravável na máquina de teste. Abra o Windows PowerShell nessa pasta com a conta que deseja conferir e execute `.\Export-WinForgeApps.ps1`. A execução como administrador permite consultar também o provisionamento. Para repetir sem sobrescrever o primeiro arquivo, indique outro nome com `-Output .\Segundo.apps.json`.
3. Traga o arquivo `WinForge.apps.json` para o WinForge. Escolha **Windows instalado → Abrir relatório**. A busca aceita nome, identidade ou fornecedor. O mesmo produto pode aparecer em mais de uma origem. Confira no inspetor avisos de fontes indisponíveis.
4. Volte a **Todos os aplicativos** para decidir o que fazer com a imagem. O relatório é de consulta e fica separado do perfil de personalização.

O relatório reúne pacotes da conta, pacotes provisionados quando disponíveis, registros de desinstalação Win32 e entradas expostas pelo Iniciar. Revise o conteúdo antes de compartilhar. Aplicativos de outras contas, programas portáteis e ofertas dinâmicas de instalação podem ficar de fora. A exposição de um nome no Iniciar não garante que exista um pacote removível na edição.

### Iniciar e promoções

Um aplicativo fixado pode ser um atalho para baixar conteúdo da Store. A origem também pode ser o provisionamento da imagem, uma restauração ou uma instalação posterior. Use os controles conforme o resultado desejado.

1. Abra **Apps da ISO → Iniciar e promoções**. **Selecionar promoções** propõe WhatsApp, Adobe Express, LinkedIn e Spotify e o ajuste de instalações sugeridas. Também propõe o layout mínimo nas builds 26100 ou posteriores ou se a build ainda for desconhecida. Confira as opções antes de confirmar. O botão acrescenta escolhas ao plano atual.
2. **Iniciar só com Configurações e Explorador** substitui a lista inteira de atalhos fixados, incluindo os outros atalhos legítimos. O layout permite personalizar o Iniciar após a primeira aplicação. Para preservar os fixados originais, deixe a opção desmarcada. A [política da Microsoft](https://learn.microsoft.com/windows/configuration/start/layout) requer Windows 11 Pro, Enterprise ou Education a partir do 24H2 com KB5062660. A edição Home não está entre as compatíveis. O layout não desinstala programas.
3. **Reduzir instalações de apps sugeridos** altera preferências do perfil padrão. A edição pode ignorá-las. A política separada de experiências do consumidor tem [suporte restrito por edição](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-experience#allowwindowsconsumerfeatures).
4. Marque **WhatsApp**, **Adobe Express** ou outros apps. O WinForge consulta o DISM após integrar atualizações e remove apenas os provisionamentos correspondentes. Antes de salvar, verifica se o DISM ainda lista algum alvo. Se a mesma identidade tiver sido marcada nas duas telas, ela será removida apenas uma vez.
5. No primeiro acesso de cada nova conta, `RunOnce\WinForgeApps` chama `%SystemRoot%\WinForge\FirstSignInApps.ps1` com Windows PowerShell. Ele procura os nomes escolhidos e tenta remover apenas pacotes removíveis da conta atual. Para apps fora do catálogo exige a família completa, incluindo o publicador, confirmada novamente na imagem de trabalho. Um manifesto sozinho nunca provoca exclusão de arquivos.
6. Use **Salvar JSON** para guardar o plano. Para começar do zero com as seis escolhas, abra [o perfil de exemplo](profiles/Win11-sem-promocoes.json). A importação substitui o plano atual. Perfis anteriores continuam válidos e não ativam a nova limpeza por conta própria.
7. Gere outra imagem e instale a edição principal em uma VM. Para isolar o teste, configure uma conta nova sem restaurar backup. Após a entrada, confira `%LOCALAPPDATA%\WinForge-Apps.log` e execute o comando abaixo no PowerShell do Windows de teste.

```powershell
$nomes = @('5319275A.WhatsAppDesktop', 'AdobeSystemsIncorporated.AdobeCreativeCloudExpress', '7EE7776C.LinkedInforWindows', 'SpotifyAB.SpotifyMusic')
Get-AppxPackage | Where-Object { $_.Name -in $nomes } | Select-Object Name, PackageFullName
```

Uma saída vazia após execução bem-sucedida indica que os quatro nomes não estão registrados para essa conta naquele momento. Confira também o Iniciar. Um aplicativo web instalado pelo navegador ou uma oferta de download pode ter outro mecanismo. Uma política corporativa pode bloquear scripts. A verificação é pontual e não bloqueia downloads posteriores ou restaurações de backup. As opções são gravadas no índice principal e acompanham saídas ISO, WIM e ESD. As outras edições mantidas permanecem originais.

## Ajustes e serviços

Os ajustes de máquina usam as hives offline `SOFTWARE` e `SYSTEM`. A configuração do perfil criado para novos usuários usa `Users\Default\NTUSER.DAT`. A hive `DEFAULT` é distinta desse perfil. O motor resolve o conjunto de controle da imagem e descarrega as hives após a escrita.

Em **Serviços**, marque somente as linhas que devem mudar. **Automático** grava `Start=2`, **Manual** grava `Start=3` e **Desativado** grava `Start=4`. Um serviço manual ainda pode iniciar por solicitação ou gatilho. Se o serviço não existir naquela edição, desmarque-o e repita a geração.

Revise o ajuste do OneDrive separadamente. Ele esvazia o comando de instalação para novos usuários, aplica a política de bloqueio da sincronização e remove `OneDriveSetup.exe` de `System32` e `SysWOW64` quando presente. O WinForge trata arquivos protegidos na cópia montada e verifica a remoção antes de salvar. Se ainda houver uma falha, consulte **Abrir logs** e procure a etapa **OneDrive** e o código Win32. Mantenha as permissões das pastas do Windows intactas.

Uma atualização posterior pode restaurar componentes. Confirme que nenhum usuário depende da sincronização ou do backup de pastas. Para testar a mídia, inicie uma VM com um perfil novo e confira se o instalador do OneDrive ficou ausente no primeiro login.

Os comandos de energia selecionados entram antes dos instaladores na fila do Windows de destino. Avalie consumo, temperatura, autonomia e desempenho no equipamento final. Uma alteração de prioridade ou de plano de energia não garante menor latência.

## Programas

1. Adicione um arquivo local ou um item do catálogo. Para arquivos locais, o WinForge calcula o SHA-256 e examina o conteúdo inicial sem executar o instalador. Ele copia apenas o arquivo selecionado, com nome numérico. Pacotes com arquivos auxiliares externos exigem preparação própria.
2. Confira a documentação do fornecedor e edite os argumentos. Sugestões como `/S`, `/VERYSILENT`, `/quiet` e `/qn` dependem do instalador. Use opções que evitem reinicializações e prompts. Mantenha senhas e tokens fora dos argumentos.
3. Arraste os itens ou use os controles de ordem. Posicione as bibliotecas antes dos programas que dependem delas. A ordem é definida por você. Não há resolução automática de dependências.
4. Escolha o momento da execução e confira a fila em **Construir**.

| Modo | Quando usar | Limitações |
| --- | --- | --- |
| Primeiro logon, padrão | Ao entrar com um administrador, inclusive para MSIX. Pode exibir o progresso. | O pacote MSIX precisa de assinatura confiável e dependências presentes. Ele é registrado para o usuário da sessão e não aceita flags adicionais no WinForge. |
| `SetupComplete.cmd` | Instalação silenciosa por máquina, como SYSTEM. | Incompatível com MSIX e com a janela de progresso. [Chaves OEM podem impedir a execução](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup?view=windows-11). |

O catálogo de downloads é **x64**. Para os itens atendidos pelo [WinGet](https://learn.microsoft.com/en-us/windows/package-manager/winget/download), mantenha o Instalador de Aplicativo oficial atualizado, instalado no local padrão e com a fonte `winget` configurada. A versão disponível pode mudar entre gerações. O WinGet verifica o hash do manifesto. O pacote offline do DirectX de junho de 2010 e o [Visual C++ AIO de terceiros](https://github.com/abbodi1406/vcredist/releases/tag/v0.107.0) usam downloads HTTPS com hashes definidos no catálogo. O AIO pode substituir versões existentes. Se o fornecedor alterar o conteúdo ou a rede bloquear o download, revise a origem e use um arquivo local confiável.

A mídia recebe os instaladores em `sources\$OEM$\$1\Setup\Apps`. No destino, `%SystemRoot%\Setup\Scripts\WinForge.ps1` lê a fila JSON, confere os hashes e aguarda cada processo. Scripts BAT e PS1 têm acesso elevado. Revise-os integralmente. Políticas de execução podem impedir o PowerShell. Uma falha interrompe os itens seguintes. O código 3010 indica reinicialização pendente. Confira `%SystemRoot%\Setup\Scripts\WinForge.log` no computador instalado. Os instaladores permanecem em `%SystemDrive%\Setup\Apps`.

## Instalação e arquivo de respostas

A prévia de `autounattend.xml` acompanha as escolhas. Deixe em branco os campos que o Windows deve solicitar interativamente. Se nenhuma etapa exigir XML, o arquivo será omitido. Use mídia original sem automações existentes.

- **Região** — para o Brasil, experimente `pt-BR` no idioma e no formato regional, `0416:00010416` para o [teclado ABNT2](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/windows-language-pack-default-values) e `E. South America Standard Time` para Brasília. O idioma deve existir na imagem.
- **Identidade** — a conta local criada pertence ao grupo de administradores. A senha é obrigatória nesse caso. Use uma senha temporária exclusiva e troque-a ao terminar. **A senha fica legível na ISO e na cópia de trabalho**, mesmo mascarada na prévia. O logon automático tenta limitar a entrada a uma vez com a [correção do contador documentada pela Microsoft](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/unattend/microsoft-windows-shell-setup-autologon-logoncount).
- **OOBE** — as opções orientam as telas da primeira configuração. Só aceite os termos da licença se estiver autorizado. Ocultar a experiência de privacidade não desativa toda a coleta de diagnóstico. O caminho offline com `BypassNRO` pode ser ignorado, pois [algumas versões removem mecanismos de criação de conta local](https://blogs.windows.com/windows-insider/2025/10/06/announcing-windows-11-insider-preview-build-26120-6772-beta-channel/).
- **Compatibilidade** — as preferências experimentais de TPM, Secure Boot, RAM e CPU entram no índice de Setup do `boot.wim` e na fase `windowsPE` do XML. Elas não adicionam capacidades ao hardware. O instalador pode ignorá-las. [Sistemas incompatíveis podem ficar sem suporte ou atualizações](https://support.microsoft.com/en-gb/windows/experience/compatibility/windows-11-on-devices-that-don-t-meet-minimum-system-requirements).
- **Disco** — deixe o particionamento desligado para escolher o destino manualmente. Em testes UEFI/GPT isolados, a confirmação segue o formato `APAGAR 0` para o disco 0. O número corresponde ao disco enumerado pelo Windows PE **no destino**. O XML instrui a exclusão de todas as partições desse disco, cria EFI de 300 MB, MSR de 16 MB e usa o restante para instalar o índice 1 na partição 3. O layout não reserva uma partição dedicada ao WinRE. Consulte os [requisitos de particionamento UEFI/GPT](https://learn.microsoft.com/windows-hardware/manufacture/desktop/configure-uefigpt-based-hard-drive-partitions?view=windows-11). A combinação com UEFI sem confirmação fica bloqueada.

## Integrações

Adicione a pasta dos [drivers INF](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/dism-driver-servicing-command-line-options-s14?view=windows-11), incluindo catálogos e binários associados. A pesquisa percorre subpastas. Escolha **Setup** para o índice do ambiente de instalação, geralmente o índice 2 identificado como Windows Setup. Escolha **Windows** para a edição principal. Para um controlador de armazenamento necessário nas duas fases, marque ambas. Use apenas drivers assinados e compatíveis.

Adicione [atualizações MSU ou CAB](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/dism-operating-system-package-servicing-command-line-options?view=windows-11) na ordem dos pré-requisitos da versão de destino. A edição principal recebe primeiro as atualizações, depois os drivers, as mudanças de componentes e o Registro. Se uma atualização modificar o estado de um componente selecionado, a validação pode impedir aquela operação.

## Perfis e construção

Os [quatro perfis rápidos](WinForge.KnowledgeBase/Presets.json) substituem as escolhas de ajustes e serviços. Clique em um deles na tela inicial para ver o resumo e confirmar ou cancelar a substituição. Para comparar os itens com o inspetor, abra **Perfis**. Se já tiver personalizado ajustes e serviços, salve o seu JSON antes de experimentar outra combinação.

| Preset | Foco | O que testar |
| --- | --- | --- |
| Recomendado / Limpo | Explorer, sugestões e personalização de anúncios | Preferências em nova conta |
| Gamer / Baixa Latência | Captura, animações, mouse e Modo de Jogo | Fluidez, gravação e comportamento do mouse |
| Workstation / Dev | Caminhos longos, Explorer e atualizações | Ferramentas, backup e políticas corporativas |
| Ultra-Lite | OneDrive, indexação, experiências online e hibernação | Pesquisa, sincronização, suspensão e autonomia em laboratório |

### Salvar e abrir um perfil JSON

1. Configure a edição, as remoções, os ajustes e as demais opções. Use **Salvar JSON** na barra superior ou **Ctrl+S**. Escolha, por exemplo, `Meu-Windows.json` em um pendrive que será preservado. Faça isso antes de formatar o computador.
2. Guarde à parte a ISO original e os arquivos locais. O JSON contém as referências aos instaladores, a ordem, os argumentos, os hashes SHA-256 dos instaladores locais, os caminhos de drivers, atualizações e fontes de recursos. Ele também guarda as edições, os componentes, os ajustes, os modos dos serviços, a instalação e as opções de saída. Evite senhas em argumentos, que ficam legíveis no arquivo.
3. Em uma nova sessão, escolha **Abrir JSON** ou **Ctrl+O** e indique um perfil confiável. Se ele depender de uma imagem, o WinForge solicita a mídia quando necessário. O formato 2 procura a edição e o índice de inicialização por nome e arquitetura, mesmo se a numeração mudou. Se houver remoções [aguardando conferência](#apps-da-iso-e-componentes), você pode usar **Conferir apps** ou seguir para a geração.
4. Confira os avisos. Uma nova versão de um Appx só é proposta quando a [família do pacote](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/package-identity-overview), inclusive o identificador do editor, é única e a arquitetura e o recurso coincidem. Componentes ausentes ou protegidos e instaladores ausentes ou alterados são sinalizados. Confirme para carregar as escolhas compatíveis ou recuse para preservar a seleção atual. Veja todos os avisos no console.
5. Revise **Construir**, adicione novamente os arquivos que mudaram de pasta e confira as escolhas de instalação. A senha, a confirmação de apagamento, a autorização de pacotes e o caminho do arquivo de saída precisam ser fornecidos novamente quando aplicáveis. Carregar um perfil não inicia a geração.

Ao editar um perfil manualmente, defina cada propriedade JSON uma única vez. O aplicativo recusa campos duplicados para evitar interpretações ambíguas. Ao salvar, ele grava uma cópia temporária na mesma pasta e só substitui o arquivo anterior depois de concluir a escrita.

![Tela de perfis, com comandos de gravação e abertura de arquivos JSON](docs/perfis.png)

Ao carregar um perfil antigo, o aplicativo converte os identificadores conhecidos. O ajuste legado `diagnostics` usava o nível 1 de diagnóstico. Seu sucessor, `priv-minimize-diagnostic-data`, solicita o nível 0 nas edições compatíveis. Recuse a confirmação para importar o restante do perfil sem essa alteração. Se um arquivo contiver os dois nomes para a mesma opção, corrija a duplicação antes de importá-lo.

Em **Construir**, revise as alterações avançadas. O gravador do Windows cria a ISO em UDF 1.02 com entradas de boot BIOS e UEFI. A opção sem confirmação vale para UEFI e depende de `efisys_noprompt.bin`. Se ele estiver ausente na mídia, o programa procura o carregador compatível no Windows x64 e, se disponível, no ADK. Se nenhum for encontrado, desmarque essa opção. Com a ISO em primeiro lugar na ordem de boot, o instalador pode reiniciar em ciclo. O WinForge calcula o SHA-256 durante a gravação nativa e verifica a estrutura do catálogo El Torito antes de publicar a saída. A validação funcional exige iniciar a mídia.

Para conferir uma cópia, ajuste o caminho e compare o resultado com o hash salvo na geração.

```powershell
Get-FileHash -LiteralPath 'D:\Imagens\WinForge.iso' -Algorithm SHA256
```

## Consultar os logs depois de fechar o aplicativo

Clique em **Abrir logs** na parte inferior da barra lateral ou pressione **Win+R** e digite `%LOCALAPPDATA%\WinForge\Logs`. Cada sessão grava um arquivo `WinForge-<data>-<hora>-<identificador>.log`. Selecione o da ocorrência pela data de modificação. O arquivo registra a etapa, mensagens das ferramentas, duração das operações e detalhes técnicos de exceções. A janela de erro indica o caminho do log quando disponível.

Durante uma operação, o relógio no rodapé mostra o tempo decorrido. A porcentagem se refere à etapa que a ferramenta está executando. Ela pode ficar parada enquanto o DISM trabalha sem publicar progresso. Para localizar a demora, consulte no console a duração da extração, da cópia de trabalho e de cada chamada concluída ao DISM. Um JSON que referencia uma edição pode exigir a abertura da ISO, a inspeção de pacotes e a verificação de instaladores locais.

Se a mensagem indicar **Arquivo já gerado**, confira o caminho de destino e, para uma ISO, o SHA-256 registrado. A publicação terminou antes da falha na limpeza. Use **Limpar agora** para conferir as pendências antes de iniciar outra operação.

A escrita ocorre em segundo plano. O fechamento normal aguarda a fila. Uma interrupção abrupta pode perder as últimas linhas. Se a fila encher, o arquivo avisa quantas linhas foram descartadas. O log pode incluir caminhos locais, nomes de pacotes e valores dos ajustes. Revise esses dados antes de compartilhá-lo. Se faltar acesso ou espaço para gravar, use **Exportar log** antes de fechar a janela.

## Cancelamento e recuperação

Use **Cancelar** uma vez e aguarde. O WinForge solicita a saída da árvore do comando ativo, aguarda a liberação das hives e descarta a cópia interrompida. O encerramento de uma gravação pode inutilizar essa cópia. A próxima tentativa deve partir da origem preservada. O descarte e a descarga de hives já iniciados continuam mesmo com o cancelamento solicitado.

Ao abrir, o aplicativo procura automaticamente trabalhos interrompidos. A recuperação pode descartar alterações não gravadas e remover cópias interrompidas. As seleções e a mídia original do projeto atual permanecem disponíveis.

Para tratar falhas durante o uso, ative **Recuperação automática** no rodapé da tela **Imagem**. A opção começa desativada. O WinForge guarda a escolha em `%LOCALAPPDATA%\WinForge\preferences.json`, separada do perfil JSON e da ISO. Se esse arquivo estiver inválido, a aplicação o preserva, registra um aviso e mantém a opção desativada. A verificação normal ao abrir continua disponível em ambos os modos.

- Antes de inspecionar uma edição ou iniciar a geração, o WinForge verifica se há pendências. Se uma operação de imagem falhar e deixar resíduos recuperáveis, ele faz uma tentativa adicional de limpeza. Essa etapa valida a identificação da sessão, libera as hives, confere as montagens com o DISM e remove cópias interrompidas. A tentativa adicional não usa comandos globais de limpeza do DISM.
- Se uma leitura falhar por bloqueio temporário, a inspeção ou a consulta de pacotes Appx pode ser repetida uma vez. Ao abrir ou salvar um perfil ou exportar o log, o WinForge faz até duas novas tentativas por arquivo em uso, após 250 e 500 ms.
- O WinForge registra as tentativas no console e no log. Cancelamento, falta de permissão e dados inválidos interrompem a operação. A geração e a gravação das alterações no WIM nunca são repetidas automaticamente. Se a geração falhar, confira o log antes de solicitá-la de novo.

Para repetir a verificação, use **Imagem → Limpar agora** ou **Limpar montagens** na barra lateral. O botão funciona mesmo com a preferência desativada. Ao ativar a recuperação automática com uma verificação pendente, o WinForge tenta concluir a verificação. A posição do interruptor mostra a preferência e o texto abaixo indica o último resultado. O WinForge verifica os arquivos `active_mounts.json`, `.hive-*.lock` e os antigos `.wf-*.json` em `%ProgramFiles%\WinForge Studio\Jobs\<GUID>`.

Se uma montagem cancelada deixar uma pasta não vazia (`0x80070091`), o WinForge tenta novamente a remoção da pasta vazia. Se o erro persistir, exige um diário válido, confere outra vez se toda a sessão está livre no DISM e verifica se não há hives pendentes. Com essas confirmações, move a pasta inteira para `%ProgramFiles%\WinForge Studio\Jobs\residuos-<GUID>`. A pasta fica fora das sessões ativas e pode continuar ocupando espaço. O log informa o caminho. A operação não percorre nem exclui o conteúdo dessa pasta.

Se o diário estiver ausente ou alterado, se houver uma montagem ativa ou se o isolamento falhar, o aplicativo preserva a pasta e indica a pendência. Feche janelas e terminais que estejam usando a pasta e consulte o log antes de repetir a limpeza.

Acompanhe as etapas no **Console**. Use **Abrir logs** para conferir o diagnóstico de uma tentativa anterior.

Se o log mostrar **Needs Remount**, o DISM ainda reconhece a montagem, mas precisa reconectá-la. Mantenha a janela aberta até o fim da verificação. O WinForge mantém o servidor WIM ativo durante a remontagem, confere o estado novamente e tenta descartar apenas a cópia temporária correspondente ao diário. A edição e a gravação exigem estado **OK**. A mensagem de sucesso da remontagem sozinha não confirma que os arquivos foram liberados.

O aplicativo compara diretório, imagem e índice com o DISM. Ele só tenta a limpeza global de uma montagem inválida se o descarte direcionado falhar e o inventário confirmar que ela é a única montagem. Evite iniciar outra ferramenta de manutenção em paralelo. Se a saída de um processo não puder ser confirmada, encerre o aplicativo e reabra para repetir a verificação.

Use **Exportar log** quando a operação terminar e escolha um arquivo `.log`. Se a escrita for cancelada antes da substituição, o log anterior será preservado. O console mostra até 600 linhas recentes. O histórico para exportação conserva até 25 mil linhas e 4 milhões de caracteres, com aviso se linhas antigas foram descartadas. Ele pode revelar caminhos e nomes de programas. Guarde-o em uma pasta externa ao projeto.

Se a recuperação falhar, feche janelas que estejam usando a pasta temporária e tente novamente. Preserve os marcadores e o log. **Não apague manualmente pastas montadas.** Para diagnóstico em um terminal elevado, estes comandos apenas consultam o estado. Confira também o [guia de manutenção de imagens DISM](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/dism-image-management-command-line-options-s14?view=windows-11).

```powershell
dism.exe /English /Get-MountedImageInfo
Get-Content -LiteralPath "$env:SystemRoot\Logs\DISM\dism.log" -Tail 80
```

## Roteiro de homologação em VM

Este é um plano de validação para cada mídia gerada. Os testes automatizados do projeto não comprovam o boot, a aceitação do XML por uma compilação específica ou o funcionamento dos instaladores.

1. **Referência.** Registre a edição, build, arquitetura, hash da ISO original, lista de drivers, método de gravação (IMAPI2 ou Oscdimg), perfil e hash final. Verifique se o Windows original instala na VM de controle.
2. **Respostas.** Valide o XML final com o [Windows System Image Manager](https://learn.microsoft.com/pt-br/windows-hardware/customize/desktop/wsim/validate-an-answer-file) usando a imagem correspondente. Proteja eventuais credenciais. Confirme índice, idioma e todas as instruções de disco.
3. **Firmware.** Faça um teste UEFI com disco virtual vazio. Teste BIOS legado em outra VM apenas com mídia e sistema compatíveis e sem particionamento GPT automático. Confira se o Setup encontra o armazenamento e inicia a edição correta.
4. **Primeiro uso.** Remova a mídia virtual na primeira reinicialização adequada. Verifique cada tela esperada, teclado, fuso e usuário. Confira o log da fila e abra os programas. Reinicie novamente e confirme que o logon automático terminou.
5. **Manutenção.** Crie outro usuário. Confira o Explorer, aplicativos provisionados, impressão, rede, pesquisa e serviços alterados. Rode o Windows Update. Verifique se a recuperação funciona segundo os requisitos do ambiente.
6. **Repetição.** Se algo falhar, reproduza com a ISO de controle e uma mudança por vez. Teste separadamente o cancelamento durante uma exportação descartável e confirme que não restaram montagens do projeto. Só aprove a combinação após registrar os resultados.

## Organização do código

| Projeto | Responsabilidade |
| --- | --- |
| `WinForge.UI` | Interface WPF, MVVM com CommunityToolkit, injeção de dependências, busca, inspetor, fila e console. |
| `WinForge.KnowledgeBase` | Metadados educativos, edições de Registro, descrições de componentes e presets JSON. |
| `WinForge.Core` | Sessão, DISM, processamento da mídia, Registro offline, perfis, respostas do Setup, provisionamento e verificações da ISO. |
| `WinForge.Tests` | Testes xUnit de regras, formatos e preparação em arquivos temporários. |
