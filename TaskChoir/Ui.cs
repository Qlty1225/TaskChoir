using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using static TaskChoir.Words;

namespace TaskChoir;

internal static class Ui
{
    internal const string Ink = "#20243B", Muted = "#616981", Soft = "#737B94", Light = "#F4F5FA", BorderColor = "#E3E5EF", CanvasColor = "#F7F8FC", Violet = "#6451E4", Tint = "#F0EDFF", Mint = "#117C64", White = "#FFFFFF", Red = "#BA3954", Navy = "#1C1D33", Clear = "Transparent";
    private static readonly Dictionary<string, Brush> BrushesByColor = [];
    public static Brush Paint(string hex)
    {
        if (!BrushesByColor.TryGetValue(hex, out var brush))
        {
            brush = (Brush)new BrushConverter().ConvertFromString(hex)!;
            brush.Freeze(); BrushesByColor.Add(hex, brush);
        }
        return brush;
    }

    internal static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
    public static TextBlock Txt(string text, double size = 14, string color = Ink, bool bold = false, bool wrap = false) =>
        new()
        {
            Text = text,
            FontSize = size,
            Foreground = Paint(color),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            LineHeight = Math.Ceiling(size * 1.48)
        };
    public static TextBlock Symbol(string glyph, double size = 16, string color = Muted) =>
        new()
        {
            Text = glyph,
            FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Foreground = Paint(color),
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    public static Border Space(double h, double w = 0) => new() { Height = h, Width = w };
    public static Border X(double width) => Space(0, width);
    public static Border Rule(string color = BorderColor) => new() { Height = 1, Background = Paint(color) };
    public static StackPanel Col(params UIElement[] items) { var box = new StackPanel(); foreach (var x in items) box.Children.Add(x); return box; }
    public static StackPanel Row(params UIElement[] items) { var box = Col(items); box.Orientation = Orientation.Horizontal; box.VerticalAlignment = VerticalAlignment.Center; return box; }
    public static Grid Spread(UIElement left, UIElement right, bool stretchRight = false)
    {
        Grid g = new();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = stretchRight ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = stretchRight ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Grid.SetColumn(right, 1); g.Children.Add(left); g.Children.Add(right); return g;
    }
    public static Grid Columns(IReadOnlyList<UIElement> items, double gap = 12)
    {
        Grid g = new();
        for (int i = 0; i < items.Count; i++)
        {
            if (i > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(items[i], i * 2); g.Children.Add(items[i]);
        }
        return g;
    }
    public static ScrollViewer Scroll(UIElement child) => new() { Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    public static Border Box(UIElement child, string fill = White, double radius = 14, double padding = 16, string stroke = BorderColor) =>
        new()
        {
            Child = child,
            CornerRadius = new CornerRadius(radius),
            Background = Paint(fill),
            Padding = new Thickness(padding),
            BorderBrush = Paint(stroke),
            BorderThickness = new Thickness(stroke == Clear ? 0 : 1)
        };
    public static Border Pill(string text, string fill = Tint, string color = Violet)
    {
        var result = Box(Txt(text, 11.5, color, true), fill, 12, 0, Clear);
        result.Padding = new Thickness(9, 3, 9, 3); result.VerticalAlignment = VerticalAlignment.Center;
        result.HorizontalAlignment = HorizontalAlignment.Left;
        return result;
    }
    public static Button Click(UIElement content, Action action, string fill = White, string border = BorderColor, double px = 12, double py = 8)
    {
        var b = new Button
        {
            Content = content,
            Background = Paint(fill),
            BorderBrush = Paint(border),
            Padding = new Thickness(px, py, px, py),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        b.Click += (_, _) => action(); return b;
    }
    public static Button Btn(string label, Action action, string icon = "", string style = "plain", bool small = false)
    {
        (string bg, string fg, string stroke) = style switch
        {
            "main" => (Violet, White, Violet),
            "soft" => (Tint, Violet, Clear),
            "link" => (Clear, Violet, Clear),
            "quiet" => (Clear, Muted, Clear),
            "danger" => ("#FFF0F2", Red, Clear),
            "dark" => (Navy, White, Navy),
            _ => (White, Ink, BorderColor)
        };
        var labelUi = Txt(label, small ? 12 : 13.5, fg, true);
        var content = icon.Length > 0 ? Row(Symbol(icon, small ? 13 : 15, fg), X(label.Length > 0 ? 7 : 0), labelUi) : Row(labelUi);
        content.HorizontalAlignment = HorizontalAlignment.Center;
        var b = Click(content, action, bg, stroke, small ? 9 : 14, small ? 5 : 9);
        AutomationProperties.SetName(b, label);
        return b;
    }
    public static Button IconBtn(string icon, string label, Action action, string style = "quiet")
    {
        var b = Btn("", action, icon, style, true);
        b.ToolTip = label; b.Height = 31; b.Width = 32; b.Padding = new Thickness(2); AutomationProperties.SetName(b, label);
        return b;
    }
    public static ComboBox Pick(IEnumerable<string> options, int current, Action<int> change, string label)
    {
        ComboBox b = new() { ItemsSource = options.ToArray(), SelectedIndex = current, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(b, label);
        b.SelectionChanged += (_, _) => { if (b.SelectedIndex >= 0) change(b.SelectedIndex); };
        return b;
    }
    public static TextBox Input(string text, string label, int limit = 100, bool multi = false)
    {
        var field = new TextBox
        {
            Text = text,
            MaxLength = limit,
            AcceptsReturn = multi,
            TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = multi ? VerticalAlignment.Top : VerticalAlignment.Center,
            VerticalScrollBarVisibility = multi ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden,
            MinHeight = multi ? 80 : 34
        };
        AutomationProperties.SetName(field, label);
        return field;
    }
    public static Grid Hint(TextBox field, string hint, double x = 11, double y = 0) => Hint(field, hint, out _, x, y);
    public static Grid Hint(TextBox field, string hint, out TextBlock placeholder, double x = 11, double y = 0)
    {
        var label = Txt(hint, field.FontSize, Soft, false, field.AcceptsReturn);
        placeholder = label;
        label.IsHitTestVisible = false; label.Margin = new Thickness(x, y, x, 0);
        if (field.AcceptsReturn) label.VerticalAlignment = VerticalAlignment.Top;
        void Refresh() => label.Visibility = field.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        field.TextChanged += (_, _) => Refresh(); Refresh();
        var grid = new Grid(); grid.Children.Add(field); grid.Children.Add(label); return grid;
    }
    public static TextBox Readable(string text, double size = 14, double max = 330)
    {
        var field = Input(text, "Output", int.MaxValue, true);
        field.IsReadOnly = true; field.IsUndoEnabled = false; field.FontSize = size;
        field.MinHeight = 0; field.MaxHeight = max; field.Padding = new Thickness(0);
        field.BorderThickness = new Thickness(0); field.Background = Paint(Clear); field.Cursor = Cursors.IBeam;
        field.SetValue(TextBlock.LineHeightProperty, size * 1.65);
        return field;
    }
    public static StackPanel Labeled(string title, UIElement field) => Col(Txt(title, 12.5, Muted, true), Space(7), field);
    public static Image Logo(int width)
    {
        var icon = new IconBitmapDecoder(new Uri("pack://application:,,,/TaskChoir;component/Assets/TaskChoir.ico"),
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var image = new Image { Source = icon.Frames.OrderByDescending(f => f.PixelWidth).First(), Width = width, Height = width, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality); return image;
    }
    public static Border Avatar(Agent agent, int size = 38)
    {
        var shades = new[] { (Tint, Violet), ("#DFF5F1", "#14735D"), ("#FFEBDB", "#A34826"), ("#E5EDFF", "#3453B6"), ("#FCE5F0", "#AF386B") };
        var shade = shades[agent.Label.Aggregate(0, (total, c) => (total * 31 + c) % shades.Length)];
        (string glyph, string back, string fore) = agent.Kind switch
        {
            Adapter.OpenAi or Adapter.OpenAiResponses => ("AI", "#E0F7EF", "#12795F"),
            Adapter.Codex => ("C", "#DAF5EE", "#14725B"),
            Adapter.DeepSeekHarness or Adapter.DeepSeek => ("D", "#DFECFF", "#2865D8"),
            Adapter.Claude or Adapter.Anthropic => ("Cl", "#FFF0E6", "#B45327"),
            Adapter.Gemini or Adapter.GeminiCli => ("G", "#EDE6FF", "#7D46C7"),
            Adapter.Grok => ("X", "#E9EBF1", "#212536"),
            Adapter.Actions => ("\uE9D5", "#EAE8FF", "#6253DF"),
            Adapter.Risks => ("\uE7BA", "#FFF0DE", "#B26016"),
            Adapter.Metrics => ("\uE9D9", "#DBF7F1", "#147C65"),
            _ => (agent.Label.Length > 0 ? System.Globalization.StringInfo.GetNextTextElement(agent.Label).ToUpperInvariant() : "A", shade.Item1, shade.Item2)
        };
        var label = agent.Local ? Symbol(glyph, size * .48, fore) : Txt(glyph, size * .46, fore, true);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * .31), Background = Paint(back), Child = label, VerticalAlignment = VerticalAlignment.Center };
    }
    public static Border CheckMark(bool selected) => new()
    {
        Child = selected ? Symbol("\uE73E", 11, White) : null,
        Background = Paint(selected ? Violet : White),
        BorderBrush = Paint(selected ? Violet : "#C9CDDD"),
        BorderThickness = new Thickness(1),
        Width = 18,
        Height = 18,
        CornerRadius = new CornerRadius(5),
        VerticalAlignment = VerticalAlignment.Center
    };
    public static FrameworkElement Motif(Flow flow, bool on)
    {
        var line = Paint(on ? "#9182FF" : "#A4ABC0"); var fill = Paint(on ? Violet : "#6A718A");
        Canvas c = new() { Width = 78, Height = 34, HorizontalAlignment = HorizontalAlignment.Left };
        void Segment(double x, double y, double t, double s) => c.Children.Add(new Line { X1 = x, Y1 = y, X2 = t, Y2 = s, Stroke = line, StrokeThickness = 1.7 });
        void Dot(double x, double y, double r = 5, bool accent = false)
        {
            var dot = new Ellipse { Width = 2 * r, Height = 2 * r, Fill = accent ? Paint(on ? "#41B598" : "#8B9CB1") : fill, Stroke = Paint(on ? "#F4F2FF" : White), StrokeThickness = 1.4 };
            Canvas.SetLeft(dot, x - r); Canvas.SetTop(dot, y - r); c.Children.Add(dot);
        }
        if (flow == Flow.Parallel)
        {
            foreach (double y in new double[] { 5, 17, 29 })
            {
                Segment(6, 17, 32, y); Segment(32, y, 60, 17); Dot(32, y, 4.6);
            }
            Dot(6, 17, 5.4); Dot(60, 17, 5.4, true);
        }
        else if (flow == Flow.Review)
        {
            foreach (double y in new double[] { 7, 27 })
            {
                Segment(6, 17, 25, y); Segment(25, y, 45, 34 - y); Segment(25, y, 45, y); Segment(45, y, 64, 17);
            }
            foreach (double y in new double[] { 7, 27 }) { Dot(25, y, 5); Dot(45, y, 5); }
            Dot(6, 17); Dot(64, 17, 5, true);
        }
        else
        {
            Segment(6, 23, 25, 10); Segment(25, 10, 44, 23); Segment(44, 23, 63, 10);
            Dot(6, 23, 5.5); Dot(25, 10, 5.5); Dot(44, 23, 5.5); Dot(63, 10, 5.5, true);
        }
        return c;
    }
}
