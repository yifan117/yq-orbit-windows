using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Orbit.Windows.Views.Tools;

namespace Orbit.Windows.Views;

/// <summary>A grid of small tools. Opening one replaces the grid until Back or Esc.</summary>
public sealed class ToolsView : IslandView
{
    internal static readonly (string Name, string Glyph, Func<IslandView> Create)[] All =
    [
        ("Clipboard", Glyphs.Clipboard, () => new ClipboardTool()),
        ("App volume", Glyphs.Volume, () => new VolumeTool()),
        ("World clocks", Glyphs.Globe, () => new ClocksTool()),
        ("Math pad", Glyphs.Calculator, () => new MathTool()),
        ("Text cleanup", Glyphs.Text, () => new CleanupTool()),
        ("Dev tools", Glyphs.Code, () => new DevTool()),
        ("Compare text", Glyphs.Compare, () => new CompareTool()),
    ];

    private readonly Dictionary<string, IslandView> _created = [];
    private readonly UniformGrid _grid = new() { Columns = 3, Margin = new Thickness(-4) };
    private readonly DockPanel _toolPage = new() { Height = 330 };
    private readonly TextBlock _title = Ui.Text("", "Heading", 15);
    private readonly ContentControl _body = new() { Focusable = false };
    private IslandView? _current;

    public ToolsView()
    {
        foreach (var (name, glyph, _) in All)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = Ui.Icon(glyph, 16, accent: true);
            icon.Margin = new Thickness(0, 0, 10, 0);
            label.Children.Add(icon);
            label.Children.Add(Ui.Text(name));
            var tile = new Button
            {
                Content = label, Style = Ui.Style("Chip"), Margin = new Thickness(4), MinHeight = 42,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            System.Windows.Automation.AutomationProperties.SetName(tile, name);
            tile.Click += (_, _) => Open(name);
            _grid.Children.Add(tile);
        }
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-7, 0, 0, 8) };
        header.Children.Add(Ui.IconButton(Glyphs.Back, "All tools", ShowGrid, 12));
        header.Children.Add(_title);
        DockPanel.SetDock(header, Dock.Top);
        _toolPage.Children.Add(header);
        _toolPage.Children.Add(_body);
        Content = _grid;
    }

    public bool InTool => _current is not null;

    internal void Open(string name)
    {
        if (!_created.TryGetValue(name, out var tool)) _created[name] = tool = All.Single(t => t.Name == name).Create();
        _current?.Hidden();
        _current = tool;
        _title.Text = name;
        _body.Content = tool;
        Content = _toolPage;
        tool.Shown();
    }

    public void ShowGrid()
    {
        _current?.Hidden();
        _current = null;
        Content = _grid;
    }

    public override void Shown() => _current?.Shown();
    public override void Hidden() => _current?.Hidden();
    public override void Refresh() => _current?.Refresh();
}
