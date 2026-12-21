# WinForge Studio

Aplicativo WPF em português para preparar mídias do Windows 10 e 11 em um computador Windows x64. A solução usa C# 12, .NET 8, CommunityToolkit.Mvvm e injeção de dependências.

**[Guia de uso e validação em máquina virtual](GUIA.md)** · [Catálogo JSON](Catalogo.json) · [Referências do catálogo](WinForge.KnowledgeBase/Referencias.md) · [Presets](WinForge.KnowledgeBase/Presets.json) · [Validação](VALIDACAO.md)

**[Relatório de auditoria técnica e testes de resiliência](AUDITORIA.md)** · [Recuperação de sessões](GUIA.md#cancelamento-e-recuperação)

![Tela inicial do WinForge Studio com o botão Abrir imagem e quatro perfis rápidos](docs/imagem.png)

Na tela inicial, escolha **Abrir imagem** para começar com uma ISO, um WIM ou um ESD. Em **Perfis rápidos**, selecione uma das quatro combinações de ajustes e serviços para ler o resumo antes de confirmar. Use **Ver perfis** para compará-las.

Se a janela estiver estreita, passe o ponteiro sobre os ícones da barra lateral para ver os nomes das seções. Use **Ctrl+K** para buscar uma opção e **F1** para abrir ou recolher o inspetor. O botão **Revisar** leva à tela **Construir**, onde você pode conferir as alterações antes de gerar a mídia.

## Aplicativos e menu Iniciar

Abra [**Apps da ISO → Todos os aplicativos**](docs/catalogo-apps.png). WhatsApp, Adobe Express, LinkedIn e Spotify ficam no topo dos 96 aplicativos do catálogo. Abra uma imagem para incluir os aplicativos da edição, inclusive os que o WinForge ainda não conhece. **Só na imagem** filtra o inventário offline. **Atalhos e fixados** mostra as referências do Iniciar separadamente.

Para escolher o que remover, confira a origem de cada linha. **Selecionar promoções** propõe os quatro aplicativos, a redução de instalações sugeridas e um Iniciar com Configurações e Explorador no Windows 11 compatível. Confira a lista antes de aceitar.

Para conferir o que apareceu após instalar o Windows em uma VM, use **Windows instalado → Salvar script**. Execute o [coletor](Export-WinForgeApps.ps1) na VM e use **Abrir relatório** para consultar o arquivo `WinForge.apps.json`. [Veja o passo a passo](GUIA.md#conferir-o-windows-instalado).

O [perfil de exemplo para Windows 11](profiles/Win11-sem-promocoes.json) contém essas seis escolhas. Abrir um perfil substitui as escolhas anteriores. Para manter a configuração atual, use o botão da tela e salve outro JSON. O [guia de aplicativos](GUIA.md#iniciar-e-promoções) detalha os limites por edição e a verificação no primeiro acesso.

## Recuperação automática

Em **Imagem**, ative **Recuperação automática** para tentar liberar montagens órfãs e repetir leituras temporariamente bloqueadas. O WinForge também tenta de novo ao encontrar um perfil JSON em uso durante a leitura ou a gravação. A geração da mídia nunca se repete sozinha. A opção começa desativada e fica salva para o usuário deste PC. Consulte os [limites da recuperação](GUIA.md#cancelamento-e-recuperação).

Para fazer uma verificação imediata, use **Imagem → Limpar agora**. O texto abaixo da preferência mostra o resultado. Se sobrarem arquivos após o cancelamento, uma pasta identificada pode ser isolada em `Jobs\residuos-<GUID>` após nova confirmação do DISM. O log mostra o caminho.

## Reutilizar as configurações ao formatar

Use **Salvar JSON** (**Ctrl+S**) na barra superior. Guarde o arquivo fora do disco que será formatado. Para refazer a mídia, escolha **Abrir JSON** (**Ctrl+O**), selecione a ISO quando solicitado e confira a revisão. A importação exige confirmação quando encontra diferenças entre o perfil e a mídia.

O perfil guarda as escolhas de edições, remoções, ajustes, serviços, instalação, fila de programas, integrações e opções de saída. Guarde também os instaladores, drivers e atualizações locais. O JSON guarda os caminhos deles e os hashes dos instaladores. Senha, autorização de pacotes e confirmação de apagamento ficam de fora. Veja [como restaurar o perfil](GUIA.md#salvar-e-abrir-um-perfil-json).

## Executar

1. Abra `WinForge.Studio.exe` em Windows x64. O executável publicado inclui o runtime do .NET 8 e solicita elevação pelo UAC. Esta compilação local não tem assinatura digital. Confira a origem e o SHA-256 ou compile a partir do código.
2. A geração de ISO usa o gravador UDF integrado ao Windows. **O Windows ADK é opcional.** O WinForge usa os arquivos de inicialização da mídia e pode recorrer ao `oscdimg.exe` se a API do Windows falhar e o programa já estiver instalado.
3. Em **Imagem**, abra uma ISO oficial ou um WIM/ESD. A edição principal recebe a manutenção e passa ao índice 1. Edições adicionais marcadas mantêm o conteúdo interno. A escolha de programas e o XML são comuns à ISO.
4. Em [**Apps da ISO**](docs/catalogo-apps.png), revise as remoções. Se o JSON for compatível com a edição, as remoções Appx aparecem como **Do JSON** sem uma montagem de inspeção. **Conferir apps** antecipa a verificação. Se preferir gerar diretamente, o WinForge confere todos os pacotes na imagem de trabalho antes da primeira remoção. Use **Ler recursos e pacotes** para as outras categorias.
5. Em **Construir**, revise as opções, escolha um nome de saída novo e acompanhe o console. Para converter formatos sem instalar programas ou automatizar o Setup, use **Exportar WIM** ou **Exportar ESD**. Para criar mídia inicializável, use uma ISO como origem e selecione **Gerar ISO**.
6. Teste a saída em uma VM com disco vazio antes do uso em hardware. Guarde a ISO original e o perfil JSON para conseguir reproduzir o processo.

**Diagnóstico** — Use **Abrir logs** na barra lateral. Cada execução cria um arquivo em `%LOCALAPPDATA%\WinForge\Logs`, com etapas, duração e falhas. Revise os caminhos e nomes de arquivos antes de compartilhá-lo.

> **Atenção** — o particionamento GPT automático instrui o instalador a apagar o disco escolhido no computador de destino. Ele começa desligado e exige confirmação digitada. A senha da conta local entra em texto legível no XML da mídia. Use uma senha temporária exclusiva e proteja a ISO. A prévia e o JSON não revelam essa senha. Revise todos os instaladores, scripts e argumentos importados.

## Compilar e testar

Em Windows x64, com SDK .NET 8 ou posterior, PowerShell e acesso ao NuGet, abra a pasta que contém `WinForgeStudio.sln`. A compilação não exige privilégios administrativos, ADK ou imagem do Windows.

```powershell
.\build.ps1
```

O script interrompe a publicação diante de falhas. Ele restaura os pacotes, compila os quatro projetos, executa o xUnit e publica um arquivo único autossuficiente. Para personalizar a saída, use `-Configuration Debug` ou `-Output 'D:\WinForge\publicado'`.

| Artefato padrão | Conteúdo |
| --- | --- |
| `artifacts\win-x64\WinForge.Studio.exe` | Aplicação para Windows x64 |
| `artifacts\win-x64\WinForge.Studio.exe.sha256` | Hash do executável gerado localmente |
| `artifacts\tests\WinForge.trx` | Relatório de execução dos testes |

Para verificar o executável gerado na pasta padrão, execute o comando abaixo e compare com o arquivo de soma.

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath '.\artifacts\win-x64\WinForge.Studio.exe'
```

No GitHub Actions, o fluxo manual [Build Release](.github/workflows/release.yml) executa `build.ps1` em modo Release no Windows. A publicação exige que os testes passem e que os arquivos `WinForge.Studio.exe` e `WinForge.Studio.exe.sha256` estejam presentes.

## Base de conhecimento

As **260 fichas** têm identificador estável, categoria, subcategoria, explicações em português, nível de risco, versões previstas, ação técnica e palavras-chave em português e inglês. Para experimentar a busca, digite **recall**. O [exemplo do inspetor](docs/recall.png) distingue a política de capturas, o recurso opcional e o componente de IA compartilhado.

| Área | Fichas |
| --- | ---: |
| Famílias de aplicativos Appx | 96 |
| Recursos opcionais | 22 |
| Recursos sob demanda | 28 |
| Pacotes de manutenção do sistema | 6 |
| Privacidade e telemetria | 31 |
| Interface e Explorador | 29 |
| Desempenho e jogos | 16 |
| Windows Update | 6 |
| Serviços | 26 |
| **Total** | **260** |

O [catálogo JSON](Catalogo.json) é uma exportação legível das definições C# em `WinForge.KnowledgeBase`. O aplicativo usa as definições compiladas. Para alterar uma ficha, edite o código e regenere o JSON usando PowerShell 7.4 ou superior. Depois execute os testes pelo script de compilação. O teste de integridade compara todo o conteúdo exportado com a base compilada.

```powershell
pwsh -File .\export-catalog.ps1
.\build.ps1
```

## Organização e decisões técnicas

- **WinForge.Core** serializa o acesso às imagens em `StudioSession`. A API de disco virtual abre a ISO em modo de leitura. `ProcessRunner` executa as ferramentas em Job Objects, com argumentos separados na API e sem shell intermediário. `OfflineRegistrySession` gerencia as hives e `WimMountManager` registra a montagem antes de iniciar o DISM. A recuperação confere os marcadores e o inventário da máquina.
- **WinForge.KnowledgeBase** reúne 78 ajustes de Registro, duas opções de energia, 26 serviços, 127 fichas de componentes e quatro presets. Itens do inventário sem documentação específica recebem aviso de risco avançado. O inspetor exibe a operação planejada. O valor preexistente de cada chave não é consultado durante a navegação.
- **WinForge.UI** contém as nove telas, o inspetor, os filtros, a fila, a prévia XML com senha mascarada e o console. A fila aceita instaladores locais e dez itens de catálogo. O WinGet ou HTTPS é usado durante a construção apenas nos itens escolhidos. A ordem e as dependências são revisadas pelo operador.
- **WinForge.Tests** cobre o catálogo, a serialização, os comandos, a interpretação de saídas, regras de segurança, XML, scripts, inventário, verificação do catálogo de boot e modelos de tela. Os testes não precisam montar discos nem alterar o Registro.

## Limites da entrega

A verificação local incluiu a compilação Release, a publicação x64, os testes automatizados e a renderização fora da tela com .NET 8. Neste ambiente havia SDK e runtime .NET 10. O script permite que o processo dos testes use um runtime posterior quando falta o 8. O executável publicado incorpora o runtime 8.

A [recuperação de uma montagem WIM real](VALIDACAO.md#recuperação-em-uma-montagem-real) foi verificada. Também foi verificada a [geração e releitura de uma ISO do Windows 11 Pro](VALIDACAO.md#verificação-com-windows-11-pro). A homologação completa ainda precisa cobrir instalação da mídia, integração de drivers e atualizações, download e instalação dos programas do catálogo e boot BIOS/UEFI. A compatibilidade de cada política e das opções experimentais de Setup depende da edição e da compilação. Consulte o [roteiro de homologação](GUIA.md#roteiro-de-homologação-em-vm) antes de usar a mídia.

Veja também as telas de [ajustes](docs/ajustes.png), [instalação](docs/instalacao.png) e [perfis](docs/perfis.png). As capturas mostram a interface WPF renderizada com dados simulados.

