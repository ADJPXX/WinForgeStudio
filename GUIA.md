# WinForge Studio • Guia de uso e homologação

O WinForge Studio prepara cópias de imagens do Windows 10 e 11. Para o primeiro ensaio, use uma ISO oficial x64, mantenha uma só edição e altere apenas a exibição das extensões de arquivo. Instale a cópia em uma máquina virtual descartável antes de combinar outras alterações.

> **Risco de perda de dados.** O particionamento automático grava na mídia uma instrução para apagar um disco inteiro do computador que iniciar o instalador. Se usar esse recurso em laboratório, conecte à VM apenas um disco virtual vazio. Nunca use um disco físico repassado pelo hipervisor.

## Preparar o ambiente

- Execute o aplicativo em Windows x64 como administrador. O controle de conta de usuário solicita elevação. Trabalhe com uma instância por vez.
- Para compilar e testar o código-fonte, o script `build.ps1` usa o SDK .NET 8 ou superior. Consulte o [README](README.md).
- Em **Imagem → Pasta de trabalho**, escolha uma pasta local NTFS ou restaure o padrão `%ProgramFiles%\WinForge Studio\Jobs`. O WinForge cria uma subpasta protegida com nome exclusivo. A troca vale ao reabrir a aplicação. O painel mostra o volume, o caminho e o espaço livre. O mínimo inicial é 6 GiB e o motor volta a estimar o espaço necessário para a mídia, os índices, os instaladores e a saída. A estimativa varia com a compressão. Mantenha origem e destino em pastas separadas da área de trabalho.
- O arquivo `%LOCALAPPDATA%\WinForge\preferences.json` preserva a preferência de recuperação e até 32 referências de áreas personalizadas. A abertura verifica a identidade física e as permissões. Uma raiz antiga indisponível gera aviso. Para recuperar sessões antigas, reconecte o volume e use **Limpar agora**. Confira as cópias isoladas em **Resíduos**. A troca não move nem exclui arquivos da área anterior. Rede, junções, Área de Trabalho e sincronização detectada são recusadas. Provedores com nome personalizado que não registram a raiz no Windows podem passar despercebidos. Escolha uma pasta que você saiba estar fora da sincronização.
- O aplicativo chama o DISM de `System32`. Confira a [compatibilidade do DISM com a imagem de destino](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/dism-supported-platforms?view=windows-11), especialmente ao preparar uma versão mais nova do Windows.
- Para **gerar uma ISO**, use uma mídia de instalação completa com os arquivos de boot. O gravador integrado usa a [API do Windows](https://learn.microsoft.com/en-us/windows/win32/api/imapi2fs/nf-imapi2fs-ifilesystemimage2-get_bootimageoptionsarray). O ADK é opcional. Veja [como escolher o gravador](#gerar-e-conferir-a-mídia).
- Obtenha mídias, drivers e atualizações de fornecedores confiáveis. Compare o hash da ISO original com o publicado pela Microsoft, quando disponível. Confira as licenças de instalação e redistribuição antes de incorporar ou compartilhar qualquer programa.

Se o SSD escolhido estiver indisponível ao iniciar, o aviso identifica o retorno à pasta padrão. As sessões antigas encontradas ali ficam reservadas para **Limpar agora**, mesmo com recuperação automática ligada. Novas sessões continuam sujeitas à preferência de recuperação. Se o Windows devolver um erro inesperado ao [verificar a raiz de sincronização](https://learn.microsoft.com/en-us/windows/win32/api/cfapi/nf-cfapi-cfgetsyncrootinfobypath), use a pasta padrão ou confira o outro volume NTFS antes de tentar de novo.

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

1. Em **Imagem**, escolha **Abrir imagem**. O WinForge abre a ISO em modo de leitura e copia seu conteúdo. Mantenha o arquivo de origem acessível e intacto até o fim da sessão. Ao trocar de imagem, reserve espaço para as duas cópias durante a validação.
2. Confira nome, versão, arquitetura, tamanho e índice das edições. Selecione a principal e desmarque as demais para produzir uma imagem de edição única. Ao mudar de principal, a seleção anterior pode continuar entre as edições mantidas.
3. Busque por **extensões** e abra o resultado dos ajustes do Explorer. Leia o inspetor antes de marcar a opção. Clique em **Revisar** na barra superior para conferir o resumo em **Construir**.
4. Use **Conferir plano** para ver o valor anterior na imagem. Escolha **Gerar ISO** e um nome novo. Acompanhe a etapa no console e guarde o log, o SHA-256 e o [relatório da saída](#gerar-e-conferir-a-mídia).
5. Faça o teste de boot descrito no fim deste guia. Na primeira sessão, crie um arquivo de texto e confira se a extensão `.txt` aparece no Explorer.

### Escopo por formato

| Origem | Saídas | Particularidades |
| --- | --- | --- |
| ISO oficial | ISO, WIM ou ESD | Use `sources\boot.wim` e um único `sources\install.wim` ou `sources\install.esd`. A divisão em SWM está disponível apenas na saída ISO. |
| WIM ou ESD avulso | WIM ou ESD | Permite exportar índices, converter e personalizar a edição principal. Se o conteúdo da origem ou seus índices mudarem, reabra o arquivo. |

A edição principal torna-se o **índice 1** e recebe as alterações internas. Os demais índices mantidos são exportados com o conteúdo original. O Windows Setup, o arquivo de respostas e a pasta `$OEM$` são comuns a toda a ISO. Para aplicar personalizações internas diferentes a várias edições, prepare saídas separadas.

Com mais de uma edição, **Construir** e **Conferir plano** identificam o nome e o número original de cada edição na ordem de saída. No modo GPT automático, a resposta [InstallFrom/MetaData](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/unattend/microsoft-windows-setup-imageinstall-osimage-installfrom-metadata) indica `/IMAGE/INDEX` com valor 1. Confira o nome dessa edição antes de confirmar o apagamento. Alterações de boot e programas da mídia são comuns, mesmo quando os índices adicionais mantêm o Windows original.

O motor exporta o conteúdo para um WIM antes da manutenção. Para converter ESD em WIM ou vice-versa, escolha o formato de saída em **Construir**. Na geração da ISO, **Compressão ESD** usa compressão de recuperação. Ela costuma reduzir o tamanho e aumentar o tempo de processamento. Não há garantia de que o arquivo caiba em FAT32.

A saída avulsa não comporta a fila de programas, os comandos de energia agendados, o XML ou as alterações no ambiente de instalação. Se uma seleção exigir esses recursos, escolha ISO ou remova as opções indicadas.

## Investigar antes de alterar

Passe o ponteiro sobre uma opção ou leve o foco até ela com o teclado. O inspetor descreve o efeito, os benefícios, os riscos e as dependências. Leia a ficha antes de marcar a opção. Uma política já existente na imagem ou na organização pode mudar o resultado observado.

Na tela inicial e em janelas menores, o inspetor começa recolhido. Para abri-lo, pressione **F1** ou clique no botão do inspetor no canto superior direito. Nas linhas com o ícone de informação, clique nele para consultar a ficha sem modificar a seleção. Se o painel cobrir parte da lista, pressione **Esc** para voltar a ela.

- **Seguro** indica efeitos normalmente localizados. Confira se a preferência combina com o público da imagem.
- **Moderado** pede verificação das dependências, da edição e dos aplicativos usados.
- **Avançado** exige um teste isolado. Uma escolha pode afetar inicialização, segurança, atualizações ou os dados do usuário.

Use **Ctrl+K** para procurar por nome, consequência, termo técnico ou palavra-chave em português ou inglês. Experimente **impressora**, **print spooler**, **IA**, **telemetria** ou **OneDrive**. Os filtros restringem a visualização sem desfazer as seleções.

Um resultado marcado como **Referência** permite consultar a ficha antes de abrir uma imagem. Para confirmar a presença do componente, leia o inventário. O inspetor compara a edição principal com os requisitos conhecidos da ficha, inclusive build e revisão quando aplicável. Se aparecer **Suporte não confirmado**, confira a versão, a edição e os pré-requisitos. A ausência do alerta não garante que a política terá efeito.

![Busca pelo Recall e inspeção da política de capturas](docs/recall.png)

Expanda **Alteração técnica** para conferir a chave, o tipo e o valor de Registro, a identidade DISM ou o trecho de XML previsto. Para os ajustes de Registro, **Referência para reversão** explica o que seria necessário para desfazer a mudança. No [catálogo JSON](Catalogo.json), esses dados aparecem em `WhenEnabled` e `WhenDisabled`. Desmarcar um ajuste antes da construção preserva a configuração de origem. Para recuperar dados anteriores ou arquivos excluídos, mantenha a mídia original. Consulte os [critérios de reversão](WinForge.KnowledgeBase/Referencias.md#como-desfazer-alterações).

## Apps da ISO e componentes

Em **Apps da ISO**, a lista **Todos os aplicativos** abre mesmo sem escolher uma imagem. Mostra os 96 apps do catálogo e destaca WhatsApp, Adobe Express, LinkedIn e Spotify. Um item de catálogo pode estar ausente no Windows instalado. Marcar uma linha condicional solicita uma tentativa de remoção se o app for encontrado.

![Lista do catálogo antes de abrir a imagem](docs/catalogo-apps.png)

Escolha a edição principal em **Imagem** e clique em **Ver apps** ou entre em **Apps da ISO**. A leitura da imagem pode demorar alguns minutos. Se há remoções do perfil aguardando conferência, você pode editá-las nessa tela antes de iniciar a leitura com **Conferir apps**.

**Abrir JSON** não abre uma ISO nem monta uma imagem. O WinForge usa o inventário já disponível quando suficiente. Com a conferência pendente, as linhas **Do JSON** mostram pedidos do perfil, inclusive recursos, pacotes e famílias de primeiro acesso. Você pode desmarcá-los e salvar outra cópia. Trocar de edição principal limpa os pedidos associados à anterior.

- **Conferir apps** permite escolher a mídia se necessário e antecipar a conferência. O WinForge consulta também recursos e pacotes quando o perfil os solicita. Se você recusar as substituições ou a exclusão de itens indisponíveis, os pedidos originais ficam preservados.
- Ao gerar, o WinForge confere o lote na cópia de trabalho após integrar as atualizações. Identidade explícita ausente ou incompatível, componente protegido e estado inválido interrompem a operação. Uma seleção condicional do catálogo pode simplesmente não ser encontrada.
- **Atualizar apps** força nova leitura. Se a versão mudar ou uma família selecionada desaparecer, confira as diferenças antes de aceitar. Recusar conserva a lista anterior e as escolhas, inclusive ao salvar o JSON. Se a leitura estiver incompleta e faltar um item selecionado, o WinForge mantém a seleção e orienta repetir a consulta. Use **Ler recursos e pacotes** para renovar o inventário completo.

O percentual exibido pertence à etapa indicada. Durante a montagem ou desmontagem, o DISM pode demorar a atualizar esse número. Após 15 segundos sem atualização, o console informa o tempo da etapa e mantém o último percentual real.

Para o `install.wim` extraído da ISO, o WinForge monta o índice em modo de leitura na cópia privada. Para ESD e arquivos avulsos, prepara um WIM de inspeção. A montagem é liberada após a consulta. O cache em memória guarda leituras sem aviso por edição da ISO aberta. Trocar a mídia limpa o cache. Imagens avulsas não usam esse cache entre edições.

![Exemplo de inventário simulado com Copilot, OneDrive e Clipchamp](docs/aplicativos.png)

O filtro **Só na imagem** reúne pacotes Appx, manifestos, programas de desktop e o instalador do OneDrive detectados. A leitura inclui produtos e famílias sem ficha no catálogo. Se o DISM confirmar um aplicativo, sua linha de remoção offline tem prioridade. A opção independente de primeiro acesso continua em **Iniciar e promoções**. Quando já está marcada, a lista avisa na linha do pacote.

**Copilot, OneDrive e Clipchamp** ganham destaque quando encontrados. O filtro de texto pesquisa a lista atual. Ao trocar de edição, os pacotes antigos saem da seleção. Os ajustes gerais, incluindo a política do OneDrive, continuam no projeto. **Atualizar apps** refaz a consulta e conserva as seleções que ainda correspondem à mesma identidade e ao mesmo estado. Use esse botão também depois de um cancelamento.

- **Appx provisionado** indica um pacote listado pelo [DISM na imagem offline](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/take-inventory-of-an-image-or-component-using-dism). Marcar a linha solicita a retirada do provisionamento. O inspetor mostra a identidade completa que será revalidada na geração.
- **Instalador de desktop** indica que a edição contém `OneDriveSetup.exe` em `Windows\System32` ou `Windows\SysWOW64`. A mesma opção aparece em **Ajustes**. Ela também bloqueia a sincronização. Se a integração Appx do OneDrive estiver presente, terá uma linha própria.
- **Apenas arquivos** indica uma aplicação com manifesto verificado em `Program Files\WindowsApps`. A busca inclui nomes fora do catálogo. O manifesto sozinho não autoriza um comando de remoção offline.
- **Apps do sistema** mostra aplicativos identificados por manifesto em `Windows\SystemApps`. Os componentes protegidos ficam disponíveis para consulta.
- **Programas Win32** inclui o OneDrive e as entradas de desinstalação de 32 e 64 bits em `SOFTWARE` e `Users\Default\NTUSER.DAT`. Essas entradas podem ser residuais. Programas portáteis e instalações em outros perfis podem ficar de fora. O WinForge mantém os desinstaladores inativos.
- **Atalhos e fixados** mostra os arquivos `.lnk`, `.url` e `.appref-ms` do menu comum e do perfil padrão, além dos itens declarados nos layouts JSON e XML reconhecidos. O inspetor informa a origem. O WinForge não abre os destinos. Ícones e aplicativos têm registros separados. Um [fixado pode ser entregue dinamicamente pelo Windows](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/customize-the-windows-11-start-menu#pinned-section).
- **Apps removíveis** restringe a lista aos pacotes Appx liberados e ao instalador do OneDrive, quando presente. **Primeiro acesso** reúne as remoções condicionais por família. Ao marcar ou desmarcar itens em lote, confira a busca e o filtro de risco antes de confirmar.
- **Só no catálogo** reúne as fichas de consulta sem detecção na edição, incluindo recursos. Escolha **Todos os aplicativos** para voltar à lista principal.
- **Leitura parcial** pede uma conferência no console. Mesmo se a consulta Appx falhar, o WinForge pode mostrar o instalador de desktop e os manifestos. Uma resposta Appx incompleta do DISM bloqueia a remoção na geração. Nunca deduza que um pacote está ausente com base nessa leitura.

Use **Ler recursos e pacotes** e escolha a categoria na lista à esquerda do filtro. Essa leitura adicional fica separada da identificação automática de aplicativos.

| Tipo | Efeito da seleção | Verificação recomendada |
| --- | --- | --- |
| Appx | Remove o pacote provisionado para novos perfis. | Teste entrada em serviços, Store e aplicativos dependentes em um usuário novo. |
| Feature | Ativa ou desativa um recurso opcional. A ativação pode habilitar pré-requisitos. | Confira o estado indicado na linha e a fonte de arquivos. |
| Capability | Adiciona ou remove um recurso sob demanda. | Use um repositório de Features on Demand compatível com versão, idioma e arquitetura. |
| Package | Remove um pacote do sistema instalado, se liberado na sessão. | Verifique a cadeia de manutenção e teste o Windows Update. Preserve itens desconhecidos. |

As ativações usam `/LimitAccess`. Se faltar conteúdo, indique a pasta de origem apropriada. Para recursos opcionais, o aplicativo procura `sources\sxs` na ISO quando a fonte foi deixada em branco. A lista reflete a imagem real. Edge, Recall, Copilot ou outros componentes podem estar ausentes, protegidos ou disponíveis por outro mecanismo da edição.

**Liberar pacotes do sistema** aparece em **Pacotes do sistema** e **Imagem e recursos**. A autorização vale só na sessão e é desmarcada quando a edição muda. Para conferir remoções de pacotes salvas no perfil, selecione antes a edição e libere os pacotes. Sem autorização, a comparação oferece ignorá-los e a geração direta bloqueia a remoção. Estados pendentes e identidades protegidas como `MicrosoftWindows.Client.CBS` e `MicrosoftWindows.Client.Core` continuam bloqueados. Confira também as dependências da edição.

### Conferir o Windows instalado

Para investigar aplicativos que apareceram na VM, consulte a instalação depois do primeiro acesso.

1. Em **Apps da ISO → Windows instalado**, escolha **Salvar script** e grave `Export-WinForgeApps.ps1` em uma pasta nova. O mesmo [script](Export-WinForgeApps.ps1) está na raiz do projeto.
2. Leve-o para uma pasta gravável na máquina de teste. Abra o Windows PowerShell nessa pasta com a conta que deseja conferir e execute `.\Export-WinForgeApps.ps1`. A execução como administrador permite consultar também o provisionamento. Para repetir sem sobrescrever o primeiro arquivo, indique outro nome com `-Output .\Segundo.apps.json`.
3. Traga o arquivo `WinForge.apps.json` para o WinForge. Escolha **Windows instalado → Abrir relatório**. A busca aceita nome, identidade ou fornecedor. O mesmo produto pode aparecer em mais de uma origem. Confira no inspetor avisos de fontes indisponíveis.
4. Volte a **Todos os aplicativos** para decidir o que fazer com a imagem. O relatório é de consulta e fica separado do perfil de personalização.

O relatório reúne pacotes da conta, pacotes provisionados quando disponíveis, registros de desinstalação Win32 e entradas expostas pelo Iniciar. Revise o conteúdo antes de compartilhar. Aplicativos de outras contas, programas portáteis e ofertas dinâmicas de instalação podem ficar de fora. A exposição de um nome no Iniciar não garante que exista um pacote removível na edição.

### Iniciar e promoções

Um aplicativo fixado pode ser um atalho para baixar conteúdo da Store. A origem também pode ser o provisionamento da imagem, uma restauração ou uma instalação posterior. Use os controles conforme o resultado desejado.

1. Abra **Apps da ISO → Iniciar e promoções**. **Selecionar promoções** propõe WhatsApp, Adobe Express, LinkedIn e Spotify e o ajuste de instalações sugeridas. Sem imagem, também propõe o layout mínimo. Com uma edição aberta, inclui o layout apenas quando os metadados atendem aos requisitos do catálogo. Confira as opções antes de confirmar. O botão acrescenta escolhas ao plano atual.
2. **Iniciar só com Configurações e Explorador** substitui todos os fixados uma vez. Ao marcar a opção, escolha pelo menos um dos seis atalhos disponíveis. A interface grava a seleção na ordem exibida. Perfis antigos continuam com Configurações e Explorador. Terminal, Calculadora, Bloco de Notas e Store só aparecem se o aplicativo correspondente estiver disponível. Para preservar os atalhos originais, deixe a opção desmarcada. A [política da Microsoft](https://learn.microsoft.com/en-us/windows/configuration/start/layout) exige Windows 11 Pro, Enterprise ou Education 24H2 com KB5062660 (26100.4770) ou posterior. Na edição Home e quando o suporte não é confirmado nos metadados da edição principal, o WinForge ignora a política e preserva a lista. A prévia mostra o JSON efetivo ou o aviso de incompatibilidade. Confira os identificadores de aplicativo na VM com `Get-StartApps`.
3. **Reduzir instalações de apps sugeridos** altera preferências do perfil padrão. A edição pode ignorá-las. A política separada de experiências do consumidor tem [suporte restrito por edição](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-experience#allowwindowsconsumerfeatures).
4. Marque **WhatsApp**, **Adobe Express** ou outros apps. O WinForge consulta o DISM após integrar atualizações e remove apenas os provisionamentos correspondentes. Antes de salvar, verifica se o DISM ainda lista algum alvo. Se a mesma identidade tiver sido marcada nas duas telas, ela será removida apenas uma vez.
5. No primeiro acesso de cada nova conta, `RunOnce\WinForgeApps` chama `%SystemRoot%\WinForge\FirstSignInApps.ps1` com Windows PowerShell. Tanto a seleção condicional offline quanto o script usam a família completa, incluindo o identificador do publicador. Famílias externas ao catálogo precisam ser confirmadas na imagem de trabalho. O script preserva frameworks, recursos e pacotes não removíveis. Um manifesto sozinho nunca autoriza apagar arquivos.
6. Use **Salvar JSON** para guardar o plano antes de importar outro. O [perfil original](profiles/Win11-sem-promocoes.json) seleciona quatro apps, reduz sugestões e substitui os fixados nas edições compatíveis. O [perfil de seis apps](profiles/Win11-sem-promocoes-6-apps.json) seleciona WhatsApp, Adobe Express, LinkedIn, Spotify, TikTok e Netflix e desativa as três preferências de ofertas do ContentDeliveryManager. Ele preserva a lista de fixados, por isso um atalho promocional ainda pode aparecer. Nenhum dos perfis bloqueia instalações futuras feitas pela Store ou por restauração de backup.
7. Gere outra imagem e instale a edição principal em uma VM. Para isolar o teste, configure uma conta nova sem restaurar backup. Após a entrada, confira `%LOCALAPPDATA%\WinForge-Apps.log` e execute o comando abaixo no PowerShell do Windows de teste.

```powershell
$nomes = @('5319275A.WhatsAppDesktop', 'AdobeSystemsIncorporated.AdobeCreativeCloudExpress', '7EE7776C.LinkedInforWindows', 'SpotifyAB.SpotifyMusic')
Get-AppxPackage | Where-Object { $_.Name -in $nomes } | Select-Object Name, PackageFullName
```

Uma saída vazia após execução bem-sucedida indica que os quatro nomes não estão registrados para essa conta naquele momento. Confira também o Iniciar. Um aplicativo web instalado pelo navegador ou uma oferta de download pode ter outro mecanismo. Uma política corporativa pode bloquear scripts. A verificação é pontual e não bloqueia downloads posteriores ou restaurações de backup. As opções são gravadas no índice principal e acompanham saídas ISO, WIM e ESD. As outras edições mantidas permanecem originais.

## Ajustes e serviços

Os ajustes de máquina usam as hives offline `SOFTWARE` e `SYSTEM`. A configuração do perfil criado para novos usuários usa `Users\Default\NTUSER.DAT`. A hive `DEFAULT` é distinta desse perfil. O motor resolve o conjunto de controle da imagem e descarrega as hives após a escrita.

Em **Serviços**, marque somente o que precisa mudar. **Automático** grava `Start=2`, **Manual** grava `Start=3` e **Desativado** grava `Start=4`. O motor usa `Select\Default` válido ou recorre a `Select\Current`. A escrita exige serviço existente com `Start` do tipo DWORD. Em caso de bloqueio, reveja a edição e desmarque o item incompatível. Um serviço manual ainda pode iniciar por solicitação ou gatilho.

Os comandos de energia selecionados entram antes dos instaladores na fila do Windows de destino. Avalie consumo, temperatura, autonomia e desempenho no equipamento final. Uma alteração de prioridade ou de plano de energia não garante menor latência.

### OneDrive

Em **Apps da ISO → Remoção completa do OneDrive**, confira e confirme três ações. Cada uma pode ser desmarcada em **Construir**.

| Ação | Efeito esperado |
| --- | --- |
| `priv-remove-onedrive` | Esvazia `Run\OneDriveSetup` no perfil padrão, grava `DisableFileSyncNGSC=1` e retira `OneDriveSetup.exe` de `Windows\System32` e `Windows\SysWOW64` na imagem quando presente. |
| `priv-block-onedrive-folder-move` | Grava `KFMBlockOptIn=1` para bloquear novas adesões ao redirecionamento de pastas conhecidas. As pastas já redirecionadas permanecem onde estão. |
| `appx-onedrive-sync` | Procura a família `Microsoft.OneDriveSync_8wekyb3d8bbwe` no provisionamento e no primeiro acesso de cada nova conta. A ausência desse pacote é aceita na seleção condicional. |

No JSON antigo, `"priv-remove-onedrive": 0` seleciona apenas a primeira ação. O zero é o marcador de um ajuste comum. O identificador antigo `onedrive` tem o mesmo alcance. Em **Construir**, o aviso indica quais ações faltam. Para incluí-las, escolha **Ativar remoção completa (3 ações)**, confirme e salve outro perfil. Fechar a confirmação mantém as escolhas anteriores.

Antes do teste, confirme que nenhum usuário depende do backup ou da sincronização. Em caso de falha no arquivo protegido, consulte **Abrir logs** e procure a etapa **OneDrive** e o código Win32. Preserve as permissões das pastas do Windows. Na VM, confira os arquivos, as políticas e o log da nova conta. Repita a conferência após atualizar o Windows.

## Programas

1. Adicione um EXE, MSI, MSIX, BAT ou PS1 local ou um item do catálogo. Use arquivos regulares em unidade local, fora da área temporária e sem links ou junções. O WinForge calcula o SHA-256 e examina o início do arquivo sem executá-lo. Só copia o arquivo escolhido, com nome numérico. Inclua os pré-requisitos separadamente.
2. Confirme os argumentos silenciosos com o fornecedor. O WinForge aceita até 2.048 caracteres, exige aspas balanceadas e restringe operadores de shell, variáveis e quebras de linha. Evite ajuda, prompts e reinício forçado. Para MSI, a fila já fornece `/i` e o pacote. Use opções adicionais como `/qn /norestart`. Em SetupComplete, uma opção silenciosa precisa ser um argumento separado. Se o WinGet entregar um MSI, o WinForge aplica o padrão do MSI ou verifica os argumentos que você personalizou. Mantenha segredos fora dos argumentos.
3. Arraste os itens ou use os controles de ordem. Posicione as bibliotecas antes dos programas que dependem delas. A ordem é definida por você. Não há resolução automática de dependências.
4. Escolha quando executar a fila. Em **Prazo por item em minutos**, deixe o campo em branco para usar 60 ou informe um inteiro de 1 a 360. Revise a ordem em **Construir**.

| Modo | Quando usar | Limitações |
| --- | --- | --- |
| Primeiro logon, padrão | Ao entrar com um administrador, inclusive para MSIX. Pode exibir o progresso. | O pacote MSIX precisa de assinatura confiável e dependências presentes. Ele é registrado para o usuário da sessão e não aceita flags adicionais no WinForge. |
| `SetupComplete.cmd` | Instalação silenciosa por máquina, como SYSTEM. | Exige modo silencioso para EXE e MSI. Desative o progresso e remova MSIX da fila. [Chaves OEM podem impedir a execução](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup?view=windows-11). |

O catálogo de downloads é **x64**. O [WinGet](https://learn.microsoft.com/en-us/windows/package-manager/winget/download) precisa do Instalador de Aplicativo oficial no local padrão e da fonte `winget`. O WinForge pede a versão disponível, sem fixar `--version`, e usa `--skip-dependencies`. Inclua os pré-requisitos na fila antes do programa. Para repetir exatamente uma versão, importe o instalador local verificado. O WinForge espera um único EXE ou MSI na raiz do download e admite metadados YAML. O limite da pasta é 1 GiB e o prazo da chamada de download é de 45 minutos.

O DirectX de junho de 2010 e o [Visual C++ AIO de terceiros](https://github.com/abbodi1406/vcredist/releases/tag/v0.107.0) usam HTTPS com SHA-256 definido no catálogo, limite de 200 MiB por arquivo e prazo total de até 15 minutos por download. Se o conteúdo mudar, confira a origem. O AIO pode substituir versões existentes.

### Conferir a fila no Windows instalado

A ISO recebe os arquivos em `sources\$OEM$\$1\Setup\Apps`. No destino, `%SystemRoot%\Setup\Scripts\WinForge.ps1` lê `WinForge.json` da mesma pasta, verifica o SHA-256 das cópias e executa um item por vez. Revise os scripts BAT e PS1 integralmente. Eles podem ter acesso elevado. Uma política do Windows pode impedir a execução.

- Antes de retomar, instalar ou limpar as cópias, o script compara o SHA-256 do manifesto `WinForge.json` com o valor registrado na preparação. A ausência ou alteração do manifesto interrompe a fila na etapa 0. Restaure os arquivos da mídia de confiança ou gere a ISO novamente. Essa comparação detecta divergências entre os dois arquivos. Se o script e o manifesto forem substituídos juntos, ela não comprova a origem. O perfil da interface tem outro formato.
- Abra `%SystemRoot%\Temp\WinForge_Setup.log`. Se o nome já existir, procure `WinForge_Setup-<identificador>.log`. O registro secundário em `%SystemRoot%\Setup\Scripts\WinForge.log` também indica o caminho usado. Se a gravação secundária falhar, confira o aviso e o resultado da fila no log principal.
- O código `0` indica sucesso e `3010` registra reinicialização pendente. Uma falha ou prazo esgotado interrompe a fila. Verifique o estado do aplicativo e seus processos antes de repetir. Uma nova execução do mesmo plano pula as etapas já confirmadas pelos marcadores `.done`.
- As cópias ficam em `%SystemDrive%\Setup\Apps`. Com **Excluir instaladores só após o sucesso de toda a fila**, o script confere cada hash novamente e preserva o arquivo que mudou. Alguns programas dependem dessas cópias para reparo. Uma falha na instalação mantém a fila inteira. Uma falha durante a limpeza pode deixar algumas cópias.
- O prazo abrange o instalador e os descendentes vinculados ao Job Object. Operações delegadas a serviços externos, como Windows Installer ou AppXSVC, podem continuar. Confira a situação do pacote antes de executar a fila novamente.

### Recuperar o primeiro acesso

O Windows pode consumir o RunOnce antes de concluir a tarefa. Entre na mesma conta da VM e confira `%LOCALAPPDATA%\WinForge-Apps.log`, `%LOCALAPPDATA%\WinForge-Apps.state.json` e o resumo em `%SystemRoot%\Temp\WinForge_Apps_Summary.log`. Quando já existe um arquivo de mesmo nome, procure a cópia com identificador adicional. A fila e o script de aplicativos aguardam até 60 segundos pelo acesso exclusivo na mesma sessão.

Consulte o estado com este comando no PowerShell do **Windows de teste**, apenas se tiver escolhido ações de primeiro acesso.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "$env:SystemRoot\WinForge\FirstSignInApps.ps1" -Status
```

Após revisar as pendências e confirmar que a fila terminou, repita o comando sem `-Status` para executar as ações pendentes na mesma conta. A retomada pode remover pacotes. Confira se o plano continua adequado antes de prosseguir.

## Instalação e arquivo de respostas

A prévia de `autounattend.xml` acompanha as escolhas. Deixe em branco os campos que o Windows deve solicitar interativamente. Se nenhuma etapa exigir XML, o arquivo será omitido. Use mídia original sem automações existentes. O WinForge bloqueia arquivos de respostas preexistentes nos locais verificados, `SetupComplete.cmd` e conflitos com os arquivos reservados à fila. Confira a arquitetura das edições mantidas e o idioma do Windows PE e do Windows instalado. O motor bloqueia incompatibilidades detectadas nos metadados da automação compartilhada e avisa quando o DISM não confirma o idioma ou o índice de boot.

- **Região** — para o Brasil, experimente `pt-BR` no idioma e no formato regional, `0416:00010416` para o [teclado ABNT2](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/windows-language-pack-default-values) e `E. South America Standard Time` para Brasília. O idioma deve existir na imagem.
- **Identidade** — a conta local criada pertence ao grupo de administradores. Use uma senha temporária exclusiva e troque-a ao terminar. **A senha fica legível na ISO e na cópia de trabalho**, mesmo mascarada na prévia. O logon automático tenta limitar a entrada a uma vez com a [correção do contador documentada pela Microsoft](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/unattend/microsoft-windows-shell-setup-autologon-logoncount). A opção **Omitir senha nesta instalação** exige nome preenchido, senha vazia e logon automático desligado. A política da edição pode recusar a conta. Se a aceitar, qualquer pessoa com acesso local poderá entrar como administrador.
- **OOBE** — só aceite os termos da licença se estiver autorizado. Ocultar a tela de privacidade mantém outras formas de diagnóstico. A [Microsoft anunciou mudanças em builds Insider](https://blogs.windows.com/windows-insider/2025/10/06/announcing-windows-11-insider-preview-build-26220-6772-dev-channel/). O anúncio não comprova o comportamento de uma revisão estável específica. Teste a criação da conta local e as telas do OOBE em duas VMs limpas, com e sem rede, em cada revisão a distribuir. Em 26100.x (24H2), 26200.x (25H2) e 26300.x o Windows pode ignorar `BypassNRO`. Verifique se o usuário foi criado e se a instalação ainda exige conta Microsoft.
- **Validação do XML** — o motor confere as regras dos componentes e passes que o WinForge gera. Para o teclado numérico no formato de idioma e layout, consulta o catálogo de layouts do Windows de preparação em modo de leitura. O layout precisa existir também no destino. Valide o arquivo com o Windows SIM da imagem e em VM antes de distribuir a ISO.
- **Compatibilidade** — as preferências experimentais de TPM, Secure Boot, RAM e CPU entram no índice de Setup do `boot.wim` e na fase `windowsPE` do XML. Elas não adicionam capacidades ao hardware. O instalador pode ignorá-las. [Sistemas incompatíveis podem ficar sem suporte ou atualizações](https://support.microsoft.com/en-gb/windows/experience/compatibility/windows-11-on-devices-that-don-t-meet-minimum-system-requirements).
O particionamento manual continua selecionado por padrão. Para automatizar, confira o número do disco **no Windows PE do destino**, digite `APAGAR N` substituindo N pelo índice e confirme novamente ao gerar. O número de disco e o índice da edição são dados distintos. A confirmação de apagamento não vai para o perfil. O modo UEFI sem confirmação de boot continua incompatível com o apagamento.

O esquema [ModifyPartition](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/unattend/microsoft-windows-setup-diskconfiguration-disk-modifypartitions-modifypartition) não tem um campo GPTAttributes. Estender Windows até o fim do disco durante a criação também não deixaria espaço para recuperação. A automação usa somente o [RunSynchronous de windowsPE](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/unattend/microsoft-windows-setup-runsynchronous) para chamar `WinForge-Partition.cmd` em System32 no índice de Setup de boot.wim. O programa não gera um segundo DiskConfiguration. O script exige WinPE, firmware UEFI e correspondência com o disco confirmado. O arquivo de saída do DiskPart está em `X:\Windows\Temp\WinForge-Partition.log` durante o Setup. Não execute o script separadamente.

Seguindo o [exemplo da Microsoft](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/oem-deployment-of-windows-desktop-editions-sample-scripts?view=windows-11#createpartitions-uefitxt), o plano cria EFI FAT32 de 300 MiB, MSR de 16 MiB e a primária do Windows no restante. Reduz a primária em 1.536 MiB antes de formatá-la em NTFS. A última primária NTFS ocupa a reserva com tipo `DE94BBA4-06D1-4D40-A16A-BFD50179D6AC` e atributos `0x8000000000000001`. InstallTo usa a posição da partição Windows no plano, hoje 3, e InstallFrom escolhe o índice 1 da saída. O tamanho da reserva foi escolhido para dar margem às atualizações. A [capacidade necessária](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/configure-uefigpt-based-hard-drive-partitions?view=windows-11) varia conforme o winre.wim. Uma partição criada não comprova ativação do WinRE. Verifique na VM com `reagentc /info` e `Get-Partition`.

## Integrações

Adicione a pasta dos [drivers INF](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/dism-driver-servicing-command-line-options-s14?view=windows-11), incluindo catálogos e binários associados. A pesquisa percorre subpastas. Escolha **Setup** para o índice do ambiente de instalação, identificado como Windows Setup. Confira o índice marcado para inicialização em `boot.wim` e a arquitetura antes de gravar. Escolha **Windows** para a edição principal. Para um controlador de armazenamento necessário nas duas fases, marque ambas. Use apenas drivers assinados e compatíveis.

Adicione [atualizações MSU ou CAB](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/dism-operating-system-package-servicing-command-line-options?view=windows-11) na ordem dos pré-requisitos da versão de destino. A edição principal recebe primeiro as atualizações, depois os drivers, as mudanças de componentes e o Registro. Se uma atualização modificar o estado de um componente selecionado, a validação pode impedir aquela operação. Use pastas locais sem redirecionamento, com pelo menos um INF não vazio para os drivers. Confira os pacotes MSU ou CAB e ajuste a ordem dentro de cada grupo. A verificação de arquivos não comprova a aplicabilidade à edição.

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
3. Use **Abrir JSON** ou **Ctrl+O** e confirme a origem. O arquivo substitui o plano atual. A abertura funciona mesmo sem mídia. Se já existir inventário suficiente, o WinForge compara as escolhas com ele. Caso contrário, preserva as solicitações para [conferência posterior](#apps-da-iso-e-componentes).
4. Confira os avisos no console antes de aceitar as escolhas disponíveis. O WinForge pode ignorar arquivos ausentes, instaladores vazios ou sem SHA-256 válido e pastas indisponíveis. Na importação ele verifica a referência, sem recalcular o hash do instalador. Na geração e ao preparar a cópia, uma divergência de conteúdo interrompe a operação. Se você mudou de computador ou letra de unidade, adicione de novo os itens omitidos e confira a ordem antes de salvar outro perfil.
5. Se ainda não tiver escolhido a mídia, use **Abrir imagem**. O formato 2 procura as edições e o boot por nome e arquitetura. Revise avisos de versão, ausência ou ambiguidade. Em **Conferir apps**, uma substituição de versão Appx exige família única com o mesmo publicador, arquitetura e recurso. Se recusar as diferenças, os pedidos ficam preservados.
6. Em **Construir**, confira as escolhas restauradas. A senha, a opção de omiti-la, a confirmação de apagamento, a autorização de pacotes e o destino da saída ficam fora do JSON. Defina-os novamente quando necessário. A importação não inicia a geração.

Ao editar um perfil manualmente, defina cada propriedade JSON uma única vez. O aplicativo recusa campos duplicados para evitar interpretações ambíguas. Ao salvar, ele grava uma cópia temporária na mesma pasta e só substitui o arquivo anterior depois de concluir a escrita.

Em um perfil editado manualmente, cada item de `Components` precisa do campo `Enable` com valor booleano. `true` ativa um recurso compatível. `false` desativa um recurso ou solicita a remoção de um pacote. Se a ação faltar, o WinForge recusa o perfil e preserva suas escolhas. O valor `0` dos ajustes em `Tweaks` segue a convenção anterior.

Para salvar perfis, exportar logs ou gravar o script de inventário, escolha uma pasta local sem links, junções ou arquivos sob demanda. Ao abrir um perfil misto, os itens já reconhecidos ficam selecionados na imagem. Só os demais aguardam conferência. Você pode alterar a seleção antes de usar **Conferir apps**. A ordem de fixados definida no JSON é preservada.

![Tela de perfis, com comandos de gravação e abertura de arquivos JSON](docs/perfis.png)

Ao carregar um perfil antigo, o aplicativo converte os identificadores conhecidos. O ajuste legado `diagnostics` usava o nível 1 de diagnóstico. Seu sucessor, `priv-minimize-diagnostic-data`, solicita o nível 0 nas edições compatíveis. Recuse a confirmação para importar o restante do perfil sem essa alteração. Se um arquivo contiver os dois nomes para a mesma opção, corrija a duplicação antes de importá-lo.

### Gerar e conferir a mídia

**Revisar** reúne as escolhas em **Construir**. Use **Conferir plano** para consultar a imagem original. O WinForge pode montar `boot.wim` e a edição principal em modo de leitura. A prévia mostra os valores anteriores das hives e as escritas previstas, comandos DISM, integrações, scripts, fila e XML, conforme o plano. A senha aparece mascarada. Caminhos e argumentos podem ficar visíveis. Uma atualização integrada durante a geração pode mudar o estado observado. Confira o plano novamente depois de editar as opções.

Em **Opções da ISO**, use um rótulo de 1 a 15 caracteres com letras ASCII, números, ponto ou sublinhado. O padrão é `WINFORGE`.

| Gravador | Quando usar |
| --- | --- |
| **Automático** | Tenta IMAPI2 e pode recorrer ao Oscdimg instalado se faltar suporte à classe ou à interface COM. Falhas de acesso, espaço, leitura ou validação interrompem a operação. |
| **IMAPI2 do Windows** | Usa somente o gravador nativo do Windows. Dispensa o ADK. |
| **Oscdimg do ADK** | Exige `oscdimg.exe` nas ferramentas de implantação do Windows ADK. |

Durante `AddTree` e `CreateResultImage` o IMAPI2 pode demorar para devolver o controle. O cancelamento é verificado antes e depois de cada chamada, e entre os blocos gravados. Para [0xC0AAB138](https://learn.microsoft.com/en-us/previous-versions/aa366209(v=vs.85)), o Windows informa falha ao inicializar um arquivo temporário. O motor tenta novamente uma vez em outra pasta se não houver saída parcial nem cancelamento. Se persistir, confira espaço e permissões na pasta de trabalho e em `TEMP`. Para usar o ADK, selecione Oscdimg explicitamente.

No relatório da ISO, `IsoMastering` identifica o gravador, os bytes e se a segunda tentativa ocorreu. Os tempos em `PhasesMs` detalham a etapa geral de criação da ISO. O tempo de SHA-256 do IMAPI2 é descontado de `Stream` porque o cálculo usa os mesmos blocos. Com Oscdimg o hash é lido do arquivo. `UdfVerifier` mede a verificação de conteúdo da imagem. Uma fase que não ocorreu fica fora do dicionário.

**Dividir WIM para FAT32** exige saída ISO e **Compressão ESD** desmarcada. Se `install.wim` passar de 4.294.967.295 bytes, o WinForge solicita ao DISM partes de 3.800 MB, verifica a sequência `install.swm`, `install2.swm` e seguintes e recusa arquivos acima do limite do FAT32. Se o WIM couber, é mantido inteiro. Extraia o conteúdo da ISO para o pendrive preparado e mantenha todas as partes juntas em `sources`. A ISO em si pode exceder o limite. O programa não grava o pendrive nem abre SWM para edição.

A ISO usa UDF 1.02 e entradas BIOS e UEFI. A opção de iniciar sem pedir confirmação vale só para UEFI e depende de `efisys_noprompt.bin`. Se faltar na mídia, o programa procura um carregador compatível no Windows x64 ou no ADK. Se nenhum for encontrado, desmarque a opção. Confira a procedência no log e teste com Secure Boot. Evite manter a ISO como primeira opção após o início da instalação para prevenir um ciclo de reinicializações.

Escolha uma saída nova fora da pasta de trabalho. Antes de publicar a ISO, o WinForge confere o catálogo El Torito, os carregadores, os arquivos críticos do Setup, `boot.wim` e as imagens de instalação dentro da UDF. Para os arquivos que o WinForge gera, ele compara o conteúdo gravado com os hashes calculados ao preparar o XML, a fila e os instaladores. Se algum desses arquivos mudar antes da gravação ou faltar na ISO, o WinForge interrompe a geração. Teste o boot na VM.

Para ISO, WIM e ESD, guarde o SHA-256 exibido e o relatório ao lado da saída, por exemplo `WinForge.iso.report.json`. O relatório inclui os índices, as durações, os avisos, as alterações offline e os itens agendados. `Scheduled` significa que a execução no destino ainda precisa ser conferida. `RemovalVerified` se refere à consulta do provisionamento offline. Para recursos opcionais e sob demanda, `StateVerified` indica que o DISM confirmou o estado solicitado. `PendingBoot` exige nova conferência após iniciar o Windows. O campo `FinalState` registra a resposta do DISM. Um estado incompatível interrompe a geração antes de salvar a edição. Se o relatório já existir ou sua gravação falhar, consulte o aviso no log. A mídia já publicada é mantida. Confira o hash antes de associar um relatório à saída.

Para conferir uma cópia, ajuste o caminho e compare o resultado com o hash salvo na geração.

```powershell
Get-FileHash -LiteralPath 'D:\Imagens\WinForge.iso' -Algorithm SHA256
```

## Consultar os logs depois de fechar o aplicativo

Clique em **Abrir logs** na parte inferior da barra lateral ou pressione **Win+R** e digite `%LOCALAPPDATA%\WinForge\Logs`. Cada sessão grava um arquivo `WinForge-<data>-<hora>-<identificador>.log`. Selecione o da ocorrência pela data de modificação. O arquivo registra a etapa, mensagens das ferramentas, duração das operações e detalhes técnicos de exceções. A janela de erro indica o caminho do log quando disponível.

O relógio no rodapé mostra o tempo decorrido. O percentual pertence à etapa ativa. No console, compare a duração da extração, da cópia de trabalho e das chamadas ao DISM. Os limites por chamada incluem 45 segundos para `reg.exe`, 10 minutos para descarte, remontagem ou limpeza, 15 minutos para consultas DISM e 4 horas para os demais comandos de manutenção. O tempo total pode incluir várias chamadas.

Se a mensagem indicar **Arquivo já gerado**, confira o caminho de destino e o SHA-256 registrado. A publicação terminou antes da falha na limpeza. Use **Limpar agora** para conferir as pendências antes de iniciar outra operação.

A escrita ocorre em segundo plano. O fechamento normal aguarda a fila. Uma interrupção abrupta pode perder as últimas linhas. Se a fila encher, o arquivo avisa quantas linhas foram descartadas. O log pode incluir caminhos locais, nomes de pacotes e valores dos ajustes. Revise esses dados antes de compartilhá-lo. Se faltar acesso ou espaço para gravar, use **Exportar log** antes de fechar a janela.

### Exportar diagnóstico

Use **Exportar diagnóstico** ao lado de **Abrir logs** e escolha um arquivo ZIP novo. A geração é local e pode ser cancelada. Confira `resumo.txt` para saber quais fontes faltaram ou estavam bloqueadas.

- O pacote registra a sessão em memória, até 8 MiB do final do log atual, até 25 erros de cada uma das oito sessões anteriores e até mil linhas do final do log do DISM. O limite de leitura para cada arquivo anterior e para o DISM é 512 KiB.
- O filtro conserva horários, etapas e códigos técnicos conhecidos. Omite texto livre e descarta linhas com indícios de credenciais. Os resumos de `active_mounts.json` e `residuos.json` omitem caminhos. A coleta não aciona o DISM nem tenta reparar as montagens.
- O `WinForge.json` do ZIP é um resumo de diagnóstico sem senha, argumentos de instalação ou caminhos locais. Para reutilizar o projeto, use **Salvar JSON** na janela principal. Revise o ZIP antes de enviá-lo a terceiros.

Para investigar o crescimento de handles em uma compilação Release, rode `dotnet run --project tools\WinForge.HandleCheck -c Release --no-build -- --ramp` sem elevação. A ferramenta faz 50 comandos de aquecimento, depois blocos de 50, 200 e 500. Compare as contagens após coleta em vários processos independentes.

## Cancelamento e recuperação

Use **Cancelar** uma vez e aguarde. O WinForge pede a saída dos processos que aceitam cancelamento e protege a liberação das hives e a desmontagem já iniciada, inclusive ao salvar a cópia de trabalho. O log informa se a desmontagem foi confirmada. Algumas chamadas nativas do gravador só devolvem o controle ao concluir a etapa. Mantenha a janela aberta. Antes de repetir, confira o destino e o estado da sessão.

Ao abrir, o aplicativo procura automaticamente trabalhos interrompidos. A recuperação pode descartar alterações não gravadas e remover cópias interrompidas. As seleções e a mídia original do projeto atual permanecem disponíveis.

Para tratar falhas durante o uso, ative **Recuperação automática** no rodapé da tela **Imagem**. A opção começa desativada. O WinForge guarda a escolha em `%LOCALAPPDATA%\WinForge\preferences.json`, separada do perfil JSON e da ISO. Se esse arquivo estiver inválido, a aplicação o preserva, registra um aviso e mantém a opção desativada. A verificação normal ao abrir continua disponível em ambos os modos.

- Antes de inspecionar uma edição ou iniciar a geração, o WinForge verifica se há pendências. Se uma operação de imagem falhar e deixar resíduos recuperáveis, ele faz uma tentativa adicional de limpeza. Essa etapa valida a identificação da sessão, libera as hives, confere as montagens com o DISM e remove cópias interrompidas. A tentativa adicional não usa comandos globais de limpeza do DISM.
- Se uma leitura falhar por bloqueio temporário, a inspeção ou a consulta de pacotes Appx pode ser repetida uma vez. Ao abrir ou salvar um perfil ou exportar o log, o WinForge faz até duas novas tentativas por arquivo em uso, após 250 e 500 ms.
- O WinForge registra as tentativas no console e no log. Cancelamento, falta de permissão e dados inválidos interrompem a operação. A geração e a gravação das alterações no WIM nunca são repetidas automaticamente. Se a geração falhar, confira o log antes de solicitá-la de novo.

Para repetir a verificação, use **Imagem → Limpar agora** ou **Limpar montagens** na barra lateral. O botão funciona mesmo com a preferência desativada. Ao ativar a recuperação automática com uma verificação pendente, o WinForge tenta concluir a verificação. A posição do interruptor mostra a preferência e o texto abaixo indica o último resultado. O WinForge verifica os arquivos `active_mounts.json`, `.hive-*.lock` e os antigos `.wf-*.json` em `%ProgramFiles%\WinForge Studio\Jobs\<GUID>`.

Se uma montagem cancelada deixar uma pasta não vazia (`0x80070091`), o WinForge tenta novamente a remoção da pasta vazia. Se o erro persistir, exige um diário válido, confere outra vez se toda a sessão está livre no DISM e verifica se não há hives pendentes. Com essas confirmações, move a pasta inteira para `%ProgramFiles%\WinForge Studio\Jobs\residuos-<GUID>`. A pasta fica fora das sessões ativas e pode continuar ocupando espaço. O log informa o caminho. A recuperação automática preserva o conteúdo isolado.

Se o diário estiver ausente ou alterado, se houver uma montagem ativa ou se o isolamento falhar, o aplicativo preserva a pasta e indica a pendência. Feche janelas e terminais que estejam usando a pasta e consulte o log antes de repetir a limpeza.

Em **Imagem → Resíduos**, confira caminho, data do isolamento, contagem de entradas, tamanho lógico e origem no inspetor. Use **Atualizar** para refazer a medição. Cada volume mostra a soma dos tamanhos confirmados e um aviso de total incompleto se houver pastas sem medição. A compressão e o tamanho dos blocos podem alterar o espaço recuperado. **Copiar comando** fornece apenas uma consulta ao inventário de montagens do DISM.

**Excluir…** apaga definitivamente a cópia confirmada, sem usar a Lixeira. O motor valida a origem, os diários, as hives e a identidade física de 128 bits em NTFS ou ReFS. Consulta o DISM duas vezes e revalida um manifesto temporário antes da primeira exclusão. Cada entrada é reconferida no próprio handle usado para excluir. Se houver cancelamento depois do início da exclusão, os arquivos já removidos não são restaurados. Atualize a lista antes de decidir sobre o restante.

A inspeção mantém abertos apenas os diretórios ancestrais e o item em leitura. O manifesto privado só é necessário durante a exclusão. A proteção bloqueia árvores sem procedência confirmada, redirecionamentos, arquivos com múltiplos vínculos e árvores alteradas. Os limites são 4 milhões de entradas por árvore, 256 níveis e 2 GiB de dados de manifesto. O painel limita a listagem a 16.384 pastas isoladas por raiz. Esses limites são independentes do número de arquivos do Windows em cada pasta.

Acompanhe as etapas no **Console**. Use **Abrir logs** para conferir o diagnóstico de uma tentativa anterior.

Se o log mostrar **Needs Remount**, o DISM ainda reconhece a montagem, mas precisa reconectá-la. Mantenha a janela aberta até o fim da verificação. O WinForge mantém o servidor WIM ativo durante a remontagem, confere o estado novamente e tenta descartar apenas a cópia temporária correspondente ao diário. A edição e a gravação exigem estado **OK**. A mensagem de sucesso da remontagem sozinha não confirma que os arquivos foram liberados.

A verificação automática usa ações direcionadas à sessão. Só a limpeza manual permite uma tentativa de limpeza global do DISM, se o descarte direcionado falhar e uma nova consulta confirmar uma única montagem inválida com a pasta, a imagem e o índice do diário. Evite executar outra ferramenta de manutenção em paralelo. Se a saída de um processo não puder ser confirmada, encerre o aplicativo e reabra para repetir a verificação.

Use **Exportar log** quando a operação terminar e escolha um arquivo `.log`. Se a escrita for cancelada antes da substituição, o log anterior será preservado. O console mostra até 600 linhas recentes. O histórico para exportação conserva até 25 mil linhas e 4 milhões de caracteres, com aviso se linhas antigas foram descartadas. Ele pode revelar caminhos e nomes de programas. Guarde-o em uma pasta externa ao projeto.

Se a recuperação falhar, feche janelas que estejam usando a pasta temporária e tente novamente. Preserve os marcadores e o log. **Não apague manualmente pastas montadas.** Para diagnóstico em um terminal elevado, estes comandos apenas consultam o estado. Confira também o [guia de manutenção de imagens DISM](https://learn.microsoft.com/pt-br/windows-hardware/manufacture/desktop/dism-image-management-command-line-options-s14?view=windows-11).

```powershell
dism.exe /English /Get-MountedImageInfo
Get-Content -LiteralPath "$env:SystemRoot\Logs\DISM\dism.log" -Tail 80
```

## Roteiro de homologação em VM

O [ensaio com a Pro 26300.9457](VALIDACAO.md#estado-atual) mostrou que uma montagem real pode permanecer em 94% por mais de dois minutos. Confira o nome da etapa no console. Em Configurações, o Windows ainda pode oferecer backup com uma conta Microsoft mesmo se o cliente OneDrive estiver ausente.

Este é um plano de validação para cada mídia gerada. Os testes automatizados do projeto não comprovam o boot, a aceitação do XML por uma compilação específica ou o funcionamento dos instaladores.

1. **Referência.** Registre a edição, build, arquitetura, hash da ISO original, lista de drivers, método de gravação (IMAPI2 ou Oscdimg), perfil, relatório e hash final. Verifique se o Windows original instala na VM de controle.
2. **Respostas.** Valide o XML final com o [Windows System Image Manager](https://learn.microsoft.com/pt-br/windows-hardware/customize/desktop/wsim/validate-an-answer-file) usando a imagem correspondente. Proteja eventuais credenciais. Confirme índice, idioma e todas as instruções de disco.
3. **Firmware.** Faça um teste UEFI com disco virtual vazio. Teste BIOS legado em outra VM apenas com mídia e sistema compatíveis e sem particionamento GPT automático. Confira se o Setup encontra o armazenamento e inicia a edição correta. Quando aplicável, repita com Secure Boot e com o conteúdo extraído em FAT32, incluindo todos os SWM.
4. **Primeiro uso.** Remova a mídia virtual na primeira reinicialização adequada. Verifique cada tela esperada, teclado, fuso e usuário. Confira o [log da fila](#conferir-a-fila-no-windows-instalado), as remoções por conta e o funcionamento dos programas. Teste o OOBE com e sem rede em instalações separadas. Reinicie novamente e confirme que o logon automático terminou.
5. **Manutenção.** Crie outro usuário. Confira o Explorer, aplicativos provisionados, impressão, rede, pesquisa e serviços alterados. Rode o Windows Update. Verifique se a recuperação funciona segundo os requisitos do ambiente.
6. **Repetição.** Se algo falhar, reproduza com a ISO de controle e uma mudança por vez. Teste separadamente o cancelamento durante uma exportação descartável e confirme que não restaram montagens do projeto. Só aprove a combinação após registrar os resultados.

## Organização do código

| Projeto | Responsabilidade |
| --- | --- |
| `WinForge.UI` | Interface WPF, MVVM com CommunityToolkit, injeção de dependências, busca, inspetor, fila e console. |
| `WinForge.KnowledgeBase` | Metadados educativos, edições de Registro, descrições de componentes e presets JSON. |
| `WinForge.Core` | Sessão, DISM, processamento da mídia, Registro offline, perfis, respostas do Setup, provisionamento e verificações da ISO. |
| `WinForge.Tests` | Testes xUnit de regras, formatos e preparação em arquivos temporários. |
