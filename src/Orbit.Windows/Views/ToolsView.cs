using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Orbit.Core.Tools;
using Orbit.Windows.Views.Tools;

namespace Orbit.Windows.Views;

/// <summary>
/// Search over a grid of small tools. Opening a tool replaces the grid until Back or Esc.
/// Each tool is created the first time it's opened.
/// </summary>
public sealed class ToolsView : IslandView
{
    /// <summary>Enough to fill the page twice. Drawing every match on each key press would make typing lag.</summary>
    private const int FirstResults = 12;

    private readonly IslandWindow _island;
    private readonly Dictionary<string, IslandView> _created = [];
    private ToolEditor? _editor;

    private readonly TextBox _search = new() { MaxLength = ToolSearch.MaxQuery };
    private readonly Button _clear, _mine, _all;
    private readonly DockPanel _choices;
    private readonly TextBlock _status = ToolUi.Status();
    private readonly UniformGrid _grid = new() { Columns = 3, Margin = new Thickness(-4, 0, -4, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly StackPanel _results = new();
    private readonly ScrollViewer _list;
    private readonly DockPanel _home = new() { Height = 240 };

    private readonly DockPanel _toolPage = new() { Height = 330 };
    private readonly TextBlock _title = Ui.Text("", "Heading", 15);
    private readonly ContentControl _body = new() { Focusable = false };

    private List<SearchItem>? _index;
    private List<SearchItem> _matches = [];
    private IslandView? _current;
    private bool _active, _openedFromTab, _showAll, _gridStale = true;

    public ToolsView(IslandWindow island)
    {
        _island = island;

        var box = ToolUi.Field(_search, "Search tools, apps and snippets", "Find a tool, app or snippet", leftInset: 34);
        AutomationProperties.SetHelpText(_search, "Enter opens the first match. Down moves to the list.");
        var glass = Ui.Icon(Glyphs.Search, 14, accent: true);
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.Margin = new Thickness(12, 0, 0, 0);
        glass.IsHitTestVisible = false;
        box.Children.Add(glass);
        _clear = Ui.IconButton(Glyphs.Close, "Clear search", () => { _search.Clear(); _search.Focus(); }, 10);
        _clear.HorizontalAlignment = HorizontalAlignment.Right;
        _clear.Margin = new Thickness(0, 0, 4, 0);
        box.Children.Add(_clear);
        _search.TextChanged += (_, _) => Draw();
        DockPanel.SetDock(box, Dock.Top);
        _home.Children.Add(box);

        _mine = Ui.Button("My tools", () => ShowAll(false));
        _all = Ui.Button("All tools", () => ShowAll(true));
        _all.Margin = new Thickness(6, 0, 0, 0);
        var sets = new StackPanel { Orientation = Orientation.Horizontal };
        sets.Children.Add(_mine);
        sets.Children.Add(_all);
        _choices = Ui.Row(sets, Ui.Button("Edit tools and tabs", Edit, "Link"));
        var bar = new Grid { Height = 30, Margin = new Thickness(0, 8, 0, 6) };
        bar.Children.Add(_choices);
        bar.Children.Add(_status);
        DockPanel.SetDock(bar, Dock.Top);
        _home.Children.Add(bar);
        _list = ToolUi.Scroll(_grid);
        _home.Children.Add(_list);
        _home.PreviewKeyDown += OnHomeKey;
        _home.PreviewTextInput += OnHomeText;

        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-7, 0, 0, 8) };
        header.Children.Add(Ui.IconButton(Glyphs.Back, "Back to Tools", ShowHome, 12));
        header.Children.Add(_title);
        DockPanel.SetDock(header, Dock.Top);
        _toolPage.Children.Add(header);
        _toolPage.Children.Add(_body);

        Host.Launcher.Changed += Stale;
        Host.Snippets.Changed += Stale;
        Host.Layout.Changed += Stale;
        Content = _home;
        Draw();
    }

    /// <summary>Raised when a tool opens or closes, so the tab bar can show where the user is.</summary>
    internal event Action? Navigated;

    /// <summary>The open tool's id, or null on the search page and while editing.</summary>
    internal string? CurrentTool { get; private set; }

    /// <summary>What's typed in the search box. Snapshots set it.</summary>
    internal string Query { set => _search.Text = value; }

    /// <param name="fromTab">The tool has its own tab, so Esc closes Orbit as it does on other tabs.</param>
    internal void Open(string id, bool fromTab = false)
    {
        var entry = ToolRegistry.Tool(id);
        if (!_created.TryGetValue(id, out var tool)) _created[id] = tool = entry.Create();
        OpenPage(tool, entry.Name, id, fromTab);
    }

    internal void Edit() => OpenPage(_editor ??= new ToolEditor(), "Edit tools and tabs", null, fromTab: false);

    private void OpenPage(IslandView page, string title, string? id, bool fromTab)
    {
        var focus = _home.IsKeyboardFocusWithin;
        _openedFromTab = fromTab;
        if (!ReferenceEquals(_current, page))
        {
            if (_active) _current?.Hidden();
            _current = page;
            CurrentTool = id;
            _title.Text = title;
            _body.Content = page;
            Content = _toolPage;
            if (_active) page.Shown();
        }
        if (focus) WhenReady(() => page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
        Navigated?.Invoke();
    }

    public void ShowHome()
    {
        if (_current is null) return;
        var focus = _toolPage.IsKeyboardFocusWithin;
        if (_active) _current.Hidden();
        _current = null;
        CurrentTool = null;
        _body.Content = null;
        Content = _home;
        Draw();
        if (focus) FocusSearch();
        Navigated?.Invoke();
    }

    /// <summary>Starts a new search, ready to type.</summary>
    internal void StartSearch()
    {
        ShowHome();
        _search.Clear();
        FocusSearch();
    }

    /// <summary>One step back for Esc: out of a tool, then out of a search.</summary>
    /// <returns>False when there's nowhere left to go, so Orbit should close.</returns>
    internal bool StepBack()
    {
        if (_current is not null)
        {
            if (_openedFromTab) return false;
            ShowHome();
            return true;
        }
        if (_search.Text.Length == 0) return false;
        _search.Clear();
        _search.Focus();
        return true;
    }

    public override void Shown()
    {
        _active = true;
        if (_current is not null) _current.Shown(); else Draw();
    }

    public override void Hidden()
    {
        _active = false;
        _current?.Hidden();
    }

    public override void Refresh() => _current?.Refresh();

    private void FocusSearch() => WhenReady(() => { _search.Focus(); _search.SelectAll(); });

    /// <summary>Waits for the new page to be laid out. This still runs before the next key press is handled.</summary>
    private void WhenReady(Action action) => Dispatcher.InvokeAsync(action, DispatcherPriority.Loaded);

    private void Stale()
    {
        _index = null;
        _gridStale = true;
        if (_active && _current is null) Draw();
    }

    private void ShowAll(bool all)
    {
        _showAll = all;
        _gridStale = true;
        Draw();
        _list.ScrollToTop();
    }

    private void Draw()
    {
        var searching = !string.IsNullOrWhiteSpace(_search.Text);
        _clear.Visibility = _search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _choices.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        _status.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        _list.Content = searching ? _results : _grid;
        if (searching) DrawResults(_search.Text); else DrawGrid();
    }

    private void DrawGrid()
    {
        _matches = [];
        _results.Children.Clear();
        ToolUi.Say(_status, "");
        if (!_gridStale) return;
        _gridStale = false;
        Choose(_mine, !_showAll);
        Choose(_all, _showAll);
        _grid.Children.Clear();
        foreach (var tool in _showAll ? ToolRegistry.All : Host.Layout.Favourites.Select(ToolRegistry.Tool))
            Tile(tool.Name, tool.Glyph, () => Open(tool.Id));
        if (_showAll)
        {
            foreach (var page in ToolRegistry.PagesWithoutTabs(Host.Layout.Tabs)) // They still need a way in.
                Tile(page.Name, page.Glyph, () => _island.Expand(page.Tab));
        }
        else if (_grid.Children.Count == 0) Tile("Choose tools", Glyphs.Add, Edit);

        static void Choose(Button button, bool on)
        {
            Ui.Select(button, on);
            AutomationProperties.SetItemStatus(button, on ? "Selected" : "");
        }
    }

    private void Tile(string name, string glyph, Action open)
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
        AutomationProperties.SetName(tile, name);
        tile.Click += (_, _) => open();
        _grid.Children.Add(tile);
    }

    private void DrawResults(string query)
    {
        _index ??=
        [
            .. ToolRegistry.All.Select(t => new SearchItem(SearchKind.Tool, t.Id, t.Name, t.Keywords)),
            .. Host.Launcher.Items.Select(p => new SearchItem(SearchKind.App, p, LauncherList.DisplayName(p), "")),
            .. ToolRegistry.Pages.Where(p => p.Tab != IslandTab.Tools).Select(p => new SearchItem(SearchKind.Page, p.TabId, p.Name, p.Keywords)),
            .. Host.Snippets.Items.Select(s => new SearchItem(SearchKind.Snippet, s.Shortcut, s.Shortcut, s.Text)),
        ];
        _matches = ToolSearch.Find(query, _index);
        _results.Children.Clear();
        foreach (var item in _matches.Take(FirstResults)) _results.Children.Add(Result(item, _results.Children.Count == 0));
        if (_matches.Count > FirstResults) _results.Children.Add(Ui.Button($"Show all {_matches.Count} results", ShowRest, "Link"));
        _list.ScrollToTop();
        var count = _matches.Count == 1 ? "1 result." : $"{_matches.Count} results.";
        ToolUi.Say(_status, _matches.Count == 0 ? "No matches. Try a tool, an app you pinned or a snippet’s shortcut."
            : $"{count} Enter {(_matches[0].Kind == SearchKind.Snippet ? "copies" : "opens")} {_matches[0].Name}.");
    }

    private void ShowRest()
    {
        _results.Children.RemoveAt(FirstResults);
        foreach (var item in _matches.Skip(FirstResults)) _results.Children.Add(Result(item, false));
        _results.UpdateLayout();
        _results.Children[FirstResults].Focus();
    }

    private Button Result(SearchItem item, bool first)
    {
        var snippet = item.Kind == SearchKind.Snippet ? Host.Snippets.Find(item.Id) : null;
        FrameworkElement icon = item.Kind switch
        {
            SearchKind.Tool => Ui.Icon(ToolRegistry.Tool(item.Id).Glyph, 14, accent: true),
            SearchKind.Page => Ui.Icon(ToolRegistry.Tab(item.Id).Glyph, 14, accent: true),
            SearchKind.App => LauncherTool.Icon(item.Id, 18),
            _ => Ui.Icon(Glyphs.Snippet, 14, accent: true),
        };
        icon.Width = 18;
        icon.Margin = new Thickness(0, 0, 10, 0);
        var name = Ui.Text(item.Name);
        name.Margin = new Thickness(0, 0, 10, 0);
        name.MaxWidth = 260;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var about = Ui.Text(snippet?.Preview ?? item.Kind.ToString(), "Caption");
        about.TextWrapping = TextWrapping.NoWrap;
        about.TextTrimming = TextTrimming.CharacterEllipsis;
        var label = new DockPanel();
        label.Children.Add(icon);
        label.Children.Add(name);
        label.Children.Add(about);
        var row = new Button
        {
            Content = label, Style = Ui.Style("Chip"), Tag = first ? "Selected" : null, Margin = new Thickness(0, 0, 0, 5), MinHeight = 34,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(row, snippet is null ? $"{item.Name}, {about.Text.ToLowerInvariant()}" : $"Copy {item.Name}: {snippet.Preview}");
        row.Click += (_, _) => Run(item);
        return row;
    }

    private async void Run(SearchItem item)
    {
        switch (item.Kind)
        {
            case SearchKind.Tool:
                Open(item.Id);
                break;
            case SearchKind.Page:
                _island.Expand(ToolRegistry.Pages.First(p => p.TabId == item.Id).Tab);
                break;
            case SearchKind.App:
                await LauncherTool.OpenAsync(item.Id, _status, _island);
                break;
            case SearchKind.Snippet when Host.Snippets.Find(item.Id) is { } snippet:
                if (Host.ClipboardWatcher.Copy(snippet.Text)) _island.Collapse(); // Back to where the user wants to paste.
                else ToolUi.Say(_status, SnippetsTool.CopyFailed);
                break;
        }
    }

    private void OnHomeKey(object sender, KeyEventArgs e)
    {
        if (!_search.IsKeyboardFocused) return;
        if (e.Key == Key.Enter && _matches.Count > 0 && !e.IsRepeat) Run(_matches[0]);
        else if (e.Key == Key.Down) ((Panel)_list.Content).Children.OfType<Button>().FirstOrDefault()?.Focus();
        else return;
        e.Handled = true;
    }

    /// <summary>Typing with a result or tile selected carries on the search.</summary>
    private void OnHomeText(object sender, TextCompositionEventArgs e)
    {
        if (_search.IsKeyboardFocused || string.IsNullOrWhiteSpace(e.Text) || e.Text.Any(char.IsControl)) return;
        e.Handled = true;
        _search.Focus();
        _search.Select(_search.Text.Length, 0);
        _search.SelectedText = e.Text;
        _search.Select(_search.Text.Length, 0);
    }
}
