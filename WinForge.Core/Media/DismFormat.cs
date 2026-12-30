using System.Globalization;
using System.Text.RegularExpressions;

namespace WinForge.Core;

internal sealed record MountedWim(string Mount, string Image, int Index, string Status);

/// <summary>Lê a saída em lista de DISM /English. Não depende do espaçamento das colunas.</summary>
internal static class DismFormat
{
    private static IEnumerable<Dictionary<string, string>> Blocks(string text, string start)
    {
        Dictionary<string, string>? fields = null;
        using var lines = new StringReader(text);
        while (lines.ReadLine() is { } line)
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line[..colon].TrimStart('\uFEFF').Trim().Replace(" ", "").Replace("\t", "").ToUpperInvariant();
            if (key == start)
            {
                if (fields is not null) yield return fields;
                fields = new();
            }
            if (fields != null && !fields.TryAdd(key, line[(colon + 1)..].Trim()) &&
                (key is "STATE" or "SIZE" or "VERSION" or "ARCHITECTURE" ||
                 start == "INDEX" && key is "NAME" or "EDITION" or "SERVICEPACKBUILD" or "LANGUAGES" or "WIMBOOTABLE"))
                throw new InvalidDataException($"O DISM informou o campo {key} mais de uma vez.");
        }
        if (fields is not null) yield return fields;
    }

    private static string Field(Dictionary<string, string> fields, string name) =>
        fields.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new InvalidDataException($"DISM não informou o campo {name}.");

    private static int Index(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i > 0
            ? i : throw new InvalidDataException("Índice DISM inválido.");

    public static int[] Indexes(string text)
    {
        var ids = Blocks(text, "INDEX").Select(b => Index(b["INDEX"])).ToArray();
        if (ids.Length == 0 || ids.Distinct().Count() != ids.Length)
            throw new InvalidDataException("Nenhum índice válido ou índices repetidos no arquivo.");
        return ids;
    }

    public static Edition Detail(string text)
    {
        var records = Blocks(text, "INDEX").Take(2).ToArray();
        if (records.Length != 1)
            throw new InvalidDataException("A consulta da edição deve retornar um único índice.");
        var fields = records[0];
        string version = Field(fields, "VERSION");
        if (version.Count(c => c == '.') == 2 && fields.TryGetValue("SERVICEPACKBUILD", out string? revision)
            && int.TryParse(revision, out _)) version += "." + revision;
        string size = Field(fields, "SIZE");
        if (size.EndsWith("bytes", StringComparison.OrdinalIgnoreCase)) size = size[..^5].TrimEnd();
        // O separador de milhar varia com a configuração regional, inclusive via /English.
        string digits = Regex.Replace(size, @"[\s.,'’]", "");
        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) || bytes <= 0)
            throw new InvalidDataException("O tamanho da edição retornado pelo DISM é inválido.");
        return new(Index(fields["INDEX"]), Field(fields, "NAME"), version, Field(fields, "ARCHITECTURE"), bytes)
        {
            EditionId = fields.GetValueOrDefault("EDITION", ""),
            Languages = fields.ContainsKey("LANGUAGES") ? ImageLanguages(text) : ""
        };
    }

    // Em /Get-ImageInfo /Index as etiquetas podem vir nas linhas seguintes, sem chave.
    // Uma lista não reconhecida não permite concluir que um pacote está ausente.
    private static string ImageLanguages(string text)
    {
        var tags = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        bool reading = false;
        using var lines = new StringReader(text);
        while (lines.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            int colon = line.IndexOf(':');
            if (!reading)
            {
                if (colon < 0 || !line[..colon].TrimEnd().Equals("Languages", StringComparison.OrdinalIgnoreCase))
                    continue;
                reading = true;
                line = line[(colon + 1)..].Trim();
            }
            else if (colon >= 0 || line.Equals("The operation completed successfully.", StringComparison.OrdinalIgnoreCase))
                break;
            foreach (string item in line.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                const string marker = "(Default)";
                var tag = item.EndsWith(marker, StringComparison.OrdinalIgnoreCase) ? item[..^marker.Length].TrimEnd() : item;
                if (!Regex.IsMatch(tag, @"\A[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})+\z")) return "";
                tags.Add(tag);
            }
        }
        return string.Join(";", tags);
    }

    public static MountedWim[] Mounts(string text)
    {
        // Uma listagem incompleta nunca autoriza apagar o diário ou iniciar limpeza global.
        var lines = text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        int start = Array.FindIndex(lines, s => s.Equals("Mounted images:", StringComparison.OrdinalIgnoreCase));
        if (start < 0 || lines.Length <= start + 2 ||
            !lines[^1].Equals("The operation completed successfully.", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A lista de montagens do DISM está incompleta ou em idioma inesperado.");
        if (lines.Length == start + 3 && lines[start + 1].Equals("No mounted images found.", StringComparison.OrdinalIgnoreCase))
            return [];

        var result = new List<MountedWim>();
        Dictionary<string, string> record = [];
        void Finish()
        {
            string dir = Field(record, "MOUNTDIR"), file = Field(record, "IMAGEFILE");
            if (!Path.IsPathFullyQualified(dir) || !Path.IsPathFullyQualified(file))
                throw new InvalidDataException("Caminho de montagem incompleto.");
            result.Add(new(dir, file, Index(Field(record, "IMAGEINDEX")), Field(record, "STATUS")));
            record.Clear();
        }
        foreach (string line in lines[(start + 1)..^1])
        {
            int pos = line.IndexOf(':');
            if (pos <= 0) throw new InvalidDataException("Linha de montagem não reconhecida pelo WinForge.");
            string key = line[..pos].Replace(" ", "").ToUpperInvariant();
            if (key == "MOUNTSTATUS") key = "STATUS";
            if (key == "MOUNTDIR" && record.Count != 0) Finish();
            if ((record.Count == 0 && key != "MOUNTDIR") ||
                key is not ("MOUNTDIR" or "IMAGEFILE" or "IMAGEINDEX" or "MOUNTEDREAD/WRITE" or "STATUS") ||
                !record.TryAdd(key, line[(pos + 1)..].Trim()))
                throw new InvalidDataException("Identidade de montagem inválida ou duplicada.");
        }
        Finish();
        if (result.Select(item => Path.TrimEndingDirectorySeparator(Path.GetFullPath(item.Mount)))
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
            throw new InvalidDataException("O DISM listou o mesmo diretório de montagem mais de uma vez.");
        return result.ToArray();
    }

    public static IEnumerable<Component> Components(string kind, string text, bool requireComplete = false)
    {
        if (kind == "Appx")
        {
            var (apps, warning) = ProvisionedApps(text, requireComplete);
            if (warning != null) throw new InvalidDataException(warning);
            foreach (var app in apps) yield return app;
            yield break;
        }

        if (requireComplete && !text.AsSpan().TrimEnd().EndsWith("The operation completed successfully.", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Inventário {kind} incompleto. O DISM não confirmou o fim da consulta.");

        string field = kind switch
        {
            "Capability" => "CAPABILITYIDENTITY",
            "Feature" => "FEATURENAME",
            "Package" => "PACKAGEIDENTITY",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Blocks(text, field))
        {
            string identity = Field(row, field);
            if (!seen.Add(identity))
                throw new InvalidDataException($"Identidade duplicada na lista {kind} do DISM. {identity}");
            yield return Describe(kind, identity, Field(row, "STATE"));
        }
    }

    private static Component Describe(string kind, string id, string state)
    {
        var item = new Component(kind, id, state, false, "");
        bool locked = DismCommands.Protected(item);
        string preview = locked ? $"Bloqueado pelo WinForge • {id} ({state})" :
            "dism.exe " + string.Join(" ", DismCommands.Change("<montagem>", item, !item.Active, true));
        return item with { Locked = locked, Technical = preview };
    }

    // Somente PackageName identifica o pacote que o DISM pode remover. Nunca reconstruir
    // o nome a partir de DisplayName, da versão do catálogo ou da pasta WindowsApps.
    internal static (Component[] Apps, string? Warning) ProvisionedApps(string text, bool requireComplete = true)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int labels = 0, names = 0;
        bool invalid = false, empty = false, success = false;
        using var lines = new StringReader(text);
        while (lines.ReadLine() is { } raw)
        {
            string line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0) continue;
            if (success && requireComplete) invalid = true;
            int pos = line.IndexOf(':');
            if (pos < 0)
            {
                if (line.Equals("The operation completed successfully.", StringComparison.OrdinalIgnoreCase))
                    success = true;
                if (line.ToUpperInvariant() is "NO PROVISIONED APPX PACKAGES FOUND." or "NO PROVISIONED PACKAGES FOUND.")
                    empty = true;
                continue;
            }
            string key = line[..pos].Replace(" ", "").Replace("\t", "").ToUpperInvariant();
            if (key is "DISPLAYNAME" or "NOMEDEEXIBIÇÃO") labels++;
            if (key is not ("PACKAGENAME" or "PACKAGEFULLNAME" or "NOMEDOPACOTE" or "NOMECOMPLETODOPACOTE"))
                continue;
            names++;
            string id = line[(pos + 1)..].Trim();
            if (!DismCommands.IsAppxId(id)) invalid = true;
            else ids.Add(id);
        }

        string? warning = null;
        if (invalid || labels > names || (empty && names != 0))
            warning = "Lista Appx incompleta. O DISM não informou uma identidade de pacote válida para cada aplicativo.";
        else if (ids.Count == 0 && !(empty && success))
            warning = "Não foi possível reconhecer a lista de aplicativos do DISM. Não há confirmação de que a edição esteja sem aplicativos.";
        else if (requireComplete && !success)
            warning = "A saída Appx do DISM terminou sem confirmação de sucesso. Não é seguro salvar a imagem.";
        return (ids.Select(id => Describe("Appx", id, "Provisioned")).ToArray(), warning);
    }
}

internal static class DismCommands
{
    private static readonly Regex SafeId = new(@"\A[A-Za-z0-9][A-Za-z0-9+_.~-]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex AppxId = new(
        @"\A[A-Za-z0-9][A-Za-z0-9.-]{2,49}_[0-9]{1,5}(?:\.[0-9]{1,5}){3}_" +
        @"(?:x86|x64|arm|arm64|x86a64|neutral)_(?:~|[A-Za-z0-9.-]{0,30})_[A-Za-z0-9]{13}\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IsAppxId(string id) => id.Length <= 160 && SafeId.IsMatch(id) && AppxId.IsMatch(id) &&
        id.Split('_', 3)[1].Split('.').All(n => ushort.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out _));

    private static readonly string[] Essential =
    [
        "foundation", "servicingstack", "rollupfix", "cumulativeupdate", "editionpack", "edition-specific",
        "editionspecific", "client-desktop", "client-core", "client-features", "client-languagepack", "securityhealth",
        "defender", "secHealthUI", "firewall", "winlogon", "bootenvironment", "oobe", "shellexperiencehost",
        "startmenuexperiencehost", "windowsappRuntime", "vclibs", "microsoft.net.native", "microsoft.ui.xaml",
        "microsoft.windowsstore", "microsoft.storepurchaseapp", "microsoft.desktopappinstaller", "aad.brokerplugin",
        "bitlocker", "secureboot", "codeintegrity", "microsoft.windows.client.cbs", "language.basic",
        "bootmgr", "credentialprovider", "ueficapsule", "kernel", "edition~", "baseos", "client-drivers",
        "deployment-image-servicing", "windows-setup-", "windows-recovery", "windows-servicing",
        "microsoftwindows.client.aix", "microsoftwindows.client.cbs", "microsoftwindows.client.core",
        "Windows.Client.ShellComponents",
        "Edge.Webview2.Platform", "Microsoft-Edge-WebView-FOD-Package"
    ];

    internal static bool IsEssential(string name) =>
        Essential.Any(token => name.Contains(token, StringComparison.OrdinalIgnoreCase));

    private static bool IsPrintingFeature(Component item) => item.Kind == "Feature" &&
        (item.Name.Equals("Printing-Foundation-Features", StringComparison.OrdinalIgnoreCase) ||
         item.Name.Equals("Printing-Foundation-InternetPrinting-Client", StringComparison.OrdinalIgnoreCase));

    // Revalidar mesmo que o objeto venha de uma interface ou perfil que tenha removido a trava.
    public static bool Protected(Component item) =>
        item.Locked || !SafeId.IsMatch(item.Name) ||
        (!IsPrintingFeature(item) && IsEssential(item.Name)) ||
        item.Kind switch
        {
            "Appx" => item.State != "Provisioned" || !IsAppxId(item.Name),
            "Package" => item.State != "Installed" || !item.Name.Contains('~'),
            "Capability" => item.State is not ("Installed" or "Not Present"),
            "Feature" => item.State is not ("Enabled" or "Disabled" or "Disabled with Payload Removed"),
            _ => true
        };

    public static string[] Change(string mount, Component item, bool enable, bool advanced, string? source = null)
    {
        if (Protected(item) || (item.Kind == "Package" && !advanced))
            throw new InvalidOperationException($"Componente protegido, pendente ou sem autorização avançada. {item.Name}");
        if (enable == item.Active) throw new InvalidOperationException($"Estado incompatível com a operação. {item.Name}");
        string[] action = (item.Kind, enable) switch
        {
            ("Appx", false) => ["/Remove-ProvisionedAppxPackage", "/PackageName:" + item.Name],
            ("Package", false) => ["/Remove-Package", "/PackageName:" + item.Name],
            ("Feature", false) => ["/Disable-Feature", "/FeatureName:" + item.Name],
            ("Feature", true) => ["/Enable-Feature", "/FeatureName:" + item.Name, "/All", "/LimitAccess"],
            ("Capability", false) => ["/Remove-Capability", "/CapabilityName:" + item.Name],
            ("Capability", true) => ["/Add-Capability", "/CapabilityName:" + item.Name, "/LimitAccess"],
            _ => throw new InvalidOperationException("Operação não suportada para este componente.")
        };
        if (enable && !string.IsNullOrWhiteSpace(source)) action = [..action, "/Source:" + Path.GetFullPath(source)];
        return ["/English", "/Image:" + mount, "/NoRestart", ..action];
    }

    public static string[] Export(string source, string destination, int index, bool first)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(index);
        string mode = Path.GetExtension(destination).ToLowerInvariant() switch
        {
            ".esd" => "recovery",
            ".wim" => "max",
            _ => throw new ArgumentException("Escolha .esd ou .wim para a imagem de destino.", nameof(destination))
        };
        string[] common =
        [
            "/Export-Image", "/SourceImageFile:" + source, "/SourceIndex:" + index,
            "/DestinationImageFile:" + destination, "/CheckIntegrity"
        ];
        // DISM só admite /Compress na criação do arquivo, não nos índices anexados.
        return first ? [..common, "/Compress:" + mode] : common;
    }
}
