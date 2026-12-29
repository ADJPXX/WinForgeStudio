using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

public partial class MainWindow : Window
{
    private readonly StudioViewModel model;
    private bool stopped;
    private bool stopping;
    private bool showDock = true;
    private bool overlayOpen;
    private bool onStart;
    private bool scrollPending;
    private string? lastXml;
    private readonly DispatcherTimer xmlTimer = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer elapsedTimer = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch elapsed = new();
    private int lastView;
    private double layoutWidth;
    private double layoutHeight;
    private bool CanDock => layoutWidth >= 990 && !model.IsStart;

    public MainWindow(StudioViewModel vm)
    {
        model = vm;
        InitializeComponent();
        DataContext = vm;
        Workbench.SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width, e.NewSize.Height);
        ApplyLayout(Width, Height - 32);
        Loaded += async (_, _) => await model.InitializeAsync();
        elapsedTimer.Tick += (_, _) =>
        {
            var time = elapsed.Elapsed;
            OperationTime.Text = time.TotalHours < 1 ? time.ToString(@"mm\:ss") :
                $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}";
        };
        xmlTimer.Tick += (_, _) =>
        {
            xmlTimer.Stop();
            if (model.View == 5) RenderXml();
        };
        model.FocusRequested += title =>
        {
            var requested = model.Inspector;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ScrollTo(requested, title));
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.IsBusy) && !stopping)
            {
                if (!model.IsBusy) elapsedTimer.Stop();
                else if (!elapsedTimer.IsEnabled)
                {
                    elapsed.Restart();
                    OperationTime.Text = "00:00";
                    elapsedTimer.Start();
                }
            }
            if (e.PropertyName == nameof(model.Inspector)) Details.ScrollToHome();
            if (e.PropertyName == nameof(model.IsStart) && (onStart != model.IsStart || lastView != model.View))
            {
                overlayOpen = false;
                ApplyLayout(layoutWidth, layoutHeight);
            }
            if (e.PropertyName == nameof(model.View))
            {
                xmlTimer.Stop();
                if (model.View == 5) RenderXml();
            }
            else if (e.PropertyName == nameof(model.Xml) && model.View == 5)
            {
                xmlTimer.Stop();
                xmlTimer.Start();
            }
        };
        model.Log.Lines.CollectionChanged += (_, _) =>
        {
            if (!model.Log.Expanded || scrollPending) return;
            scrollPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                scrollPending = false;
                if (model.Log.Expanded && model.Log.Lines.Count != 0) ConsoleLines.ScrollIntoView(model.Log.Lines[^1]);
            });
        };
    }

    private void ApplyLayout(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        layoutWidth = width;
        layoutHeight = height;
        onStart = model.IsStart;
        lastView = model.View;
        bool wide = width >= 1170;
        bool compact = height < 640;
        bool docked = CanDock && showDock;
        if (CanDock) overlayOpen = false;
        double padding = width >= 1300 ? 36 : width >= 990 ? 24 : 16;
        double side = Math.Round(Math.Clamp(width * .248, 300, 370));
        Rail.Width = new GridLength(wide ? 212 : 70);
        DockWidth.Width = new GridLength(docked ? side : 0);
        InspectorPanel.Width = CanDock ? side : Math.Min(370, width - Rail.Width.Value - 36);
        InspectorPanel.Visibility = VisibleWhen(docked || overlayOpen);
        Shade.Visibility = VisibleWhen(overlayOpen);
        InspectorButton.Foreground = (Brush)FindResource(docked || overlayOpen ? "Accent" : "Muted");
        Toolbar.Height = Brand.Height = compact ? 56 : 68;
        Toolbar.Padding = new Thickness(padding, 0, padding, 0);
        Workspace.Margin = new Thickness(padding, compact ? 12 : 26, padding, compact ? 10 : 20);
        PageHeading.Visibility = VisibleWhen(!onStart);
        PageHeading.Margin = new Thickness(0, 0, 0, compact ? 12 : 21);
        PageTitle.FontSize = compact ? 23 : 29;
        ConsoleLines.Height = Math.Clamp(Math.Round(height * .235), 105, 250);
        // Deixe espaço para rolar os resultados mesmo com avisos e opções avançadas.
        AppTools.MaxHeight = Math.Max(126, height - (compact ? 375 : 460));
        SetLayoutResource("ShowCaption", VisibleWhen(!compact));
        SetLayoutResource("ShowHint", VisibleWhen(!docked));
        SetLayoutResource("ShowNav", VisibleWhen(wide));
        SetLayoutResource("ShowSections", VisibleWhen(wide && height >= 680));
        double reservedHeight = compact ? 244 : wide && height >= 680 ? 308 : 262;
        SetLayoutResource("NavHeight", Math.Clamp(Math.Floor((height - reservedHeight) / 9), 27, 44));
        SetLayoutResource("ToolNames", VisibleWhen(width >= 900));
        double available = width - Rail.Width.Value - padding * 2;
        SetLayoutResource("SearchWidth", Math.Clamp(available - (width >= 900 ? 438 : 298), 180, 410));
        SetLayoutResource("ProgressWidth", width < 820 ? 62d : 118d);

        double contentWidth = available - DockWidth.Width.Value;
        SetLayoutResource("ProfileColumns", contentWidth >= 710 ? 2 : 1);
        SetLayoutResource("PanelPadding", new Thickness(compact || contentWidth < 600 ? 14 : 20));
        double horizontal = contentWidth < 600 ? 10 : 15, vertical = compact ? 9 : 11;
        SetLayoutResource("RowPadding", new Thickness(horizontal, vertical, horizontal, vertical));

        bool large = width >= 1660 && height >= 1000;
        WelcomeBody.MaxWidth = large ? 1130 : 1000;
        double center = Math.Min(WelcomeBody.MaxWidth, available);
        bool narrow = center < 790;
        double heroHeight = Math.Clamp(height * .425, 210, large ? 460 : 390);
        Hero.Height = Math.Round(Math.Min(heroHeight, Math.Max(210, center * .52)));
        DiscArt.Margin = narrow ? new Thickness(-4, 0, -4, 0) : new Thickness(0);
        HeroText.Margin = new Thickness(0, 0, narrow ? 6 : 18, 0);
        HeroTitle.FontSize = Math.Floor(Math.Clamp(Math.Min(center * .059, height * .063), 31, large ? 64 : 56));
        HeroTitle.LineHeight = Math.Round(HeroTitle.FontSize * 1.13);
        HeroTitle.Margin = new Thickness(0, 0, 0, compact ? 9 : 15);
        HeroSubtitle.MaxWidth = large ? 384 : 330;
        HeroSubtitle.FontSize = narrow || compact ? 14 : large ? 18 : 16;
        HeroSubtitle.LineHeight = narrow || compact ? 21 : large ? 27 : 24;
        OpenAction.Margin = new Thickness(0, compact ? 16 : 24, 0, 0);
        PresetTitle.Margin = height < 680 ? new Thickness(0, 15, 0, 8) : new Thickness(0, 32, 0, 15);
        SetLayoutResource("PresetColumns", center < 515 ? 2 : 4);
        SetLayoutResource("TileFontSize", center < 626 ? 13d : 15d);
        SetLayoutResource("TileHeight", compact ? 101d : large ? 148d : 134d);
        SetLayoutResource("TileIconSize", compact ? 30d : 36d);
        SetLayoutResource("TilePadding", new Thickness(center < 626 ? 9 : narrow || compact ? 12 : 17));
    }

    private void SetLayoutResource(string key, object value)
    {
        if (!Equals(Workbench.Resources[key], value)) Workbench.Resources[key] = value;
    }

    private static Visibility VisibleWhen(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private void ToggleInspector(object sender, RoutedEventArgs args)
    {
        if (CanDock) showDock = !showDock;
        else overlayOpen = !overlayOpen;
        ApplyLayout(layoutWidth, layoutHeight);
        if (overlayOpen) CloseInspector.Focus();
        else if (InspectorPanel.Visibility == Visibility.Collapsed) InspectorButton.Focus();
    }

    private void ShowHelp(object sender, RoutedEventArgs args)
    {
        Inspect(sender, args);
        if (InspectorPanel.Visibility != Visibility.Visible) ToggleInspector(sender, args);
        args.Handled = true;
    }

    private void DismissInspector(object sender, MouseButtonEventArgs args)
    {
        if (overlayOpen) ToggleInspector(sender, args);
        args.Handled = true;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int key, ref int value, int size);
    private void WindowReady(object? sender, EventArgs args)
    {
        int on = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));
        if (SystemParameters.WorkArea.Width < 1440 || SystemParameters.WorkArea.Height < 920)
            WindowState = WindowState.Maximized;
    }

    private void ScrollTo(Help requested, string title)
    {
        if (ReferenceEquals(requested, Guide.Workspace))
        {
            model.WorkspaceExpanded = true;
            WorkspaceChooser.Focus();
            return;
        }
        if (ReferenceEquals(requested, Guide.Residues))
        {
            ResidueButton.Focus();
            return;
        }
        if (ReferenceEquals(requested, Guide.Recovery))
        {
            CleanupNow.Focus();
            return;
        }
        if (ReferenceEquals(requested, Guide.AutoRecovery))
        {
            RecoveryToggle.Focus();
            return;
        }
        ItemsControl? list = model.Page switch
        {
            1 => ComponentList, 2 => TweakList, 3 => ServiceList, 4 => ProgramList,
            5 => FieldList, 7 => PresetList, _ => null
        };
        if (list == null) return;
        var items = list.Items.Cast<IGuide>();
        object? item = items.FirstOrDefault(c => ReferenceEquals(c.Help, requested))
            ?? items.FirstOrDefault(c => c.Help.Title == title);
        if (item == null) return;
        if (list is ListBox box)
        {
            box.SelectedItem = item;
            box.ScrollIntoView(item);
        }
        else (list.ItemContainerGenerator.ContainerFromItem(item) as FrameworkElement)?.BringIntoView();
    }

    private void Inspect(object sender, RoutedEventArgs args)
    {
        if (overlayOpen || sender is not FrameworkElement element) return;
        var help = element.Tag as Help ?? (element.DataContext as IGuide)?.Help;
        if (help != null) model.Inspector = help;
    }

    private void ToggleChoice(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border row || !model.Idle) return;
        var current = e.OriginalSource as DependencyObject;
        while (current is Visual && current != row)
        {
            if (current is ComboBox or TextBox or PasswordBox or System.Windows.Controls.Primitives.ButtonBase) return;
            current = VisualTreeHelper.GetParent(current);
        }
        if (row.DataContext is Choice { Available: true } c) c.Selected = !c.Selected;
        if (row.DataContext is Field { Flag: true } f) f.Marked = !f.Marked;
    }

    private void SetPassword(object sender, RoutedEventArgs args)
    {
        if (sender is PasswordBox { DataContext: Field { Secret: true } f } box) f.Password = box.Password;
    }
    private void LoadPassword(object sender, RoutedEventArgs args)
    {
        if (sender is PasswordBox { DataContext: Field { Secret: true } f } box) box.Password = f.Password;
    }

    private void Keys(object sender, KeyEventArgs args)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && args.Key is Key.S or Key.O && model.Idle)
        {
            args.Handled = true;
            if (args.Key == Key.S) model.SaveProfileCommand.Execute(null);
            else model.LoadProfileCommand.Execute(null);
            return;
        }
        if (args.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (overlayOpen) ToggleInspector(sender, args);
            Search.Focus(); Search.SelectAll(); args.Handled = true;
        }
        if (args.Key == Key.F1 || (args.Key == Key.Escape && overlayOpen))
        {
            ToggleInspector(sender, args);
            args.Handled = true;
        }
        else if (args.Key == Key.Escape && model.Log.Expanded && model.Query.Length == 0)
        {
            model.Log.Expanded = false;
            args.Handled = true;
        }
        else if (args.Key == Key.Escape) model.Query = "";
    }
    private void NavClick(object sender, MouseButtonEventArgs e) => model.Query = "";
    private void FocusSearch(object sender, RoutedEventArgs e) => Search.Focus();
    private void PayloadHelp(object sender, RoutedEventArgs e) => model.Inspector = Guide.Payload;
    private void ToggleLog(object sender, RoutedEventArgs e)
    {
        if (overlayOpen) ToggleInspector(sender, e);
        model.Log.Expanded = !model.Log.Expanded;
        if (model.Log.Expanded && model.Log.Lines.Count > 0) ConsoleLines.ScrollIntoView(model.Log.Lines[^1]);
    }

    private void DragApp(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && sender is FrameworkElement { DataContext: QueueRow item } element)
            DragDrop.DoDragDrop(element, new DataObject(typeof(QueueRow), item), DragDropEffects.Move);
    }
    private void OverApp(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(QueueRow)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }
    private void DropApp(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QueueRow target } && e.Data.GetData(typeof(QueueRow)) is QueueRow source)
            model.Reorder(source, model.Queue.IndexOf(target));
    }

    private void RenderXml()
    {
        var xml = model.Xml;
        if (lastXml == xml) return;
        lastXml = xml;
        var offset = XmlPreview.VerticalOffset;
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        foreach (Match token in Regex.Matches(xml, """<!--[\s\S]*?-->|</?[\w:?-]+|"[^"]*"|[^<"]+|."""))
        {
            var brush = token.Value.StartsWith('<') ? Brushes.LightSkyBlue :
                token.Value.StartsWith('"') ? Brushes.LightSalmon : Brushes.Gainsboro;
            paragraph.Inlines.Add(new Run(token.Value) { Foreground = brush });
        }
        XmlPreview.Document = new FlowDocument(paragraph) { PagePadding = new Thickness(0) };
        XmlPreview.ScrollToVerticalOffset(offset);
    }

    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (stopped) return;
        e.Cancel = true;
        if (stopping) return;
        if (model.CanCancel && MessageBox.Show("Cancelar o trabalho e aguardar a limpeza?", Title,
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        stopping = true;
        elapsedTimer.Stop();
        xmlTimer.Stop();
        IsEnabled = false;
        try
        {
            await model.CloseAsync();
            if (model.Log.LogFile != null && model.Log.FileError != null)
                WarnOnExit("O log da sessão pode estar incompleto. Confira o espaço livre e as permissões da pasta de logs.");
        }
        catch (Exception error)
        {
            model.Log.RecordError(error);
            WarnOnExit($"O encerramento não foi confirmado (0x{error.HResult:X8}). Confira as sessões na próxima abertura.");
        }
        finally
        {
            stopped = true;
            if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke(Close);
        }

        void WarnOnExit(string warning)
        {
            Trace.TraceError(warning);
            if (!Dispatcher.HasShutdownStarted)
                MessageBox.Show(this, warning, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
