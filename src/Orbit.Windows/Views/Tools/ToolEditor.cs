using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Orbit.Core.Tools;

namespace Orbit.Windows.Views.Tools;

/// <summary>Chooses and orders the tabs and My tools.</summary>
internal sealed class ToolEditor : IslandView
{
    private readonly StackPanel _rows = new();

    public ToolEditor()
    {
        Content = ToolUi.Scroll(_rows);
        Host.Layout.Changed += () => ToolUi.Redraw(_rows, Draw);
        Draw();
    }

    private void Draw()
    {
        _rows.Children.Clear();
        var tabs = Host.Layout.Tabs;
        var favourites = Host.Layout.Favourites;

        Heading($"Tabs ({tabs.Count} of {OrderedIds.MaxTabs})", "Tools always keeps a tab, so you can reach everything else.", "Reset tabs", Host.Layout.ResetTabs);
        for (var i = 0; i < tabs.Count; i++)
        {
            var id = tabs[i];
            var (name, glyph) = ToolRegistry.Tab(id);
            Row(name, glyph,
                ToolUi.Enable(Ui.IconButton(Glyphs.MoveUp, $"Move {name} tab earlier", () => Host.Layout.MoveTab(id, -1), 11), i > 0),
                ToolUi.Enable(Ui.IconButton(Glyphs.MoveDown, $"Move {name} tab later", () => Host.Layout.MoveTab(id, 1), 11), i < tabs.Count - 1),
                ToolUi.Enable(Ui.IconButton(Glyphs.Close, $"Remove {name} tab", () => Host.Layout.Unpin(id), 10), id != OrderedIds.ToolsTab));
        }

        Heading("Tools", "Star a tool to show it in My tools. Pin it to give it a tab.", "Reset My tools", Host.Layout.ResetFavourites);
        foreach (var id in favourites) ToolRow(ToolRegistry.Tool(id), favourites.IndexOf(id), favourites.Count, tabs);
        foreach (var tool in ToolRegistry.All.Where(t => !favourites.Contains(t.Id))) ToolRow(tool, -1, 0, tabs);

        var pages = ToolRegistry.PagesWithoutTabs(tabs).ToList();
        if (pages.Count == 0) return;
        Heading("Pages without a tab", "You can still open these from search, All tools and the Orbit menu.");
        foreach (var page in pages) Row(page.Name, page.Glyph, PinButton(page.TabId, page.Name, tabs));
    }

    /// <param name="at">The tool's place in My tools, or -1.</param>
    private void ToolRow(ToolEntry tool, int at, int count, List<string> tabs)
    {
        var starred = at >= 0;
        var star = Ui.IconButton(starred ? Glyphs.StarFilled : Glyphs.Star,
            starred ? $"Remove {tool.Name} from My tools" : $"Add {tool.Name} to My tools", () => Host.Layout.ToggleFavourite(tool.Id), 13);
        if (starred) star.SetResourceReference(ForegroundProperty, "Accent");
        var actions = new List<UIElement>();
        if (starred)
        {
            actions.Add(ToolUi.Enable(Ui.IconButton(Glyphs.MoveUp, $"Move {tool.Name} earlier", () => Host.Layout.MoveFavourite(tool.Id, -1), 11), at > 0));
            actions.Add(ToolUi.Enable(Ui.IconButton(Glyphs.MoveDown, $"Move {tool.Name} later", () => Host.Layout.MoveFavourite(tool.Id, 1), 11), at < count - 1));
        }
        actions.Add(star);
        actions.Add(PinButton(tool.TabId, tool.Name, tabs));
        Row(tool.Name, tool.Glyph, [.. actions]);
    }

    /// <summary>Pins at once when there is room. A full bar asks which tab to replace.</summary>
    private static Button PinButton(string id, string name, List<string> tabs)
    {
        if (tabs.Contains(id))
        {
            var unpin = Ui.IconButton(Glyphs.Unpin, $"Unpin {name}", () => Host.Layout.Unpin(id), 12);
            unpin.SetResourceReference(ForegroundProperty, "Accent");
            return unpin;
        }
        Button pin = null!;
        pin = Ui.IconButton(Glyphs.Pin, $"Pin {name} as a tab", () =>
        {
            if (tabs.Count < OrderedIds.MaxTabs) { Host.Layout.Pin(id); return; }
            var menu = new ContextMenu { PlacementTarget = pin, Placement = PlacementMode.Bottom };
            foreach (var tab in tabs.Where(t => t != OrderedIds.ToolsTab))
            {
                var item = new MenuItem { Header = "Replace " + ToolRegistry.Tab(tab).Name };
                item.Click += (_, _) => { pin.Focus(); Host.Layout.Pin(id, tab); };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }, 12);
        return pin;
    }

    private void Heading(string title, string hint, string? reset = null, Action? action = null)
    {
        var text = new StackPanel();
        var heading = Ui.Text(title, "Heading", 13);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        text.Children.Add(heading);
        text.Children.Add(Ui.Text(hint, "Caption"));
        var row = reset is null ? Ui.Row(text) : Ui.Row(text, Ui.Button(reset, action!, "Link"));
        row.Margin = new Thickness(0, _rows.Children.Count == 0 ? 0 : 10, 0, 6);
        _rows.Children.Add(row);
    }

    private void Row(string name, string glyph, params UIElement[] actions)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Ui.Icon(glyph, 14, accent: true);
        icon.Width = 18;
        icon.Margin = new Thickness(4, 0, 10, 0);
        label.Children.Add(icon);
        label.Children.Add(Ui.Text(name));
        _rows.Children.Add(Ui.Card(Ui.Row(label, actions), new Thickness(6, 3, 6, 3)));
    }
}
