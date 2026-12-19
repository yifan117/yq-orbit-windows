using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Orbit.Core;
using Orbit.Core.Awake;

namespace Orbit.Windows.Views;

/// <summary>Stops the PC going to sleep on its own, for a set time or until stopped.</summary>
public sealed class AwakeView : IslandView
{
    private readonly TextBlock _summary = Ui.Text("", "Caption");
    private readonly Button _toggle;
    private readonly UniformGrid _presets = new() { Rows = 1, Margin = new Thickness(-3, 0, -3, 0) };
    private readonly StackPanel _custom = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _hours = Number("Hours"), _minutes = Number("Minutes");
    private readonly StackPanel _active = new();
    private readonly ProgressBar _progress = new() { Style = Ui.Style("Meter"), Maximum = 1 };
    private readonly TextBlock _left = Ui.Text("", size: 12), _ends = Ui.Text("", "Caption");
    private readonly OrbitSwitch _display;
    private DurationChoice _choice = DurationChoice.For(60);
    private bool _customising;

    public AwakeView()
    {
        var badge = new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 12, 0),
            Child = Ui.Icon(Glyphs.Awake, 21, accent: true),
        };
        badge.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Ui.Text("Keep awake", "Heading"));
        words.Children.Add(_summary);
        var label = new DockPanel();
        DockPanel.SetDock(badge, Dock.Left);
        label.Children.Add(badge);
        label.Children.Add(words);
        _toggle = Ui.Button("Start", Toggle, "Primary");
        _toggle.VerticalAlignment = VerticalAlignment.Center;
        var header = Ui.Row(label, _toggle);

        foreach (var (name, choice) in DurationChoice.Presets)
        {
            var chip = Ui.Button(name, () => { _choice = choice; Refresh(); });
            chip.DataContext = choice;
            chip.ToolTip = choice.Label;
            AutomationProperties.SetName(chip, choice.Label);
            _presets.Children.Add(chip);
        }
        _presets.Children.Add(Ui.Button("Custom", () =>
        {
            var total = _choice.Minutes ?? 60;
            _hours.Text = (total / 60).ToString(CultureInfo.InvariantCulture);
            _minutes.Text = (total % 60).ToString(CultureInfo.InvariantCulture);
            _customising = true;
            Refresh();
            _hours.Focus();
            _hours.SelectAll();
        }));
        foreach (Button chip in _presets.Children) { chip.Margin = new Thickness(3, 0, 3, 0); chip.Padding = new Thickness(4, 0, 4, 0); }

        foreach (var (box, unit) in new[] { (_hours, "hr"), (_minutes, "min") })
        {
            box.TextChanged += (_, _) => ReadCustom();
            _custom.Children.Add(box);
            var text = Ui.Text(unit, "Caption");
            text.Margin = new Thickness(6, 0, 14, 0);
            _custom.Children.Add(text);
        }
        _custom.Children.Add(Ui.Button("Presets", () =>
        {
            _customising = false;
            _choice = DurationChoice.For(60);
            Refresh();
        }));

        _left.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _active.Children.Add(_progress);
        var times = Ui.Row(_left, _ends);
        times.Margin = new Thickness(0, 6, 0, 0);
        _active.Children.Add(times);
        var middle = new Grid { Height = 34, Margin = new Thickness(0, 14, 0, 10) };
        middle.Children.Add(_presets);
        middle.Children.Add(_custom);
        middle.Children.Add(_active);

        _display = new OrbitSwitch("Keep display on", on =>
        {
            Host.Settings.KeepDisplayOn = on;
            Host.Awake.SetKeepDisplayOn(on);
            Host.Save();
            Refresh();
        });
        var root = new StackPanel();
        root.Children.Add(header);
        root.Children.Add(middle);
        root.Children.Add(_display);
        root.Children.Add(Ui.Text("Choosing Sleep, closing the lid or shutting down still works as usual.", "Caption"));
        Content = root;
    }

    private static TextBox Number(string name)
    {
        var box = new TextBox { Style = Ui.Style("Field"), Width = 52, MaxLength = 2, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetName(box, name);
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
        return box;
    }

    private void ReadCustom()
    {
        if (!_customising) return;
        static int Read(TextBox box) => int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        _choice = DurationChoice.For(Read(_hours) * 60 + Read(_minutes));
        Refresh();
    }

    private void Toggle()
    {
        if (Host.Awake.Session is not null) Host.Awake.Stop();
        else Host.Awake.Start(_choice, Host.Settings.KeepDisplayOn);
        Refresh();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _customising && Host.Awake.Session is null && _choice.Valid) { Toggle(); e.Handled = true; }
        base.OnKeyDown(e);
    }

    public override void Refresh()
    {
        var now = DateTimeOffset.Now;
        var session = Host.Awake.Session;
        _summary.Text = Host.Awake.Error ?? (session is not null
            ? session.KeepDisplayOn ? "PC and display awake" : "PC awake · display can sleep"
            : _choice.Minutes is null ? "Prevent idle sleep until you stop it"
            : _choice.Valid ? "Prevent idle sleep for " + _choice.Label : "Choose at least one minute");
        _toggle.Content = session is null ? "Start" : "Stop";
        _toggle.IsEnabled = session is not null || _choice.Valid;
        _presets.Visibility = session is null && !_customising ? Visibility.Visible : Visibility.Collapsed;
        _custom.Visibility = session is null && _customising ? Visibility.Visible : Visibility.Collapsed;
        _active.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        foreach (Button chip in _presets.Children) Ui.Select(chip, chip.DataContext is DurationChoice c && c == _choice);
        _display.Show(Host.Settings.KeepDisplayOn);
        if (session is null) return;

        if (session.Remaining(now) is { } left && session.Ends is { } end)
        {
            _progress.Visibility = Visibility.Visible;
            _progress.Value = Math.Clamp(left / Math.Max(1, (end - session.Started).TotalSeconds), 0, 1);
            _left.Text = TimeText.Countdown(left) + " remaining";
            var local = end.ToLocalTime();
            _ends.Text = "Ends " + local.ToString(local.Date == now.Date ? "t" : "ddd t", CultureInfo.CurrentCulture);
        }
        else
        {
            _progress.Visibility = Visibility.Collapsed;
            _left.Text = "Awake until you stop it or quit Orbit";
            _ends.Text = "";
        }
    }
}
