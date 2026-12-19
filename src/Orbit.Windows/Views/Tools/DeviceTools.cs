using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Orbit.Core.Tools;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Views.Tools;

/// <summary>Recent text copies, held in memory only and off until the user turns it on.</summary>
internal sealed class ClipboardTool : IslandView
{
    private readonly OrbitSwitch _remember;
    private readonly TextBox _search = new() { Style = Ui.Style("Field"), Margin = new Thickness(0, 4, 0, 8) };
    private readonly StackPanel _items = new();
    private readonly TextBlock _note = Ui.Text("", "Caption");

    public ClipboardTool()
    {
        _remember = new OrbitSwitch("Remember copied text", on => { Host.SetClipboardHistory(on); Draw(); });
        AutomationProperties.SetName(_search, "Search copied text");
        _search.ToolTip = "Search copied text";
        _search.TextChanged += (_, _) => Draw();
        Host.Clipboard.Changed += () => { if (IsVisible) Draw(); };
        var clear = Ui.Button("Clear", () => Host.Clipboard.Clear(), "Link");
        clear.ToolTip = "Removes everything except pinned text";
        var root = new DockPanel();
        foreach (UIElement top in new UIElement[] { _remember, Ui.Row(_search, clear), _note })
        {
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
        }
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _items, Focusable = false });
        Content = root;
    }

    public override void Shown()
    {
        _remember.Show(Host.Settings.ClipboardHistory);
        Draw();
    }

    private void Draw()
    {
        _items.Children.Clear();
        var query = _search.Text.Trim();
        var entries = Host.Clipboard.Entries.Where(e => e.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(e => e.Pinned).ToList();
        _note.Text = entries.Count > 0 ? "" : query.Length > 0 ? "No matches."
            : Host.Settings.ClipboardHistory ? "Text you copy appears here. Quitting Orbit clears it."
            : "Turn this on to keep your last 50 text copies until you quit Orbit. Copies that password managers mark as private are skipped.";
        foreach (var entry in entries)
        {
            var text = Ui.Text(entry.Preview);
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            var copy = new Button { Content = text, Style = Ui.Style("Quiet"), ToolTip = "Copy", HorizontalContentAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(copy, "Copy " + entry.Preview);
            copy.Click += (_, _) => Host.ClipboardWatcher.Copy(entry.Text);
            _items.Children.Add(Ui.Card(Ui.Row(copy,
                Ui.IconButton(entry.Pinned ? Glyphs.Unpin : Glyphs.Pin, entry.Pinned ? "Unpin" : "Pin", () => Host.Clipboard.TogglePin(entry), 12),
                Ui.IconButton(Glyphs.Close, "Remove", () => Host.Clipboard.Remove(entry), 10)), new Thickness(2, 3, 6, 3)));
        }
    }
}

/// <summary>The volume of each app playing through the default output.</summary>
internal sealed class VolumeTool : IslandView
{
    private readonly StackPanel _apps = new();
    private readonly TextBlock _device = Ui.Text("", "Caption");
    private int _ticks;

    public VolumeTool()
    {
        var root = new DockPanel();
        DockPanel.SetDock(_device, Dock.Top);
        _device.Margin = new Thickness(0, 0, 0, 8);
        root.Children.Add(_device);
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _apps, Focusable = false });
        Content = root;
    }

    public override void Shown()
    {
        _ticks = 0;
        Draw(Host.Volumes.Refresh());
    }

    public override void Refresh()
    {
        // Pick up apps that start or stop playing, but never while a slider is being dragged.
        if (++_ticks % 3 == 0 && Mouse.LeftButton == MouseButtonState.Released && !_apps.IsKeyboardFocusWithin) Draw(Host.Volumes.Refresh());
    }

    internal void Draw(List<AppVolume> volumes)
    {
        _apps.Children.Clear();
        _device.Text = volumes.Count == 0 ? "No playback device is available." : Host.Volumes.DeviceName;
        foreach (var app in volumes)
        {
            float level;
            bool muted;
            try { (level, muted) = (app.Volume, app.Muted); }
            catch (System.Runtime.InteropServices.COMException) { continue; } // The app closed since the list was read.

            var name = Ui.Text(app.Name);
            name.Width = 150;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var percent = Ui.Text($"{level * 100:0}%", "Caption");
            percent.Width = 38;
            percent.TextAlignment = TextAlignment.Right;
            var slider = new Slider { Maximum = 1, Value = level, SmallChange = 0.02, LargeChange = 0.1, Margin = new Thickness(8, 0, 8, 0) };
            AutomationProperties.SetName(slider, app.Name + " volume");
            slider.ValueChanged += (_, e) =>
            {
                try { app.Volume = (float)e.NewValue; }
                catch (System.Runtime.InteropServices.COMException) { return; }
                percent.Text = $"{e.NewValue * 100:0}%";
            };
            Button mute = null!;
            mute = Ui.IconButton(muted ? Glyphs.Mute : Glyphs.Volume, muted ? "Unmute " + app.Name : "Mute " + app.Name, () =>
            {
                try { app.Muted = !app.Muted; }
                catch (System.Runtime.InteropServices.COMException) { }
                Draw(Host.Volumes.Refresh());
            });
            var row = Ui.Row(slider, percent, mute);
            DockPanel.SetDock(name, Dock.Left);
            row.Children.Insert(0, name);
            _apps.Children.Add(Ui.Card(row));
        }
        if (volumes.Count == 1) _apps.Children.Add(Ui.Text("Apps appear here while they play sound.", "Caption"));
    }
}

internal sealed class ClocksTool : IslandView
{
    private readonly StackPanel _rows = new();
    private readonly WrapPanel _add = new() { Margin = new Thickness(0, 6, 0, 0) };
    private string _drawn = "";

    public ClocksTool()
    {
        var page = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        page.Children.Add(_rows);
        page.Children.Add(Ui.Text("Add a city", "Caption"));
        page.Children.Add(_add);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page, Focusable = false };
    }

    public override void Shown()
    {
        _drawn = "";
        Refresh();
    }

    private static string? Home => TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana) ? iana
        : TimeZoneInfo.Local.HasIanaId ? TimeZoneInfo.Local.Id : null;

    public override void Refresh()
    {
        var now = DateTimeOffset.Now;
        var zones = WorldClock.Zones(Host.Settings.WorldZones, Home);
        var rows = WorldClock.Rows(zones, now, Host.Settings.TwentyFourHour);
        var key = string.Join('\n', rows.Select(r => r.Summary));
        if (key == _drawn) return; // Times only change once a minute.
        _drawn = key;

        _rows.Children.Clear();
        _add.Children.Clear();
        var local = now.ToString(Host.Settings.TwentyFourHour ? "HH:mm" : "h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        _rows.Children.Add(Ui.Card(Ui.Row(Ui.Text("Here"), Ui.Text(local, "Heading", 15)), new Thickness(12, 7, 12, 7)));
        foreach (var row in rows)
        {
            var words = new StackPanel();
            words.Children.Add(Ui.Text(row.City));
            words.Children.Add(Ui.Text($"{row.Date} · {row.Utc}", "Caption", 11));
            _rows.Children.Add(Ui.Card(Ui.Row(words, Ui.Text(row.Time, "Heading", 15),
                Ui.IconButton(Glyphs.Copy, $"Copy {row.City} time", () => Host.ClipboardWatcher.Copy(row.Summary), 12),
                Ui.IconButton(Glyphs.Close, "Remove " + row.City, () => Save(zones.Where(z => z != row.Id)), 10)), new Thickness(12, 5, 6, 5)));
        }
        if (zones.Count >= WorldClock.MaxZones) return;
        foreach (var id in WorldClock.Suggestions.Where(s => s != Home && !zones.Contains(s, StringComparer.OrdinalIgnoreCase)))
        {
            var chip = Ui.Button(WorldClock.City(id), () => Save(zones.Append(id)));
            chip.Margin = new Thickness(0, 0, 6, 6);
            _add.Children.Add(chip);
        }
    }

    private void Save(IEnumerable<string> zones)
    {
        Host.Settings.WorldZones = string.Join('|', zones);
        Host.Save();
        _drawn = "";
        Refresh();
    }
}
