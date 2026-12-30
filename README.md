# WinForge Studio

Aplicativo WPF em português para preparar mídias do Windows 10 e 11 em um computador Windows x64. A solução usa C# 12, .NET 8, CommunityToolkit.Mvvm e injeção de dependências.

**[Guia de uso e validação em máquina virtual](GUIA.md)** · [Catálogo JSON](Catalogo.json) · [Referências do catálogo](WinForge.KnowledgeBase/Referencias.md) · [Presets](WinForge.KnowledgeBase/Presets.json) · [Validação](VALIDACAO.md)

**[Auditoria inicial](AUDITORIA-FASE-1.md)** · [Histórico de resiliência](AUDITORIA.md) · [Recuperação de sessões](GUIA.md#cancelamento-e-recuperação)

![Tela inicial do WinForge Studio com o botão Abrir imagem e quatro perfis rápidos](docs/imagem.png)

Na tela inicial, escolha **Abrir imagem** para começar com uma ISO, um WIM ou um ESD. Em **Perfis rápidos**, selecione uma das quatro combinações de ajustes e serviços para ler o resumo antes de confirmar. Use **Ver perfis** para compará-las.

Se a janela estiver estreita, passe o ponteiro sobre os ícones da barra lateral para ver os nomes das seções. Use **Ctrl+K** para buscar uma opção e **F1** para abrir ou recolher o inspetor. O botão **Revisar** leva à tela **Construir**, onde você pode conferir as alterações antes de gerar a mídia.

## Aplicativos e menu Iniciar

Abra [**Apps da ISO → Todos os aplicativos**](docs/catalogo-apps.png). WhatsApp, Adobe Express, LinkedIn e Spotify ficam no topo dos 96 aplicativos do catálogo. Abra uma imagem para incluir os aplicativos da edição, inclusive os que o WinForge ainda não conhece. **Só na imagem** filtra o inventário offline. **Atalhos e fixados** mostra as referências do Iniciar separadamente.

Para escolher o que remover, confira a origem de cada linha. **Selecionar promoções** propõe os quatro aplicativos, a redução de instalações sugeridas e um Iniciar com Configurações e Explorador no Windows 11 compatível. Confira a lista antes de aceitar.

Para conferir o que apareceu após instalar o Windows em uma VM, use **Windows instalado → Salvar script**. Execute o [coletor](Export-WinForgeApps.ps1) na VM e use **Abrir relatório** para consultar o arquivo `WinForge.apps.json`. [Veja o passo a passo](GUIA.md#conferir-o-windows-instalado).

O [perfil original](profiles/Win11-sem-promocoes.json) contém essas seis escolhas. O [perfil de seis aplicativos](profiles/Win11-sem-promocoes-6-apps.json) inclui também TikTok e Netflix, reduz instalações sugeridas e preserva os fixados. Abrir um perfil substitui as escolhas anteriores. Salve seu JSON antes de importar. O [guia de aplicativos](GUIA.md#iniciar-e-promoções) detalha os limites por edição e a verificação no primeiro acesso.

## Recuperação automática

Em **Imagem**, ative **Recuperação automática** para tentar liberar montagens órfãs e repetir leituras temporariamente bloqueadas. O WinForge também tenta de novo ao encontrar um perfil JSON em uso durante a leitura ou a gravação. A geração da mídia nunca se repete sozinha. A opção começa desativada e fica salva para o usuário deste PC. Consulte os [limites da recuperação](GUIA.md#cancelamento-e-recuperação).

Para fazer uma verificação imediata, use **Imagem → Limpar agora**. O texto abaixo da preferência mostra o resultado. Se sobrarem arquivos após o cancelamento, uma pasta identificada pode ser isolada em `Jobs\residuos-<GUID>` após nova confirmação do DISM. Abra **Imagem → Resíduos** para ver o espaço medido e os bloqueios. A exclusão de uma pasta confirmada é permanente e exige uma ação separada.

## Reutilizar as configurações ao formatar

Use **Salvar JSON** (**Ctrl+S**) e guarde o arquivo fora do disco que será formatado. **Abrir JSON** (**Ctrl+O**) restaura as escolhas para revisão sem abrir, extrair ou montar mídia. Depois, use **Abrir imagem** para escolher a origem. Confira as diferenças de edição e as pendências indicadas como **Do JSON**. Ao atualizar a lista da mesma edição, o WinForge pede confirmação antes de substituir uma versão de aplicativo ou descartar seleções ausentes. Uma consulta incompleta preserva as escolhas que ainda precisam de confirmação.

O perfil contém referências aos instaladores, drivers, atualizações e fontes locais. Guarde esses arquivos à parte. Se algum faltar, consulte o console e adicione novamente o item antes de salvar outro perfil. Na geração, o WinForge confere o SHA-256 dos instaladores locais. A senha, sua omissão, a autorização de pacotes e a confirmação de apagamento precisam ser revistas a cada importação. Veja [como restaurar o perfil](GUIA.md#salvar-e-abrir-um-perfil-json).

## Executar

1. Abra `WinForge.Studio.exe` em Windows x64. O executável publicado inclui o runtime do .NET 8 e solicita elevação pelo UAC. O script de compilação local não assina digitalmente o executável. Confira a origem e o SHA-256 ou compile a partir do código.
2. Em **Imagem**, abra uma ISO oficial ou um WIM/ESD. A edição principal recebe a manutenção e passa ao índice 1. Edições adicionais marcadas mantêm o conteúdo interno. A escolha de programas e o XML são comuns à ISO.
3. Em [**Apps da ISO**](docs/catalogo-apps.png), use **Conferir apps** para comparar os pedidos do perfil com o inventário da edição. A geração revalida o lote na cópia de trabalho. Confira o [escopo das ações do OneDrive](GUIA.md#onedrive).
4. Em **Construir**, o gravador **Automático** usa o IMAPI2 do Windows. O ADK é opcional. O WinForge também permite escolher o Oscdimg instalado pelo ADK, definir o rótulo ou [dividir o WIM para FAT32](GUIA.md#gerar-e-conferir-a-mídia).
5. Em **Construir**, use **Conferir plano** para examinar os valores anteriores e as mudanças previstas. Essa leitura pode montar o WIM. Com uma ISO de origem, use **Gerar ISO** para criar a mídia completa. Para uma imagem avulsa, escolha **Exportar WIM** ou **Exportar ESD**. Escolha um nome novo e guarde o SHA-256 e o relatório `<saída>.report.json`.
6. Teste a saída em uma VM com disco vazio antes do uso em hardware. Guarde a ISO original e o perfil JSON para conseguir reproduzir o processo.

**Diagnóstico** — **Abrir logs** mostra os registros do aplicativo em `%LOCALAPPDATA%\WinForge\Logs`. No Windows de destino, consulte `%SystemRoot%\Temp\WinForge_Setup.log` para a [fila de programas](GUIA.md#programas) e `%LOCALAPPDATA%\WinForge-Apps.log` para a [remoção por conta](GUIA.md#iniciar-e-promoções). Revise os dados antes de compartilhar.

> **Atenção** — o particionamento GPT automático instrui o instalador a apagar o disco escolhido no computador de destino. Ele começa desligado e exige confirmação digitada. A senha da conta local entra em texto legível no XML da mídia. Use uma senha temporária exclusiva e proteja a ISO. A prévia e o JSON não revelam essa senha. Revise todos os instaladores, scripts e argumentos importados.

## Compilar e testar

Em Windows x64, com SDK .NET 8 ou posterior, PowerShell e acesso ao NuGet, abra a pasta que contém `WinForgeStudio.sln`. A compilação não exige privilégios administrativos, ADK ou imagem do Windows.

```powershell
.\build.ps1
```

O script restaura os pacotes, compila os cinco projetos e executa o xUnit e o diagnóstico curto do HandleCheck. Se uma etapa falhar, a publicação é interrompida. A saída padrão é um executável autossuficiente para Windows x64. Use `-Configuration Debug` para alterar a configuração ou `-Output 'D:\WinForge\publicado'` para escolher a pasta. Caminhos relativos em `-Output` partem da pasta de onde você chamou o script.

O teste de publicação usa `win-x64` e `SelfContained=true` para carregar o runtime .NET 8 da aplicação mesmo ao compilar com o SDK 10. O diagnóstico curto executa 24 comandos de saída do `cmd.exe`, incluindo o aquecimento. Para medir a evolução dos handles após a compilação, use `dotnet run --project tools\WinForge.HandleCheck -c Release --no-build -- --ramp`. A contagem inclui o runtime e pode variar entre execuções.

Para investigar uma falha, use **Exportar diagnóstico**. O arquivo local inclui eventos filtrados e um resumo das opções sem senhas ou argumentos de instaladores. Revise o conteúdo antes de compartilhá-lo. Consulte o [guia](GUIA.md#consultar-os-logs-depois-de-fechar-o-aplicativo), o [estado da validação](VALIDACAO.md#estado-atual) e a [homologação em laboratório](docs/HOMOLOGACAO.md).

| Artefato padrão | Conteúdo |
| --- | --- |
| `artifacts\win-x64\WinForge.Studio.exe` | Aplicação para Windows x64 |
| `artifacts\win-x64\WinForge.Studio.exe.sha256` | Hash do executável gerado localmente |
| `artifacts\win-x64\SHA256SUMS.txt` | SHA-256 e nome do executável |
| `artifacts\tests\WinForge.trx` | Última suíte integralmente aprovada pelo `build.ps1` |

A publicação exige um relatório novo com pelo menos um teste, todos executados e aprovados. Se a suíte falhar, confira o caminho do relatório identificado pelo GUID no console. O arquivo da última execução aprovada permanece disponível.

Para verificar o executável gerado na pasta padrão, execute o comando abaixo e compare com o arquivo de soma.

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath '.\artifacts\win-x64\WinForge.Studio.exe'
```

No GitHub Actions, o fluxo manual [Build Release](.github/workflows/release.yml) instala os SDKs .NET 8 e 10 e executa `build.ps1` em modo Release no Windows. Antes de anexar `WinForge.Studio.exe`, `WinForge.Studio.exe.sha256` e `SHA256SUMS.txt`, ele recalcula o hash do executável e confere os dois arquivos de soma.

## Base de conhecimento

As **261 fichas** têm identificador estável, categoria, subcategoria, explicações em português, nível de risco, versões previstas, ação técnica e palavras-chave em português e inglês. Para experimentar a busca, digite **recall**. O [exemplo do inspetor](docs/recall.png) distingue a política de capturas, o recurso opcional e o componente de IA compartilhado.

| Área | Fichas |
| --- | ---: |
| Famílias de aplicativos Appx | 96 |
| Recursos opcionais | 22 |
| Recursos sob demanda | 28 |
| Pacotes de manutenção do sistema | 6 |
| Privacidade e telemetria | 32 |
| Interface e Explorador | 29 |
| Desempenho e jogos | 16 |
| Windows Update | 6 |
| Serviços | 26 |
| **Total** | **261** |

O [catálogo JSON](Catalogo.json) é uma exportação legível das definições C# em `WinForge.KnowledgeBase`. O aplicativo usa as definições compiladas. Para alterar uma ficha, edite o código e regenere o JSON usando PowerShell 7.4 ou superior. Depois execute os testes pelo script de compilação. O teste de integridade compara todo o conteúdo exportado com a base compilada.

```powershell
pwsh -File .\export-catalog.ps1
.\build.ps1
```

## Organização e decisões técnicas

- **WinForge.Core** serializa o acesso às imagens em `StudioSession`. A API de disco virtual abre a ISO em modo de leitura. `ProcessRunner` executa as ferramentas em Job Objects, com argumentos separados na API e sem shell intermediário. `OfflineRegistrySession` gerencia as hives e `WimMountManager` registra a montagem antes de iniciar o DISM. A recuperação confere os marcadores e o inventário da máquina.
- **WinForge.KnowledgeBase** reúne 81 ajustes de Registro, duas opções de energia, 26 serviços, 152 fichas de componentes e quatro presets. O inspetor mostra a ação prevista e sinaliza restrições de compatibilidade conforme os dados conhecidos da edição.
- **WinForge.UI** contém as nove telas, o inspetor, os filtros, a fila, a prévia XML com senha mascarada e o console. A fila aceita instaladores locais e dez itens de catálogo. O WinGet ou HTTPS é usado durante a construção apenas nos itens escolhidos. A ordem e as dependências são revisadas pelo operador.
- **WinForge.Tests** cobre o catálogo, a serialização, os comandos, a interpretação de saídas, regras de segurança, XML, scripts, inventário, verificação do catálogo de boot e modelos de tela. Os testes não precisam montar discos nem alterar o Registro.

## Limites da entrega

As medições e os [ensaios com o Windows](VALIDACAO.md#histórico-de-ensaios-com-o-windows) registrados em versões anteriores servem como referência. O [ensaio da Pro 26300.9457](VALIDACAO.md#estado-atual) incluiu duas instalações em Hyper-V, OOBE com e sem rede, programas e WinRE. Repita os testes com sua mídia, seus drivers e suas atualizações. Siga o [roteiro de homologação em VM](GUIA.md#roteiro-de-homologação-em-vm) antes de usar a mídia em hardware.

Veja também as telas de [ajustes](docs/ajustes.png), [instalação](docs/instalacao.png) e [perfis](docs/perfis.png). As capturas mostram a interface WPF renderizada com dados simulados.

