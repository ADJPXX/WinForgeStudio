using System.Text.Json;

namespace WinForge.KnowledgeBase;

public static partial class Catalog
{
    public const string PinsId = "ui-minimal-start-pins";
    public static IReadOnlyList<(string Id, string Title)> PinOptions { get; } =
        Array.AsReadOnly<(string, string)>([("settings", "Configurações"), ("explorer", "Explorador"),
            ("terminal", "Terminal"), ("calculator", "Calculadora"), ("notepad", "Bloco de Notas"), ("store", "Microsoft Store")]);

    // A origem não confiável fornece apenas IDs fechados. Nunca importar links ou caminhos do perfil.
    private static object PinTarget(string id) => id switch
    {
        "settings" => new { packagedAppId = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel" },
        "explorer" => new { desktopAppLink = @"%APPDATA%\Microsoft\Windows\Start Menu\Programs\File Explorer.lnk" },
        "terminal" => new { packagedAppId = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App" },
        "calculator" => new { packagedAppId = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App" },
        "notepad" => new { packagedAppId = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App" },
        "store" => new { packagedAppId = "Microsoft.WindowsStore_8wekyb3d8bbwe!App" },
        _ => throw new InvalidDataException("O perfil contém um fixado desconhecido.")
    };

    public static TweakDefinition WithStartPins(TweakDefinition tweak, string[]? pins)
    {
        if (tweak.Id != PinsId) throw new ArgumentException("O ajuste não é o layout do Iniciar.", nameof(tweak));
        var original = FindTweak(PinsId);
        if (pins == null || pins is ["settings", "explorer"]) return original;
        if (pins.Length == 0 || pins.Length > PinOptions.Count || pins.Distinct().Count() != pins.Length)
            throw new InvalidDataException("Escolha de um a seis fixados diferentes para o Iniciar.");
        var targets = pins.Select(PinTarget).ToArray();
        string json = JsonSerializer.Serialize(new { applyOnce = true, pinnedList = targets },
            new JsonSerializerOptions { WriteIndented = true });
        var titles = pins.Select(id => PinOptions.Single(item => item.Id == id).Title);
        return original with
        {
            PinLayout = json,
            Help = original.Help with
            {
                Title = "Personalizar os fixados do Iniciar",
                Description = "Substitui todos os fixados iniciais uma vez. A lista escolhida inclui " +
                    string.Join(", ", titles) + ". Depois, cada pessoa pode alterar os atalhos.",
                Risks = original.Help.Risks + " Um atalho não instala o aplicativo. Se ele estiver ausente, o ícone pode não aparecer.",
                Technical = original.Help.Technical.Replace(StartLayout, json, StringComparison.Ordinal)
            }
        };
    }
}
