using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinForge.UI;

/// <summary>Ícones vetoriais da interface. A cor acompanha o estado do controle pai.</summary>
public sealed class Symbol : Control
{
    public static readonly DependencyProperty NameKeyProperty = DependencyProperty.Register(
        nameof(NameKey), typeof(string), typeof(Symbol), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public string NameKey { get => (string)GetValue(NameKeyProperty); set => SetValue(NameKeyProperty, value); }

    private static readonly Dictionary<string, Geometry> Icons = new Dictionary<string, string>
    {
        ["disc"] = "M22 12 A10 10 0 1 1 2 12 A10 10 0 1 1 22 12 M15 12 A3 3 0 1 1 9 12 A3 3 0 1 1 15 12 M5.8 10 Q6.6 6.8 10 5.8 M18.2 14 Q17.3 17.5 14 18.2",
        ["grid"] = "M3 3 H10 V10 H3Z M14 3 H21 V10 H14Z M3 14 H10 V21 H3Z M14 14 H21 V21 H14Z",
        ["sliders"] = "M2 6 H5 M11 6 H22 M2 12 H13 M19 12 H22 M2 18 H7 M13 18 H22 M5 6 A3 3 0 1 0 11 6 A3 3 0 1 0 5 6 M13 12 A3 3 0 1 0 19 12 A3 3 0 1 0 13 12 M7 18 A3 3 0 1 0 13 18 A3 3 0 1 0 7 18",
        ["services"] = "M5 3H19Q21 3 21 5V9Q21 11 19 11H5Q3 11 3 9V5Q3 3 5 3Z M5 13H19Q21 13 21 15V19Q21 21 19 21H5Q3 21 3 19V15Q3 13 5 13Z M7 7H8 M7 17H8",
        ["box"] = "M12 2L21.5 7V17L12 22L2.5 17V7Z M2.5 7L12 12L21.5 7 M12 12V22 M7.25 4.5L16.75 9.5",
        ["monitor"] = "M4 3H20Q22 3 22 5V15Q22 17 20 17H4Q2 17 2 15V5Q2 3 4 3Z M12 17V21 M7.5 21H16.5 M9 10L11 12L15 8",
        ["chip"] = "M5 5H19V19H5Z M9 9H15V15H9Z M9 2V5 M15 2V5 M9 19V22 M15 19V22 M2 9H5 M2 15H5 M19 9H22 M19 15H22",
        ["profiles"] = "M2 7L12 2L22 7L12 12Z M2 12L12 17L22 12 M2 17L12 22L22 17",
        ["build"] = "M4 15V19Q4 21 6 21H18Q20 21 20 19V15 M12 16V3 M6.5 8.5L12 3L17.5 8.5",
        ["recovery"] = "M3 4V10H9 M3 10A9 9 0 1 1 5.3 18 M12 7V12L15.5 14",
        ["folder"] = "M2 18V6Q2 4 4 4H9L12 7H19Q21 7 21 9V10 M2 18L5 11H22L19 19Q18.5 20 17 20H4Q2 20 2 18Z",
        ["save"] = "M4 3H17L21 7V19Q21 21 19 21H5Q3 21 3 19V5Q3 3 4 3Z M8 3V9H16V3 M8 21V14H16V21",
        ["search"] = "M17.5 10.5A7.5 7.5 0 1 1 2.5 10.5A7.5 7.5 0 1 1 17.5 10.5 M15.5 16L21.3 21.5",
        ["arrow"] = "M3 12H21 M14 5L21 12L14 19",
        ["external"] = "M5 19L19 5 M6 5H19V18",
        ["right"] = "M9 5L16 12L9 19",
        ["close"] = "M6 6L18 18M6 18L18 6",
        ["panel"] = "M4 3.5H20Q22 3.5 22 5.5V18.5Q22 20.5 20 20.5H4Q2 20.5 2 18.5V5.5Q2 3.5 4 3.5Z M14.5 3.5V20.5",
        ["info"] = "M22 12A10 10 0 1 1 2 12A10 10 0 1 1 22 12 M12 11V17 M12 7V7.5",
        ["warn"] = "M10.4 4Q12 1 13.6 4L22 18.5Q23 21 20 21H4Q1 21 2 18.5Z M12 9V13 M12 17V17.3",
        ["terminal"] = "M4 5L11 12L4 19 M13 19H21",
        ["spark"] = "M10 4 Q11 12 18 13 Q11 14 10 22 Q9 14 2 13 Q9 12 10 4Z M19 2V8 M16 5H22",
        ["game"] = "M7 6H17Q20 6 21 11L22 17Q22 22 18 19L15 16H9L6 19Q2 22 2 17L3 11Q4 6 7 6Z M5.5 11H10 M7.75 8.75V13.25 M15 12H15.4 M17.5 10H17.9",
        ["code"] = "M8 6L2 12L8 18 M16 6L22 12L16 18 M14 3L10 21",
        ["feather"] = "M3 21L16 8 M6 18V12L14 4A5 5 0 0 1 21 11L18 14H13L15 16L13 18Z",
        ["refresh"] = "M3 4V10H9 M21 20V14H15 M3 10A9 9 0 0 1 19 6 M21 14A9 9 0 0 1 5 18",
        ["check"] = "M4 12L9 17L20 6",
        ["plus"] = "M4 12H20 M12 4V20"
    }.ToDictionary(x => x.Key, x => { var shape = Geometry.Parse(x.Value); shape.Freeze(); return shape; });

    protected override void OnRender(DrawingContext dc)
    {
        if (!Icons.TryGetValue(NameKey ?? "", out var geometry)) return;
        var scale = Math.Min(ActualWidth, ActualHeight) / 24;
        if (scale <= 0) return;
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(null, new Pen(Foreground, 1.75)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
        }, geometry);
        dc.Pop();
    }
}
