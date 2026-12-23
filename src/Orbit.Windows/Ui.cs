using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Orbit.Windows;

/// <summary>Segoe Fluent Icons code points, which also exist in Segoe MDL2 Assets on Windows 10.</summary>
internal static class Glyphs
{
    public const string Music = "\uE8D6", Shelf = "\uE8B7", Focus = "\uE916", Awake = "\uE706", Usage = "\uE9D9", Tools = "\uE71D",
        Settings = "\uE713", Back = "\uE72B", Play = "\uE768", Pause = "\uE769", Next = "\uE893", Previous = "\uE892",
        Close = "\uE711", Pin = "\uE718", Unpin = "\uE77A", Copy = "\uE8C8", Reveal = "\uE838", Clipboard = "\uE77F",
        Volume = "\uE767", Mute = "\uE74F", Globe = "\uE774", Calculator = "\uE8EF", Text = "\uE8D2", Code = "\uE943",
        Compare = "\uE8AB", Coffee = "\uEC32", Add = "\uE710", Remove = "\uE738", Refresh = "\uE72C", Down = "\uE70D",
        File = "\uE8A5", Launcher = "\uECAA", Snippet = "\uE90A", Search = "\uE721", Edit = "\uE70F", MoveUp = "\uE74A",
        MoveDown = "\uE74B", Star = "\uE734", StarFilled = "\uE735",
        Note = "\uE70B", Prompter = "\uE8E4", Stopwatch = "\uE823", Convert = "\uF012", Picture = "\uE8B9",
        Microphone = "\uE720", MicrophoneOff = "\uEC54", Stats = "\uEC4A", Devices = "\uE772";
}

/// <summary>Builds the small repeated pieces that views create at runtime.</summary>
internal static class Ui
{
    public static Style Style(string key) => (Style)Application.Current.FindResource(key);
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    public static TextBlock Text(string text, string? style = null, double? size = null)
    {
        var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        if (style is not null) block.Style = Style(style);
        if (size is { } points) block.FontSize = points;
        return block;
    }

    public static TextBlock Icon(string glyph, double size = 15, bool accent = false)
    {
        var icon = Text(glyph, "Icon", size);
        if (accent) icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        return icon;
    }

    public static Button Button(string label, Action action, string style = "Chip", bool selected = false)
    {
        var button = new Button { Content = label, Style = Style(style), Tag = selected ? "Selected" : null };
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>An icon needs a name for screen readers and a tooltip for everyone else.</summary>
    public static Button IconButton(string glyph, string name, Action action, double size = 14)
    {
        var button = new Button { Content = Icon(glyph, size), Style = Style("Quiet"), ToolTip = name };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    public static void Select(Button button, bool selected) => button.Tag = selected ? "Selected" : null;

    public static Border Card(UIElement child, Thickness? padding = null) => new()
    {
        Background = Brush("Card"),
        CornerRadius = new CornerRadius(10),
        Padding = padding ?? new Thickness(10, 7, 6, 7),
        Margin = new Thickness(0, 0, 0, 5),
        Child = child,
    };

    /// <summary>Docks <paramref name="trailing"/> to the right in reading order and fills the rest with <paramref name="main"/>.</summary>
    public static DockPanel Row(UIElement main, params UIElement[] trailing)
    {
        var row = new DockPanel { LastChildFill = true };
        foreach (var item in trailing.Reverse())
        {
            DockPanel.SetDock(item, Dock.Right);
            row.Children.Add(item);
        }
        row.Children.Add(main);
        return row;
    }

    public static Viewbox Mark(double size)
    {
        var canvas = new Canvas { Width = 100, Height = 100 };
        canvas.Children.Add(new Path { Data = (Geometry)Application.Current.FindResource("OrbitFrame"), Fill = Brushes.White });
        canvas.Children.Add(new Path
        {
            Data = (Geometry)Application.Current.FindResource("OrbitNotch"),
            Fill = new LinearGradientBrush(Color.FromRgb(0xFF, 0xC9, 0x8C), Color.FromRgb(0xFF, 0x82, 0x29), 90),
        });
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }
}
