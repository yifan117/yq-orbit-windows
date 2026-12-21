using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Orbit.Core.Tools;

namespace Orbit.Windows.Views.Tools;

/// <summary>
/// Scrolls the note as a script. It only draws its own text: it never looks at the screen, and never brings Orbit forward,
/// so it can run while another app has the keyboard.
/// </summary>
internal sealed class PrompterTool : IslandView
{
    private const double LineHeight = 35, SpeedStep = 4;
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(30); // Every second frame at 60 Hz, as on the Mac.

    private readonly PrompterScroll _scroll = new(Host.Settings.PrompterSpeed);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TextBlock _script = new()
    {
        FontSize = 23, FontWeight = FontWeights.Medium, LineHeight = LineHeight, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly TranslateTransform _place = new();
    private readonly UserControl _stage;
    private readonly Button _read, _restart;
    private readonly Slider _speed = new()
    {
        Minimum = PrompterScroll.MinSpeed, Maximum = PrompterScroll.MaxSpeed, SmallChange = 1, LargeChange = SpeedStep, Margin = new Thickness(8, 0, 4, 0),
    };
    private readonly TextBlock _status = ToolUi.Status();
    private string _note = "";
    private TimeSpan _drawn;
    private readonly Func<bool> _animate;
    private bool _watching;

    /// <param name="animate">Whether to scroll rather than turn pages. Tests replace it.</param>
    public PrompterTool(Func<bool>? animate = null)
    {
        _animate = animate ?? (() => Motion.Enabled);
        _script.RenderTransform = _place;
        var canvas = new Canvas { ClipToBounds = true, Background = Brushes.Transparent };
        canvas.Children.Add(_script);
        canvas.SizeChanged += (_, _) => { _script.Width = canvas.ActualWidth; Measure(); };
        _script.SizeChanged += (_, _) => Measure();
        _stage = new UserControl { Content = canvas, Focusable = true, IsTabStop = true, FocusVisualStyle = Ui.Style("FocusRing") };
        AutomationProperties.SetName(_stage, "Script");
        AutomationProperties.SetHelpText(_stage, "Space reads or pauses. Up and Down move a line. Left and Right change the speed. Home goes back to the top.");
        _stage.KeyDown += OnKey;
        _stage.MouseDown += (_, _) => _stage.Focus();
        _stage.MouseWheel += (_, e) => { Move(-e.Delta / 120.0 * LineHeight); e.Handled = true; };

        _read = Ui.Button("Read", Toggle, selected: true);
        _restart = Ui.Button("Restart", Restart);
        _read.MinWidth = _restart.MinWidth = 92;
        _restart.Margin = new Thickness(6, 0, 14, 0);
        _speed.Value = _scroll.Speed;
        _speed.ValueChanged += (_, _) => _scroll.Speed = _speed.Value;
        AutomationProperties.SetName(_speed, "Speed");
        var controls = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var part in new FrameworkElement[] { _read, _restart, Ui.Text("Speed", "Caption"), _speed }) controls.Children.Add(part);
        _status.MinHeight = 18;
        _status.Margin = new Thickness(2, 6, 0, 0);

        var root = new DockPanel();
        var bottom = new StackPanel();
        bottom.Children.Add(controls);
        bottom.Children.Add(_status);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(_stage);
        KeyboardNavigation.SetTabIndex(_stage, 0); // Before the buttons, though it's laid out after them.
        KeyboardNavigation.SetTabIndex(bottom, 1);
        KeyboardNavigation.SetTabNavigation(bottom, KeyboardNavigationMode.Local);
        Content = root;
    }

    public override void Shown()
    {
        var note = SharedNote.File;
        if (note.Text != _note)
        {
            _note = note.Text;
            _scroll.MoveTo(0); // A changed script starts from the top, as on the Mac.
        }
        _script.Text = note.Unread ? "Orbit couldn’t open your note. Open Quick notes to try again."
            : string.IsNullOrWhiteSpace(_note) ? "Write your script in Quick notes." : _note;
        Update();
    }

    /// <summary>The place is kept for next time, but nothing moves while it can't be seen.</summary>
    public override void Hidden()
    {
        Pause();
        if (Host.Settings.PrompterSpeed == _scroll.Speed) return;
        Host.Settings.PrompterSpeed = _scroll.Speed;
        Host.Save();
    }

    private double Viewport => _stage.ActualHeight;

    private void Measure()
    {
        _scroll.Measure(_script.ActualHeight, Viewport);
        Update();
    }

    private void Toggle()
    {
        if (_scroll.Running) Pause(); else _scroll.Start(_clock.Elapsed);
        Update();
    }

    private void Pause()
    {
        if (!_scroll.Running) return;
        if (!_animate()) _scroll.MoveTo(_scroll.Shown(Viewport, LineHeight, animate: false)); // Stay on the page being read.
        _scroll.Pause();
        Update();
    }

    private void Restart() => Move(double.NegativeInfinity);

    private void Move(double by)
    {
        _scroll.MoveTo(_scroll.Offset + by);
        Update();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.Space: if (!e.IsRepeat) Toggle(); break;
            case Key.Up: Move(-LineHeight); break;
            case Key.Down: Move(LineHeight); break;
            case Key.PageUp: Move(LineHeight - Viewport); break;
            case Key.PageDown: Move(Viewport - LineHeight); break;
            case Key.Home: Restart(); break;
            case Key.End: Move(double.PositiveInfinity); break;
            case Key.Left: _speed.Value -= SpeedStep; break;
            case Key.Right: _speed.Value += SpeedStep; break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed;
        if (now - _drawn < Frame) return;
        _drawn = now;
        _scroll.Advance(now);
        if (_scroll.Running) Draw(); else Update();
    }

    private void Draw() => _place.Y = -_scroll.Shown(Viewport, LineHeight, _animate());

    private void Update()
    {
        Draw();
        if (_scroll.Running != _watching)
        {
            _watching = _scroll.Running;
            if (_watching) CompositionTarget.Rendering += OnFrame; else CompositionTarget.Rendering -= OnFrame;
        }
        _read.Content = _scroll.Running ? "Pause" : _scroll.Finished ? "Read again" : "Read";
        var scrolls = _scroll.Limit > 0;
        if (!scrolls && (_read.IsKeyboardFocused || _restart.IsKeyboardFocused)) _stage.Focus();
        _read.IsEnabled = _restart.IsEnabled = scrolls;
        ToolUi.Say(_status, _scroll.Finished ? "That’s the end of the script."
            : scrolls ? "Space reads or pauses. Up and Down move. Left and Right change the speed."
            : string.IsNullOrWhiteSpace(_note) ? "" : "The whole script fits, so it doesn’t need to scroll.");
    }
}
