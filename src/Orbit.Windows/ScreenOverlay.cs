using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Orbit.Core;
using Orbit.Core.Screen;
using Orbit.Windows.Platform;

namespace Orbit.Windows;

internal enum PickEnd
{
    Picked,
    /// <summary>The user changed their mind.</summary>
    Cancelled,
    /// <summary>Windows, another app or a long wait got in the way.</summary>
    Interrupted,
}

/// <summary>
/// Covers each display with a still picture of itself while the user picks something. Being on top of everything, it must
/// never outstay its welcome, so there's one way out, <see cref="End"/>, and anything unexpected takes it.
/// </summary>
internal sealed class ScreenOverlay
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(2), TimeToFront = TimeSpan.FromSeconds(1);

    private readonly ScreenPick _pick;
    private readonly IReadOnlyList<DisplayPicture> _displays;
    private readonly bool _live;
    private readonly TimeSpan _idleLimit;
    private readonly List<Cover> _covers = [];
    private readonly TaskCompletionSource<PickEnd> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private long _started, _used;
    private bool _wasInFront, _ended;

    /// <param name="live">False in tests, which don't take the keyboard, move the pointer or need to stay in front.</param>
    public ScreenOverlay(ScreenPick pick, IReadOnlyList<DisplayPicture> displays, bool live = true, TimeSpan? idleLimit = null)
    {
        (_pick, _displays, _live, _idleLimit) = (pick, displays, live, idleLimit ?? IdleLimit);
        _watch.Tick += (_, _) => Watch();
    }

    internal IReadOnlyList<Window> Covers => _covers;

    public Task<PickEnd> RunAsync()
    {
        _started = _used = Environment.TickCount64;
        SystemEvents.SessionSwitch += OnSession;
        SystemEvents.DisplaySettingsChanged += OnDisplays;
        SystemEvents.PowerModeChanged += OnPower;
        _dispatcher.UnhandledException += OnFault;
        try
        {
            _watch.Start(); // First, so it's already looking out for trouble.
            foreach (var display in _displays) _covers.Add(new Cover(this, display));
            foreach (var cover in _covers) cover.Appear();
            Draw();
            if (_live)
            {
                var first = _covers.Find(c => c.Display.Bounds.Contains(_pick.Pointer.X, _pick.Pointer.Y)) ?? _covers[0];
                first.Activate();
                NativeMethods.SetForegroundWindow(first.Handle);
                first.Focus();
            }
        }
        catch
        {
            End(PickEnd.Interrupted);
            throw;
        }
        return _end.Task;
    }

    public void End(PickEnd end)
    {
        if (_ended) return;
        _ended = true;
        _watch.Stop();
        SystemEvents.SessionSwitch -= OnSession;
        SystemEvents.DisplaySettingsChanged -= OnDisplays;
        SystemEvents.PowerModeChanged -= OnPower;
        _dispatcher.UnhandledException -= OnFault;
        foreach (var cover in _covers.ToList()) // Each leaves the list as it closes.
        {
            try { cover.Vanish(); }
            catch (Exception e) { ErrorLog.Write(e); }
        }
        _end.TrySetResult(end);
    }

    private void Watch()
    {
        var now = Environment.TickCount64;
        if (now - _used > _idleLimit.TotalMilliseconds) { End(PickEnd.Interrupted); return; }
        if (!_live) return;
        // Windows' own notice can come before the picker is listening for it.
        if (!ScreenReader.Displays().SequenceEqual(_displays.Select(d => d.Bounds))) { End(PickEnd.Interrupted); return; }
        // Without the keyboard, Esc wouldn't work. So if another window has it, get out of the way.
        var front = NativeMethods.GetForegroundWindow();
        if (_covers.Exists(c => c.Handle == front)) _wasInFront = true;
        else if (_wasInFront || now - _started > TimeToFront.TotalMilliseconds) End(PickEnd.Interrupted);
    }

    // Windows raises these on other threads.
    private void OnSession(object sender, SessionSwitchEventArgs e) => _dispatcher.InvokeAsync(() => End(PickEnd.Interrupted), DispatcherPriority.Send);
    private void OnDisplays(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() => End(PickEnd.Interrupted), DispatcherPriority.Send);
    private void OnPower(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) _dispatcher.InvokeAsync(() => End(PickEnd.Interrupted), DispatcherPriority.Send);
    }

    private void OnFault(object sender, DispatcherUnhandledExceptionEventArgs e) => End(PickEnd.Interrupted);

    internal void Move(int x, int y)
    {
        if ((x, y) == _pick.Pointer) return; // Windows also sends these when nothing moved.
        _used = Environment.TickCount64;
        _pick.MoveTo(x, y);
        Draw();
    }

    internal void Press(int x, int y)
    {
        Move(x, y);
        _pick.Press();
        Draw();
    }

    internal void Release(int x, int y)
    {
        Move(x, y);
        if (_pick.Release()) End(PickEnd.Picked); else Draw();
    }

    internal void DropDrag()
    {
        _pick.DropDrag();
        Draw();
    }

    /// <returns>False for keys that mean nothing here.</returns>
    internal bool Use(Key key, ModifierKeys modifiers)
    {
        _used = Environment.TickCount64;
        var step = modifiers.HasFlag(ModifierKeys.Control) ? 100 : modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (key)
        {
            case Key.Escape: End(PickEnd.Cancelled); return true;
            case Key.Left: Nudge(-step, 0); break;
            case Key.Right: Nudge(step, 0); break;
            case Key.Up: Nudge(0, -step); break;
            case Key.Down: Nudge(0, step); break;
            case Key.Enter when _pick.Confirm(): End(PickEnd.Picked); return true;
            case Key.Enter: break;
            case Key.Space when _pick.CanSwitch: _pick.Switch(); break;
            default: return false;
        }
        Draw();
        foreach (var cover in _covers) cover.Announce(Describe());
        return true;
    }

    private void Nudge(int x, int y)
    {
        _pick.MoveTo(_pick.Pointer.X + x, _pick.Pointer.Y + y);
        if (_live) SetCursorPos(_pick.Pointer.X, _pick.Pointer.Y);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);

    private void Draw()
    {
        if (_ended) return;
        foreach (var cover in _covers) cover.Draw();
    }

    private string Describe() => _pick.Kind == PickKind.Colour ? ScreenReader.Pixel(_pick.Pointer.X, _pick.Pointer.Y, _displays).Hex
        : _pick.Selection is { } area ? $"{area.Width} × {area.Height}" : Hint;

    private string Hint => _pick.Kind switch
    {
        PickKind.Area => _pick.CanSwitch ? "Drag over an area. Space picks a window. Esc cancels." : "Drag over an area. Esc cancels.",
        PickKind.Window => _pick.CanSwitch ? "Click a window. Space picks an area. Esc cancels." : "Click a window. Esc cancels.",
        PickKind.Display => "Click a display. Esc cancels.",
        _ => "Click a colour. Arrow keys move one pixel. Esc cancels.",
    };

    /// <summary>The window over one display.</summary>
    private sealed class Cover : Window
    {
        private readonly ScreenOverlay _owner;
        private readonly Marks _marks;

        public Cover(ScreenOverlay owner, DisplayPicture display)
        {
            (_owner, Display) = (owner, display);
            _marks = new Marks(owner, display);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowInTaskbar = ShowActivated = false;
            Topmost = owner._live;
            Background = Brushes.Black;
            Cursor = Cursors.Cross;
            Focusable = true;
            FocusVisualStyle = null;
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            Title = "Orbit. " + owner.Hint;
            InputMethod.SetIsInputMethodEnabled(this, false); // So Esc and Enter always arrive as themselves.
            var picture = new Image { Source = display.Picture, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
            var layers = new Grid();
            layers.Children.Add(picture);
            layers.Children.Add(_marks);
            Content = layers;
        }

        public DisplayPicture Display { get; }
        public IntPtr Handle { get; private set; }

        public void Appear()
        {
            Handle = new WindowInteropHelper(this).EnsureHandle();
            var style = NativeMethods.GetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE).ToInt64();
            NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE, new IntPtr(style | (long)NativeMethods.WS_EX_TOOLWINDOW)); // Not in Alt+Tab.
            Fit();
            Show();
            Fit();
        }

        /// <summary>WPF changes the size itself when a window reaches a display with other scaling, so this checks and tries again.</summary>
        private void Fit()
        {
            var want = Display.Bounds;
            const uint noZOrder = 0x4, noActivate = 0x10;
            for (var attempt = 0; attempt < 3 && NativeMethods.Bounds(Handle) != want; attempt++)
                NativeMethods.SetWindowPos(Handle, IntPtr.Zero, want.Left, want.Top, want.Width, want.Height, noZOrder | noActivate);
        }

        /// <summary>Lets go of the picture too, which is most of the memory.</summary>
        public void Vanish()
        {
            Content = null;
            Close();
        }

        public void Draw() => _marks.InvalidateVisual();
        public void Announce(string text) => _marks.Announce(text);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var at = NativeMethods.Cursor();
            _owner.Move(at.X, at.Y);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            var at = NativeMethods.MessagePoint(); // A quick flick has already moved the pointer on.
            _owner.Press(at.X, at.Y);
            CaptureMouse();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            var at = NativeMethods.MessagePoint();
            _owner.Release(at.X, at.Y);
            ReleaseMouseCapture();
        }

        // On release, so that letting go doesn't open a menu in the app underneath.
        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonUp(e);
            _owner.End(PickEnd.Cancelled);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (Mouse.LeftButton == MouseButtonState.Pressed) _owner.DropDrag();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            e.Handled = _owner.Use(e.Key, Keyboard.Modifiers);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _owner._covers.Remove(this);
            _owner.End(PickEnd.Interrupted); // Alt+F4, or Orbit is quitting. Does nothing after an ordinary end.
        }
    }

    /// <summary>What's drawn over the picture: the selection, a hint and the magnifier.</summary>
    private sealed class Marks(ScreenOverlay owner, DisplayPicture display) : FrameworkElement
    {
        private const int Cells = 11;
        private const double CellSize = 12, Gap = 18;
        private static readonly Brush Dim = Frozen(Color.FromArgb(0x73, 0, 0, 0)), Plate = Frozen(Color.FromArgb(0xF2, 6, 6, 6));
        private static readonly Pen Light = Line(Brushes.White, 1), Dark = Line(Brushes.Black, 3), Grid = Line(Frozen(Color.FromArgb(0x40, 0, 0, 0)), 0.5);

        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

        public void Announce(string text)
        {
            AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Assertive);
            AutomationProperties.SetName(this, text);
            if (display.Bounds.Contains(owner._pick.Pointer.X, owner._pick.Pointer.Y) && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        protected override void OnRender(DrawingContext draw)
        {
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            var all = new Rect(0, 0, ActualWidth, ActualHeight);
            var pick = owner._pick;
            var here = display.Bounds.Contains(pick.Pointer.X, pick.Pointer.Y);
            var at = Place(new(pick.Pointer.X, pick.Pointer.Y, pick.Pointer.X + 1, pick.Pointer.Y + 1));
            if (pick.Kind != PickKind.Colour)
            {
                var chosen = pick.Selection is { } area && display.Bounds.Overlap(area) is { } part ? Place(part) : (Rect?)null;
                Geometry shade = new RectangleGeometry(all);
                if (chosen is { } hole) shade = new CombinedGeometry(GeometryCombineMode.Exclude, shade, new RectangleGeometry(hole));
                draw.DrawGeometry(Dim, null, shade);
                if (chosen is { } edge)
                {
                    // Black and white together show up on anything.
                    draw.DrawRectangle(null, Dark, edge);
                    draw.DrawRectangle(null, Light, edge);
                    if (here) Label(draw, owner.Describe(), new Point(edge.Right, edge.Bottom + 8), all);
                }
            }
            else if (here) Magnify(draw, at, all);

            if (pick.Dragging) return;
            var hint = Words(owner.Hint, 14);
            var y = at.Top < 120 && here ? all.Bottom - 90 : 40;
            Label(draw, hint, new Point(all.Width / 2 + hint.Width / 2 + 14, y), all);
        }

        /// <summary>From physical pixels to this window's units. It goes by the real size, so odd scaling can't shift it.</summary>
        private Rect Place(ScreenArea area)
        {
            var (x, y) = (ActualWidth / display.Bounds.Width, ActualHeight / display.Bounds.Height);
            return new((area.Left - display.Bounds.Left) * x, (area.Top - display.Bounds.Top) * y, area.Width * x, area.Height * y);
        }

        private void Magnify(DrawingContext draw, Rect at, Rect all)
        {
            const double size = Cells * CellSize, footer = 34;
            var (x, y) = (at.Right + Gap, at.Bottom + Gap);
            if (x + size + 8 > all.Right) x = at.Left - Gap - size;
            if (y + size + footer + 8 > all.Bottom) y = at.Top - Gap - size - footer;
            (x, y) = (Math.Max(4, x), Math.Max(4, y));

            draw.DrawRoundedRectangle(Plate, Light, new Rect(x - 4, y - 4, size + 8, size + footer + 8), 8, 8);
            var pointer = owner._pick.Pointer;
            var view = new ScreenArea(pointer.X - Cells / 2, pointer.Y - Cells / 2, pointer.X + Cells / 2 + 1, pointer.Y + Cells / 2 + 1);
            var middle = default(Rgb);
            foreach (var part in ScreenCrop.Parts(view, [display.Bounds]))
            {
                var pixels = new byte[4 * part.Source.Width * part.Source.Height];
                display.Picture.CopyPixels(new Int32Rect(part.Source.Left, part.Source.Top, part.Source.Width, part.Source.Height), pixels, 4 * part.Source.Width, 0);
                for (var i = 0; i < pixels.Length / 4; i++)
                {
                    var (column, row) = (part.Left + i % part.Source.Width, part.Top + i / part.Source.Width);
                    var colour = new Rgb(pixels[4 * i + 2], pixels[4 * i + 1], pixels[4 * i]);
                    if (column == Cells / 2 && row == Cells / 2) middle = colour;
                    draw.DrawRectangle(Fill(colour), Grid, new Rect(x + column * CellSize, y + row * CellSize, CellSize, CellSize));
                }
            }
            var centre = new Rect(x + Cells / 2 * CellSize, y + Cells / 2 * CellSize, CellSize, CellSize);
            draw.DrawRectangle(null, Dark, centre);
            draw.DrawRectangle(null, Light, centre);
            draw.DrawRoundedRectangle(Fill(middle), Light, new Rect(x + 6, y + size + 9, 18, 18), 4, 4);
            var words = Words(middle.Hex, 14);
            draw.DrawText(words, new Point(x + 34, y + size + 18 - words.Height / 2));
        }

        private static SolidColorBrush Fill(Rgb colour) => Frozen(Color.FromRgb(colour.R, colour.G, colour.B));

        private void Label(DrawingContext draw, string text, Point at, Rect all) => Label(draw, Words(text, 12), at, all);

        /// <summary>A plate of text whose top right corner is at a point, moved to stay on the display.</summary>
        private static void Label(DrawingContext draw, FormattedText words, Point at, Rect all)
        {
            var (width, height) = (words.Width + 28, words.Height + 12);
            var left = Math.Clamp(at.X - width, 4, Math.Max(4, all.Right - width - 4));
            var top = Math.Clamp(at.Y, 4, Math.Max(4, all.Bottom - height - 4));
            draw.DrawRoundedRectangle(Plate, Light, new Rect(left, top, width, height), height / 2, height / 2);
            draw.DrawText(words, new Point(left + 14, top + 6));
        }

        private FormattedText Words(string text, double size) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface((FontFamily)Application.Current.FindResource("UiFont"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            size, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        private static SolidColorBrush Frozen(Color colour)
        {
            var brush = new SolidColorBrush(colour);
            brush.Freeze();
            return brush;
        }

        private static Pen Line(Brush brush, double width)
        {
            var pen = new Pen(brush, width);
            pen.Freeze();
            return pen;
        }
    }
}
