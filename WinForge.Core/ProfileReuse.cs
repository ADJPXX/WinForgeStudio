namespace WinForge.Core;

public sealed record ProfileEdition(string Name, string Architecture, string Version)
{
    internal static ProfileEdition From(Edition edition) =>
        new(edition.Name, edition.Architecture, edition.Version);
}

public sealed record EditionMatch(Edition? Primary, Edition[] Retained, Edition? Boot, string[] Warnings);
public sealed record ComponentMatch(Component[] Selected, string[] Warnings);

/// <summary>Índices de uma mídia não identificam a mesma edição em outras imagens.</summary>
public sealed record ProfileImage(ProfileEdition Primary, ProfileEdition[] Retained, ProfileEdition? Boot)
{
    public static ProfileImage? Capture(Edition? primary, IEnumerable<Edition> retained, Edition? boot)
    {
        if (primary == null) return null;
        var keep = retained.Prepend(primary).DistinctBy(e => e.Index).Select(ProfileEdition.From).ToArray();
        return new(ProfileEdition.From(primary), keep, boot == null ? null : ProfileEdition.From(boot));
    }

    internal void Validate()
    {
        static bool Invalid(ProfileEdition? e) => e == null || string.IsNullOrWhiteSpace(e.Name) ||
            string.IsNullOrWhiteSpace(e.Architecture) || string.IsNullOrWhiteSpace(e.Version);
        if (Invalid(Primary) || Retained == null || Retained.Any(Invalid) ||
            Boot != null && Invalid(Boot) || !Retained.Contains(Primary) ||
            Retained.DistinctBy(e => (e.Name.ToUpperInvariant(), e.Architecture.ToUpperInvariant())).Count() != Retained.Length)
            throw new InvalidDataException("O perfil contém edições incompletas ou repetidas ou não inclui a edição principal.");
    }

    public EditionMatch Match(IEnumerable<Edition> editions, IEnumerable<Edition> boots)
    {
        Validate();
        var install = editions.ToArray();
        var warnings = new List<string>();

        Edition? Find(ProfileEdition saved, IEnumerable<Edition> available, string role)
        {
            var candidates = available.Where(e =>
                saved.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase) &&
                saved.Architecture.Equals(e.Architecture, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            string label = $"{role} {saved.Name} ({saved.Architecture})";
            if (candidates.Length != 1)
            {
                warnings.Add(candidates.Length == 0
                    ? $"{label} não encontrada na mídia."
                    : $"{label} aparece mais de uma vez na mídia. A seleção é ambígua.");
                return null;
            }
            var found = candidates[0];
            if (saved.Version != found.Version)
                warnings.Add($"{label} mudou da versão {saved.Version} para {found.Version}.");
            return found;
        }

        var primary = Find(Primary, install, "Edição principal");
        var keep = new List<Edition>();
        if (primary != null) keep.Add(primary);
        foreach (var saved in Retained.Where(e => e != Primary))
            if (Find(saved, install, "Edição adicional") is { } edition) keep.Add(edition);
        var boot = Boot == null ? null : Find(Boot, boots, "Imagem de inicialização");
        return new(primary, keep.ToArray(), boot, warnings.ToArray());
    }
}

public sealed partial class StudioProfile
{
    // A compatibilidade da edição autoriza exibir o pedido do perfil. Só o inventário
    // da imagem de trabalho autoriza efetivamente remover cada identidade completa.
    public bool CanDeferAppxInspection(EditionMatch? match) =>
        Image != null && match is { Primary: { } edition, Warnings.Length: 0 } &&
        Image.Primary == ProfileEdition.From(edition) &&
        FirstSignInFamilies.Count == 0 && Components.Count is > 0 and <= 2048 &&
        Components.All(c => c is { Kind: "Appx", Enable: false } &&
            DismCommands.IsAppxId(c.Name) && !DismCommands.IsEssential(c.Name));

    // A família Appx inclui o identificador do editor. O nome de exibição nunca é um alvo DISM.
    private sealed record AppxIdentity(string Family, string Architecture, string Resource)
    {
        public static AppxIdentity? Parse(string fullName)
        {
            if (!DismCommands.IsAppxId(fullName)) return null;
            string[] p = fullName.Split('_');
            return new(p[0] + "_" + p[4], p[2], p[3]);
        }
    }

    /// <summary>Propõe seleções do inventário atual para revisão. A aplicação ainda exige as identidades exatas.</summary>
    public ComponentMatch MatchComponents(IEnumerable<Component> inventory, bool allowPackages)
    {
        if (Components.Count == 0) return new([], []);
        var items = inventory.ToArray();
        var exact = items.ToLookup(c => (c.Kind, c.Name));
        ILookup<string, (Component Item, AppxIdentity? Id)>? families = null;
        ILookup<string, (Component Item, AppxIdentity? Id)> IndexFamilies() => items.Where(c => c.Kind == "Appx")
            .Select(c => (Item: c, Id: AppxIdentity.Parse(c.Name)))
            .Where(pair => pair.Id != null).ToLookup(pair => pair.Id!.Family, StringComparer.OrdinalIgnoreCase);
        var selected = new List<Component>();
        var warnings = new List<string>();
        var targets = new HashSet<Component>();
        foreach (var change in Components)
        {
            var candidates = exact[(change.Kind, change.Name)];
            if (candidates.Count() > 1)
            {
                warnings.Add($"{change.Name} ignorado. Há identificadores repetidos no inventário.");
                continue;
            }
            var target = candidates.FirstOrDefault();
            if (target == null && change.Kind == "Appx" && AppxIdentity.Parse(change.Name) is { } saved)
            {
                var family = (families ??= IndexFamilies())[saved.Family];
                if (family.Count() > 1)
                {
                    warnings.Add($"{change.Name} ignorado. Há mais de um pacote para a mesma família Appx.");
                    continue;
                }
                if (family.FirstOrDefault() is { Id: { } current, Item: var item })
                {
                    if (saved.Architecture != current.Architecture || saved.Resource != current.Resource)
                    {
                        warnings.Add($"{change.Name} ignorado. A arquitetura ou o recurso difere de {item.Name}.");
                        continue;
                    }
                    target = item;
                }
            }
            if (target == null)
                warnings.Add($"{change.Name} ignorado. Componente ausente ou identidade incompatível com a mídia.");
            else if (DismCommands.Protected(target))
                warnings.Add($"{target.Name} ignorado. Componente protegido ou em estado indisponível ({target.State}).");
            else if (target.Kind == "Package" && !allowPackages)
                warnings.Add($"{target.Name} ignorado. Pacotes do sistema exigem autorização avançada nesta sessão.");
            else if (change.Enable && target.Kind is not ("Feature" or "Capability"))
                warnings.Add($"{target.Name} ignorado. Não é possível ativar este tipo de componente.");
            else if (target.Active == change.Enable)
                warnings.Add($"{target.Name} ignorado. A imagem já está no estado solicitado ({target.State}).");
            else if (!targets.Add(target))
                warnings.Add($"{change.Name} ignorado. {target.Name} já foi selecionado.");
            else
            {
                if (target.Name != change.Name)
                    warnings.Add($"Versão Appx diferente. Confira a substituição de {change.Name} por {target.Name}.");
                selected.Add(target);
            }
        }
        return new(selected.ToArray(), warnings.ToArray());
    }
}
