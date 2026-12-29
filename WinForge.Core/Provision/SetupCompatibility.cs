namespace WinForge.Core;

/// <summary>Compara o plano compartilhado da ISO com os metadados já lidos da mídia.</summary>
public static class SetupCompatibility
{
    // A edição principal vem primeiro, na ordem de exportação. A prévia permite
    // revisar o plano sem exigir nem materializar a senha do XML de produção.
    public static string[] Validate(StudioProfile profile, IReadOnlyList<Edition> selected,
        IReadOnlyList<Edition> boots, int bootIndex, bool hasQueue)
    {
        if (selected.Count == 0) throw new InvalidDataException("Selecione uma edição do Windows.");
        var setup = profile.Setup;
        Provision.ValidateRegion(setup);
        string arch = Provision.Architecture(selected[0].Architecture);
        var answer = Provision.BuildAnswer(setup, arch, hasQueue, preview: true);
        bool usesPe = answer.Elements().Any(pass => (string?)pass.Attribute("pass") == "windowsPE");
        bool labConfig = Provision.BootEdits(setup).Length > 0;
        bool editsBoot = labConfig || setup.Partition || profile.Drivers.Any(d => d.Boot);
        var warnings = new List<string>();
        if (usesPe || editsBoot)
        {
            var boot = FindSetup(boots, bootIndex, editsBoot, warnings);
            if (boot != null)
            {
                if (Provision.Architecture(boot.Architecture) != arch)
                    throw new InvalidDataException($"O índice {boot.Index} de boot.wim usa {boot.Architecture}. " +
                        $"Selecione o Windows Setup compatível com a edição principal ({arch}).");
                CheckLanguage(setup.Language, boot, "Windows PE", warnings);
            }
        }

        foreach (var edition in selected)
        {
            if ((answer.HasElements || hasQueue) && Provision.Architecture(edition.Architecture) != arch)
                throw new InvalidDataException($"A edição {edition.Name} usa {edition.Architecture}. " +
                    $"Mantenha apenas edições compatíveis com a arquitetura {arch} da automação compartilhada.");
            CheckLanguage(setup.Language, edition, "Windows instalado", warnings);
            var advice = OobeAdvice(edition, setup);
            if (advice.Length != 0) warnings.Add(advice);
        }
        if (setup.OmitLocalPassword)
            warnings.Add("Administrador local sem senha no XML. A edição ou a política de senhas pode exigir uma senha " +
                "ou impedir a criação da conta. Se aceita, qualquer pessoa com acesso local pode entrar como administrador.");
        if (labConfig)
            warnings.Add("O Windows Setup pode ignorar as opções de LabConfig mesmo com os valores em boot.wim e windowsPE.");
        if (hasQueue && setup.SetupComplete)
            warnings.Add("Uma chave OEM pode impedir a execução de SetupComplete.cmd. Verifique a fila na edição de destino.");
        return warnings.ToArray();
    }

    private static Edition? FindSetup(IReadOnlyList<Edition> boots, int index, bool writing, List<string> warnings)
    {
        var marked = boots.Where(b => b.WimBootable == true).ToArray();
        if (marked.Length > 1)
            throw new InvalidDataException("Há mais de um índice marcado para inicialização em boot.wim. Confira a mídia.");
        if (!writing && boots.Count == 0)
        {
            warnings.Add("Sem inventário de boot.wim. Confira a arquitetura e o idioma do Windows PE na mídia.");
            return null;
        }
        // O XML não altera o índice de inicialização. Para gravar em boot.wim,
        // somente a seleção explícita pode autorizar o destino da montagem.
        if (!writing && index <= 0)
        {
            if (marked.Length == 1) index = marked[0].Index;
            else if (boots.Count == 1) index = boots[0].Index;
        }
        var candidates = boots.Where(b => b.Index == index).ToArray();
        if (index <= 0 || candidates.Length != 1)
            throw new InvalidDataException("Selecione um índice válido e único do Windows Setup em boot.wim.");
        var boot = candidates[0];
        if (marked.Length == 1 && marked[0].Index != index)
            throw new InvalidDataException($"O índice {index} de boot.wim difere do índice de inicialização {marked[0].Index}. " +
                "Confira a seleção do Windows Setup.");
        if (boot.WimBootable == false)
            throw new InvalidDataException($"O índice {index} de boot.wim não está marcado para inicialização. Confira a mídia.");
        if (boot.WimBootable == null)
            warnings.Add($"O DISM não confirmou o índice de inicialização. Verifique se o índice {index} " +
                $"({boot.Name}) de boot.wim contém o Windows Setup.");
        return boot;
    }

    private static void CheckLanguage(string language, Edition image, string stage, List<string> warnings)
    {
        if (language.Length == 0) return;
        string target = $"{stage}, índice {image.Index} ({image.Name})";
        if (image.Languages.Length == 0)
            warnings.Add($"O DISM não confirmou os idiomas em {target}. Verifique se {language} está disponível.");
        else if (!image.Languages.Split(';').Contains(language, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"O idioma {language} não consta em {target}. " +
                $"Escolha um idioma comum à mídia. Idiomas informados pelo DISM para este índice — {image.Languages}.");
    }

    public static string OobeAdvice(Edition? edition, SetupOptions setup)
    {
        if (!setup.BypassNRO && !setup.HideOnlineAccount && !setup.HideNetwork && setup.UserName.Length == 0)
            return "";
        string requested = setup.BypassNRO ? "BypassNRO" : "configuração de rede e conta";
        if (setup.UserName.Length > 0)
            requested = setup.BypassNRO ? "conta local e BypassNRO" : "conta local";
        string note = Version.TryParse(edition?.Version, out var version) ? version.Build switch
        {
            >= 26300 => "26300 ou posterior. Não presuma o comportamento de builds anteriores.",
            >= 26200 => "25H2 • O acesso offline pode sofrer restrições nesta revisão.",
            >= 26100 => "24H2 • A disponibilidade do fluxo offline pode variar por revisão e edição.",
            _ => "Confira as exigências de rede e conta da edição."
        } : "Não foi possível identificar a build.";
        string source = edition == null ? "Sem edição selecionada" : $"{edition.Name} ({edition.Version})";
        string restriction = setup.BypassNRO ? " O Windows pode ignorar BypassNRO e exigir internet e conta Microsoft." : "";
        return $"{source} • OOBE não homologado para {requested}. {note}{restriction} Teste em VM com e sem rede.";
    }
}
