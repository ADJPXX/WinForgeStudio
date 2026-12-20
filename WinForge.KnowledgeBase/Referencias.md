# Como interpretar o catálogo

O inspetor apresenta o valor de destino. Um item marcado pode coincidir com o valor que a edição já usa. A lista de alterações descreve o que o motor vai gravar e a gravação por si só não demonstra que a edição vai respeitar a opção.

## Versão e inventário da imagem

As 260 fichas abrangem 96 famílias Appx, 22 recursos opcionais, 28 recursos sob demanda, 6 pacotes de manutenção do Windows, 26 serviços e 82 ajustes de privacidade, interface, desempenho e atualização. A disponibilidade de cada item depende da imagem escolhida.

`SupportedOS` indica a família de destino. `Win10` inclui o Windows 10 22H2 (19045). `Win11` inclui as versões recentes e `Win11_24H2_Plus` começa na 24H2 (26100), incluindo a 25H2 (26200). Confira a [compilação do Windows 11](https://learn.microsoft.com/en-us/windows/release-health/windows11-release-information), a edição e, quando houver, o limite superior `LastBuild`. O [WordPad](https://learn.microsoft.com/en-us/windows/whats-new/deprecated-features-resources#wordpad), por exemplo, foi removido na 24H2. A Assistência Rápida legada e o aplicativo distribuído pela Store têm identidades diferentes.

- **Appx**. Remover o provisionamento impede a instalação automática do pacote em novos perfis. Contas existentes podem manter o aplicativo. A Microsoft [não dá suporte à remoção da Store](https://learn.microsoft.com/en-us/troubleshoot/windows-client/shell-experience/cannot-remove-uninstall-or-reinstall-microsoft-store-app).
- **Recursos e pacotes**. `FeatureName` identifica um recurso opcional, `CapabilityName` identifica uma funcionalidade sob demanda (FoD) e `PackageName` identifica um pacote de manutenção (CBS) no inventário de pacotes. O [DISM usa operações distintas](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism-operating-system-package-servicing-command-line-options?view=windows-11) para recursos e pacotes. Verifique dependências, idioma e disponibilidade da mídia de origem antes da remoção.
- **Correspondência**. Os padrões `_*` e `~*` ajudam a localizar a ficha. Os marcadores `{idioma}` e `{revisao}` representam o idioma do recurso e a revisão numérica da pilha de manutenção. O comando exige a identidade completa do inventário. Nenhum marcador entra no comando DISM.

## Menu Iniciar e aplicativos posteriores à instalação

- A política [Configure Start Pins](https://learn.microsoft.com/windows/configuration/start/layout) recebe um caminho para o JSON na configuração via GPO. O arquivo contém `applyOnce` e `pinnedList`. A política e a aplicação única exigem uma edição compatível do Windows 11 24H2 com KB5062660 ou posterior. As entradas de Registro seguem o modelo `StartMenu.admx`, com `ConfigureStartPins` como DWORD e `ConfigureStartPinsJSON` como cadeia expansível.
- [AllowWindowsConsumerFeatures](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-experience#allowwindowsconsumerfeatures) tem suporte restrito por edição. As preferências do ContentDeliveryManager são complementares e o efeito precisa ser verificado na build de destino.
- [RunOnce](https://learn.microsoft.com/windows/win32/setupapi/run-and-runonce-registry-keys) solicita execução única por conta. [Get-AppxPackage](https://learn.microsoft.com/powershell/module/appx/get-appxpackage) consulta os pacotes do usuário e [Remove-AppxPackage](https://learn.microsoft.com/powershell/module/appx/remove-appxpackage) solicita sua remoção nessa conta. Uma política de execução pode impedir a limpeza.
- Os nomes da Store são referências de busca. O WinForge confere a identidade real da edição para a operação offline. Para programas de desktop, o leitor consulta registros de desinstalação no [formato REGF](https://github.com/libyal/libregf/tree/main/documentation) em modo de leitura.

## Termos do Registro

- **SOFTWARE** contém configurações da máquina. As políticas associadas a uma edição, a um domínio ou a um provedor de gerenciamento podem substituir as preferências locais.
- **SYSTEM** contém configurações de inicialização e serviços. O motor resolve o alias **CurrentControlSet** usando o conjunto selecionado na imagem offline. O número real aparece no log da operação.
- **DEFAULT** atende à tela de entrada e ao contexto de sistema. Para configurações que novos usuários devem herdar, a origem usada é **Users\Default\NTUSER.DAT**. Contas que já existem possuem seus próprios arquivos de Registro.
- **REG_DWORD** é um inteiro de 32 bits. **REG_SZ** é texto, inclusive quando o conteúdo parece um número. Aspas vazias representam uma cadeia de texto vazia. O nome **(Padrão)** indica o valor sem nome da chave.

O modo de um serviço é uma preferência de inicialização. **Start** aceita 2 para automático, 3 para manual e 4 para desativado nas fichas. Dispositivos, gatilhos, dependências e início automático atrasado também influem em quando ele roda. Alterar o modo só grava **Start**. Não instala o serviço em edições que o omitem.

## Como desfazer alterações

Marcar a opção aplica a intenção do título, descrita em `WhenEnabled`. Desmarcá-la antes da execução deixa o valor original intacto. `WhenDisabled` documenta a ação inversa para uma imagem já alterada. Uma política definida como zero pode ter efeito diferente de uma política ausente.

- `SetValue` grava o tipo e o dado indicados. `DeleteValue` remove apenas o valor.
- `DeleteOverride` retira a substituição local do CLSID do menu de contexto. Preserve qualquer personalização que já existia nessa chave.
- `RestoreOriginal` requer uma cópia anterior da configuração, incluindo o tipo e a eventual ausência do valor. Guarde a imagem original antes de confirmar as alterações. Reverter a política do OneDrive, por exemplo, não recompõe os instaladores apagados.

## Fontes para revisar uma escolha

| Área | Critério e documentação |
| --- | --- |
| Telemetria e OneDrive | A [política System](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-system) diferencia os níveis de diagnóstico e o bloqueio da sincronização do OneDrive. A remoção das duas cópias conhecidas do instalador e o esvaziamento do comando de entrada são medidas adicionais do projeto. Uma atualização pode reintroduzir o cliente. |
| Privacidade e pesquisa | Os catálogos [Experience](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-experience), [Search](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-search) e [NewsAndInterests](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-newsandinterests) indicam o escopo, as edições e as versões que aceitam cada política. |
| Copilot e Recall | O [Copilot atual](https://learn.microsoft.com/en-us/windows/client-management/manage-windows-copilot) é distribuído como aplicativo. A política do painel antigo pode perder efeito. No [Recall](https://learn.microsoft.com/en-us/windows/client-management/manage-recall), o recurso opcional, o componente compartilhado `MicrosoftWindows.Client.AIX` e a [política de capturas](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-windowsai#disableaidataanalysis) têm funções diferentes. `DisableAIDataAnalysis=1` bloqueia as capturas e exclui as existentes. O valor 0 permite a escolha do usuário, sem ativar a captura automaticamente. |
| Edge, modo IE e WebView2 | A [política de desinstalação do Edge](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-update-policies#uninstall) depende da região, do domínio e da versão do Edge Update. A remoção ocorre na verificação de atualizações elegível. O [modo IE](https://learn.microsoft.com/en-us/deployedge/edge-ie-mode-policies) depende de componentes do Internet Explorer. O [WebView2](https://learn.microsoft.com/en-us/deployedge/webview2-security-tools) atende também a aplicativos que incorporam conteúdo web. Removê-lo pode deixar telas em branco mesmo com outro navegador padrão. |
| Serviços e downloads | O [guia de serviços do Windows IoT Enterprise](https://learn.microsoft.com/en-us/windows/iot/iot-enterprise/optimize/services) descreve dependências específicas dessa edição. O [BITS](https://learn.microsoft.com/en-us/windows/win32/bits/about-bits) atende transferências em segundo plano de vários clientes. Para evitar tráfego entre pares, o [modo de download 0](https://learn.microsoft.com/en-us/windows/deployment/do/waas-delivery-optimization-faq) mantém os downloads HTTP sem desativar o serviço DoSvc. |
| Windows Update | Consulte [Update](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-update), [gerenciamento de reinícios](https://learn.microsoft.com/en-us/windows/deployment/update/waas-restart) e [Otimização de Entrega](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-deliveryoptimization). Prazos obrigatórios podem se sobrepor a horários ativos e preferências de reinício. |
| Desempenho | A [documentação do MMCSS](https://learn.microsoft.com/en-us/windows/win32/procthread/multimedia-class-scheduler-service) descreve a prioridade de CPU para tarefas participantes e informa que o campo **GPU Priority** ainda não é usado. Os comandos de [powercfg](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options) dependem dos planos disponíveis no equipamento de destino. |
| Segurança e drivers | Compare a configuração de VBS com o guia de [integridade da memória](https://learn.microsoft.com/en-us/windows/security/hardware-security/enable-virtualization-based-protection-of-code-integrity). Valide Secure Boot, virtualização e os drivers do equipamento antes da implantação. |
| Explorador | O suporte a [caminhos longos](https://learn.microsoft.com/en-us/windows/win32/fileio/maximum-file-path-limitation) requer adesão do aplicativo. Preferências de aparência e o menu de contexto clássico dependem da implementação do shell e podem perder efeito após atualizações. |
| DISM | Consulte as opções de [provisionamento Appx](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism-app-package--appx-or-appxbundle--servicing-command-line-options?view=windows-11) e as [identidades dos Recursos sob Demanda](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/features-on-demand-non-language-fod?view=windows-11). A oferta e os nomes mudam conforme a imagem. |

## Limites da validação

Os testes automatizados verificam as fichas, o tipo e o endereço dos valores, a resolução do conjunto de controle, os modos de serviço, os perfis e a preservação da identidade completa do DISM nas prévias. Os arquivos ADMX do Windows também ajudam a conferir caminhos e nomes das políticas.

Essas verificações não comprovam que cada opção funciona em todas as edições, que uma ISO modificada inicializa ou que um ajuste melhora o desempenho. Uma identidade sem ficha recebe um aviso avançado. Confira o fornecedor e as dependências antes de alterar qualquer componente fora do catálogo.

Para homologar uma combinação de opções, instale em uma máquina virtual descartável com a mesma edição e compilação do destino. Compare com uma instalação de controle. Crie um segundo usuário para confirmar preferências herdadas, valide os dispositivos e aplicativos usados na organização e teste um ciclo de atualização e reinício. Em ajustes de energia, drivers e jogos, repita a comparação em equipamento de laboratório representativo antes de distribuir a imagem.
