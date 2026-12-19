using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Orbit.Core;
using Orbit.Core.Timers;

namespace Orbit.Windows.Views;

/// <summary>Focus and Break timers, with presets and a one-minute slider.</summary>
public sealed class FocusView : IslandView
{
    private readonly TextBlock _time = Ui.Text("", size: 38);
    private readonly TextBlock _kindIcon = Ui.Icon("", 14, accent: true);
    private readonly TextBlock _kind = Ui.Text("");
    private readonly TextBlock _today = Ui.Text("", "Caption");
    private readonly Slider _length = new() { Minimum = 1, SmallChange = 1, LargeChange = 5, Margin = new Thickness(8, 0, 8, 0) };
    private readonly TextBlock _minutes = Ui.Text("", "Caption");
    private readonly UniformGrid _presets = new() { Rows = 1, Margin = new Thickness(-3, 6, -3, 0) };
    private readonly StackPanel _setup = new();
    private readonly StackPanel _active = new();
    private readonly ProgressBar _progress = new() { Style = Ui.Style("Meter"), Maximum = 1 };
    private readonly OrbitSwitch _auto;
    private readonly Button _action, _switch, _reset;
    private IntervalKind? _presetsFor;
    private bool _updating;

    public FocusView()
    {
        _time.FontWeight = FontWeights.Medium;
        _kind.FontWeight = FontWeights.SemiBold;
        _kind.Margin = new Thickness(6, 0, 0, 0);
        _kind.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var kind = new StackPanel { Orientation = Orientation.Horizontal };
        kind.Children.Add(_kindIcon);
        kind.Children.Add(_kind);
        var side = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        side.Children.Add(kind);
        side.Children.Add(_today);
        var top = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        top.Children.Add(_time);
        top.Children.Add(side);

        var less = Ui.IconButton(Glyphs.Remove, "One minute less", () => SetMinutes(Host.Timer.IntervalMinutes - 1), 12);
        var more = Ui.IconButton(Glyphs.Add, "One minute more", () => SetMinutes(Host.Timer.IntervalMinutes + 1), 12);
        _minutes.Width = 38;
        _minutes.TextAlignment = TextAlignment.Right;
        var slider = Ui.Row(_length, more, _minutes);
        DockPanel.SetDock(less, Dock.Left);
        slider.Children.Insert(0, less);
        AutomationProperties.SetName(_length, "Minutes");
        _length.ValueChanged += (_, _) => { if (!_updating) SetMinutes((int)Math.Round(_length.Value)); };
        _setup.Children.Add(slider);
        _setup.Children.Add(_presets);

        _progress.Margin = new Thickness(0, 8, 0, 10);
        var extend = Ui.Button($"+{IntervalTimer.ExtendMinutes} min", () => Host.Timer.Extend());
        extend.HorizontalAlignment = HorizontalAlignment.Center;
        _active.Children.Add(_progress);
        _active.Children.Add(extend);
        var middle = new Grid { Height = 64, Margin = new Thickness(0, 4, 0, 0) };
        middle.Children.Add(_setup);
        middle.Children.Add(_active);

        _action = Ui.Button("", () => Host.Timer.Toggle(), selected: true);
        _reset = Ui.Button("Reset", () => Host.Timer.Reset());
        _switch = Ui.Button("", () =>
            Host.Timer.Switch(Host.Timer.Kind == IntervalKind.Focus ? IntervalKind.Break : IntervalKind.Focus));
        var actions = new UniformGrid { Rows = 1, Margin = new Thickness(60, 8, 60, 6) };
        foreach (var button in new[] { _action, _reset, _switch })
        {
            button.Margin = new Thickness(3, 0, 3, 0);
            actions.Children.Add(button);
        }

        _auto = new OrbitSwitch("Start the next timer automatically", on =>
        {
            Host.Timer.AutoCycle = on;
            Host.SaveTimerPreferences();
        });
        var root = new StackPanel();
        root.Children.Add(top);
        root.Children.Add(middle);
        root.Children.Add(actions);
        root.Children.Add(_auto);
        Content = root;
    }

    private static void SetMinutes(int minutes)
    {
        if (Host.Timer.SetMinutes(minutes)) Host.SaveTimerPreferences();
    }

    public override void Refresh()
    {
        var timer = Host.Timer;
        var onBreak = timer.Kind == IntervalKind.Break;
        _time.Text = TimeText.Countdown(timer.SecondsLeft);
        _kindIcon.Text = onBreak ? Glyphs.Coffee : Glyphs.Focus;
        _kind.Text = onBreak ? "Break" : "Focus";
        var done = timer.CompletedToday();
        _today.Text = done switch { 0 => "No focus sessions yet today", 1 => "1 focus session today", _ => $"{done} focus sessions today" };

        _setup.Visibility = timer.Idle ? Visibility.Visible : Visibility.Collapsed;
        _active.Visibility = timer.Idle ? Visibility.Collapsed : Visibility.Visible;
        _progress.Value = timer.Remaining;
        _action.Content = timer.Idle ? onBreak ? "Start break" : "Start focus" : timer.ActionLabel;
        _reset.IsEnabled = !timer.Idle;
        _switch.Content = onBreak ? "Focus" : "Break";
        _switch.IsEnabled = timer.Idle;
        _switch.ToolTip = timer.Idle ? null : "Reset or finish this timer first";
        _auto.Show(timer.AutoCycle);

        if (_presetsFor != timer.Kind)
        {
            _presetsFor = timer.Kind;
            _presets.Children.Clear();
            foreach (var minutes in onBreak ? IntervalTimer.BreakPresets : IntervalTimer.FocusPresets)
            {
                var chip = Ui.Button($"{minutes}m", () => SetMinutes(minutes));
                chip.DataContext = minutes;
                chip.Margin = new Thickness(3, 0, 3, 0);
                _presets.Children.Add(chip);
            }
        }
        foreach (Button chip in _presets.Children) Ui.Select(chip, (int)chip.DataContext == timer.IntervalMinutes);
        _updating = true;
        _length.Maximum = onBreak ? IntervalTimer.MaxBreakMinutes : IntervalTimer.MaxFocusMinutes;
        _length.Value = timer.IntervalMinutes;
        _updating = false;
        _minutes.Text = $"{timer.IntervalMinutes}m";
    }
}
