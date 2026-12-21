using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using WinForge.Core;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public interface IGuide { Help Help { get; } }
public sealed record Section(string Name, string Icon, string Caption);

public sealed partial class Choice : ObservableObject, IGuide
{
    private readonly Action<Choice> changed;
    public object Item { get; }
    public Help Help { get; private set; }
    public string Hint { get; private set; }
    internal void SetHint(string value)
    {
        Hint = value;
        OnPropertyChanged(nameof(Hint));
    }
    public string Group { get; }
    public Choice? SignInOption { get; init; }
    public bool InformationOnly => Group is "Installed" or "Start";
    public string Label => Group == "FirstSignIn" && Item is PackageDefinition app ? app.Title : Help.Title;
    public string[] Modes { get; } = ["Automático", "Manual", "Desativado"];
    public bool IsService => Item is TweakDefinition { Service: not null };
    [ObservableProperty] private bool selected;
    [ObservableProperty] private bool available = true;
    [ObservableProperty] private int mode = 2;

    public Choice(object item, Help help, string group, string hint, Action<Choice> changed)
    {
        Item = item;
        Help = help;
        Group = group;
        Hint = hint;
        this.changed = changed;
    }

    partial void OnSelectedChanged(bool value) => changed(this);
    partial void OnModeChanged(int value)
    {
        if (IsService && value is >= 0 and <= 2)
        {
            Help = Catalog.SetServiceMode((TweakDefinition)Item, value + 2).Help;
            OnPropertyChanged(nameof(Help));
            OnPropertyChanged(nameof(Label));
            changed(this);
        }
    }
}

public sealed class Field(SetupOptions model, PropertyInfo property, Help help, Action<Field> changed) : ObservableObject, IGuide
{
    public Help Help => Plain && Text.Length != 0 && Key != nameof(SetupOptions.ConfirmErase)
        ? help with { Technical = help.Technical + "\nValor selecionado → " + Text }
        : help;
    public string Key => property.Name;
    public bool Flag => property.PropertyType == typeof(bool);
    public bool Secret => Key == nameof(SetupOptions.Password);
    public bool Plain => !Flag && !Secret;
    public bool Marked
    {
        get => Flag && (bool)property.GetValue(model)!;
        set { if (Flag && value != Marked) { property.SetValue(model, value); OnPropertyChanged(); changed(this); } }
    }
    public string Text
    {
        get => Plain ? (string)property.GetValue(model)! : "";
        set
        {
            if (!Plain || value == Text) return;
            property.SetValue(model, value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Help));
            changed(this);
        }
    }
    internal string Password
    {
        get => Secret ? model.Password : "";
        set { if (Secret && value != model.Password) { model.Password = value; changed(this); } }
    }
    public bool Active => Flag ? Marked : Key switch
    {
        nameof(SetupOptions.ConfirmErase) or nameof(SetupOptions.Password) => false,
        nameof(SetupOptions.DiskNumber) => model.Partition,
        _ => Text.Length != 0
    };
}

public sealed partial class EditionRow(Edition edition) : ObservableObject, IGuide
{
    public Edition Data => edition;
    public string Label => $"#{edition.Index}   {edition.Name}";
    public string Info => $"{edition.Architecture}   •   {edition.Version}   •   {edition.SizeBytes / (double)(1L << 30):N2} GiB";
    public Help Help => Guide.Editions with { Technical = Guide.Editions.Technical + $"\n\n{Label}\n{Info}" };
    [ObservableProperty] private bool keep;
    [ObservableProperty] private bool primary;
}

public sealed partial class QueueRow(Software app, Action changed) : ObservableObject, IGuide
{
    public Software App => app;
    [ObservableProperty] private string arguments = app.Arguments;
    public Help Help => app.Help with { Technical = $"{app.Help.Technical}\nArgumentos na fila → {Arguments}" };
    partial void OnArgumentsChanged(string value) { OnPropertyChanged(nameof(Help)); changed(); }
}

public sealed partial class Integration(string path, bool driver, bool boot, bool install, Action changed) : ObservableObject, IGuide
{
    public string Path => path;
    public bool Driver => driver;
    public string Name => System.IO.Path.GetFileName(path);
    [ObservableProperty] private bool toBoot = boot;
    [ObservableProperty] private bool toInstall = install;
    partial void OnToBootChanged(bool value) => Refresh();
    partial void OnToInstallChanged(bool value) => Refresh();
    private void Refresh() { OnPropertyChanged(nameof(Help)); changed(); }
    public Help Help
    {
        get
        {
            var info = driver ? Guide.Drivers : Guide.Updates;
            var target = (ToBoot ? "boot.wim " : "") + (ToInstall ? "install.wim" : "");
            return info with { Technical = info.Technical.Replace(driver ? "<pasta>" : "<arquivo>", $"\"{path}\"") + "\n" + target };
        }
    }
}

public sealed record ProfileRow(Preset Preset, Help Help, string Count) : IGuide
{
    public string ShortName => Preset.Name.Split(" / ")[0];
    public string Size => $"{Preset.Ids.Length} alterações";
    public string Icon => ShortName switch
    {
        "Gamer" => "game", "Workstation" => "code", "Ultra-Lite" => "feather", _ => "spark"
    };
    public string Tint => Icon switch
    {
        "game" => "#BBA6FF", "code" => "#8DC3FF", "feather" => "#FFBD8F", _ => "#75DDC0"
    };
}
public sealed record ResultRow(Help Help, int Page, string Section) : IGuide;
public sealed record AppRow(Software App) : IGuide
{
    public Help Help => App.Help;
}
