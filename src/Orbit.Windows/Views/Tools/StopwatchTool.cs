using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Orbit.Core.Tools;

namespace Orbit.Windows.Views.Tools;

/// <summary>Counts by how long Windows has been on, so sleep counts and changes to the date and time don't.</summary>
internal static class UptimeClock
{
    private static readonly long Boot = ReadBoot();

    public static Moment Now() => new(Environment.TickCount64, DateTimeOffset.Now, Boot);

    /// <summary>Windows adds one to this each time it starts. Without it, a restarted Orbit goes by the date and time.</summary>
    private static long ReadBoot()
    {
        const string key = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters";
        try
        {
            if (Registry.GetValue(key, "BootId", null) is int id) return (uint)id;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or System.IO.IOException) { }
        return -Random.Shared.NextInt64(1, long.MaxValue);
    }
}

/// <summary>A stopwatch with laps. It keeps counting while Orbit is hidden or closed.</summary>
internal sealed class StopwatchTool : IslandView
{
    private readonly LapTimer _timer = new(UptimeClock.Now, Host.Settings.Stopwatch);
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly TextBlock _time = Ui.Text("", size: 38);
    private readonly Button _action, _lap, _reset, _undo;
    private readonly TextBlock _status = ToolUi.Status();
    private readonly StackPanel _laps = new();
    private LapTimerState? _cleared;
    private bool _shown;

    public StopwatchTool()
    {
        _tick.Tick += (_, _) => ShowTime();
        _time.FontWeight = FontWeights.Medium;
        _time.HorizontalAlignment = HorizontalAlignment.Center;
        System.Windows.Documents.Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);

        _action = Ui.Button("Start", () => Do(() => _timer.Toggle(), _timer.Running ? "Stopped at {0}." : "Started."), selected: true);
        _lap = Ui.Button("Lap", Lap);
        _reset = Ui.Button("Reset", Reset);
        _undo = Ui.Button("Undo", Undo, "Link");
        var actions = new UniformGrid { Rows = 1, Margin = new Thickness(60, 6, 60, 0) };
        foreach (var button in new[] { _action, _lap, _reset })
        {
            button.Margin = new Thickness(3, 0, 3, 0);
            actions.Children.Add(button);
        }
        var status = Ui.Row(_status, _undo);
        status.MinHeight = 28;
        status.Margin = new Thickness(2, 6, 0, 0);

        var root = new DockPanel();
        foreach (var top in new UIElement[] { _time, actions, status })
        {
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
        }
        var list = ToolUi.Scroll(_laps);
        list.Focusable = true; // So the arrow keys can scroll it.
        AutomationProperties.SetName(list, "Laps");
        root.Children.Add(list);
        Content = root;
        KeyDown += OnKey;
        // After a restart of Windows it has just gone by the date and time. Save the new start, so the next opening doesn't again.
        if (_timer.Running && _timer.State?.Boot != Host.Settings.Stopwatch?.Boot)
        {
            Host.Settings.Stopwatch = _timer.State;
            Host.Save();
        }
        DrawLaps();
        Update();
        Tell(null);
    }

    public override void Shown()
    {
        _shown = true;
        Update();
    }

    public override void Hidden()
    {
        _shown = false;
        _tick.Stop();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.L && _lap.IsEnabled) Lap();
        else if (e.Key == Key.R && _reset.IsEnabled) Reset();
        else if (e.Key == Key.S) _action.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        else return;
        e.Handled = true;
    }

    private void Do(Action change, string message)
    {
        change();
        _cleared = null;
        Changed(string.Format(null, message, LapTimer.Text(_timer.Elapsed)));
    }

    private void Lap()
    {
        if (!_timer.Lap()) return;
        var last = _timer.Laps.Count - 1;
        _laps.Children.Insert(0, Row(last));
        Do(() => { }, $"Lap {last + 1}, {LapTimer.Text(_timer.LapTime(last))}." + (_timer.CanLap ? "" : $" That’s all {LapTimer.MaxLaps}."));
    }

    private void Reset()
    {
        var cleared = _timer.State;
        _timer.Reset();
        _cleared = cleared;
        DrawLaps();
        Changed("Reset.");
    }

    private void Undo()
    {
        if (_cleared is null) return;
        _timer.Restore(_cleared);
        _cleared = null;
        DrawLaps();
        Changed("Brought back, as if you hadn’t reset it.");
    }

    /// <summary>Saved at once, so closing Orbit in any way keeps it.</summary>
    private void Changed(string message)
    {
        Host.Settings.Stopwatch = _timer.State;
        Host.Save();
        Update();
        Tell(message);
    }

    private void Tell(string? message)
    {
        _undo.Visibility = _cleared is null ? Visibility.Collapsed : Visibility.Visible;
        ToolUi.Say(_status, message ?? "Keys: S starts and stops, L adds a lap, R resets. It keeps counting when Orbit is closed.");
    }

    private void Update()
    {
        ShowTime();
        _tick.IsEnabled = _shown && _timer.Running;
        _action.Content = _timer.Running ? "Stop" : _timer.Empty ? "Start" : "Resume";
        var focused = new[] { _lap, _reset, _undo }.FirstOrDefault(b => b.IsKeyboardFocused);
        _lap.IsEnabled = _timer.CanLap;
        _reset.IsEnabled = !_timer.Empty;
        // A button that has just turned off or gone can't keep the keyboard.
        if (focused is { IsEnabled: false } || focused is not null && focused == _undo && _cleared is null) _action.Focus();
    }

    private void ShowTime() => _time.Text = LapTimer.Text(_timer.Elapsed);

    private void DrawLaps()
    {
        _laps.Children.Clear();
        for (var i = _timer.Laps.Count - 1; i >= 0; i--) _laps.Children.Add(Row(i));
    }

    private Border Row(int index)
    {
        var name = Ui.Text($"Lap {index + 1}");
        var total = Ui.Text("Total " + LapTimer.Text(_timer.Laps[index]), "Caption");
        total.Width = 130;
        total.TextAlignment = TextAlignment.Right;
        var time = Ui.Text(LapTimer.Text(_timer.LapTime(index)));
        time.FontWeight = FontWeights.SemiBold;
        time.TextAlignment = TextAlignment.Right;
        return Ui.Card(Ui.Row(name, time, total), new Thickness(12, 6, 12, 6));
    }
}
