using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Orbit.Core;
using Orbit.Core.Motion;
using Orbit.Windows.Platform;

namespace Orbit.Windows;

/// <summary>
/// Draws the island's movement. The window takes its final size at once and the outline moves inside it, so the layout runs
/// once per change. Frames are only asked for while something is moving.
/// </summary>
public partial class IslandWindow
{
    private const double PageTravel = 12;

    private readonly IslandMotion _motion = new();
    private readonly RectangleGeometry _clip = new();
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Size _pillSize = new(190, PillHeight);
    private TimeSpan _frame = TimeSpan.MinValue;
    private ScreenArea _glideFrom;
    private double _glided = 1;
    private double _heightFrom;
    private double _height;
    private double _pageStep;
    private bool _drawing;
    private bool _pictureFailed;

    private void StartMotion()
    {
        _motion.Dock.Jump(_docked ? 1 : 0);
        Pill.SizeChanged += (_, e) => { if (e.NewSize.Width > 0) _pillSize = e.NewSize; };
        _settle.Tick += (_, _) => FinishMotion();
    }

    private void StopMotion()
    {
        _settle.Stop();
        CompositionTarget.Rendering -= OnFrame;
        _drawing = false;
    }

    /// <summary>Call after changing the motion. Draws it now and, if it has further to go, on each frame until it's done.</summary>
    private void Animate()
    {
        DrawMotion();
        if (!_motion.Running) { StopMotion(); return; }
        // Windows may stop sending frames, for example when the display turns off. Never leave a half-closed panel behind.
        _settle.Stop();
        _settle.Start();
        if (_drawing) return;
        _drawing = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _frame) return; // WPF can raise this more than once for one frame.
        _frame = now;
        if (!_motion.Advance(now)) StopMotion();
        DrawMotion();
    }

    private void FinishMotion()
    {
        _settle.Stop();
        if (!_motion.Running && !_drawing) return;
        _motion.Finish();
        StopMotion();
        DrawMotion();
        UpdateLayout();
    }

    private void BeginOpening()
    {
        _motion.Animated = Motion.Enabled;
        _motion.Open();
        Panel.IsHitTestVisible = true;
        Panel.Opacity = _motion.Panel.Value;
        Panel.Visibility = Visibility.Visible;
        Pill.IsHitTestVisible = false;
    }

    /// <summary>Lays out the new page before its first frame, so time spent on that isn't taken from the movement.</summary>
    private void FinishLayout()
    {
        UpdateLayout();
        Animate();
    }

    private void BeginClosing()
    {
        _motion.Animated = Motion.Enabled;
        _motion.Close();
        // Clicks over the pill reach it straight away, so a second click reopens the panel.
        Panel.IsHitTestVisible = false;
        Pill.IsHitTestVisible = true;
        Animate();
    }

    private void ChangePage(IslandView view, bool forwards, bool tabs = true)
    {
        var strip = tabs ? Visibility.Visible : Visibility.Collapsed;
        var sameStrip = TabStrip.Visibility == strip;
        // While the panel is still opening from nothing there is no last page to see.
        if (!Motion.Enabled || !_motion.IsOpen || _motion.Panel.Value == 0 || Page.Content is not IslandView last)
        {
            LeavingPage.Content = null;
            TabStrip.Visibility = strip;
            Page.Content = view;
            return;
        }
        // Keep the window tall enough for both pages until the outline has settled, unless that would move the panel itself.
        var anchored = !_opensUp && IsAnchored();
        _heightFrom = _height;
        if (anchored) Root.MinHeight = _height;
        var width = Page.ActualWidth;
        Page.Content = null;
        LeavingPage.Content = null;
        LeavingPage.Width = width;
        TabStrip.Visibility = strip;
        if (sameStrip) LeavingPage.Content = last; // Showing or hiding the tabs moves this space, so the last page can't fade in place.
        Page.Content = view;
        _pageStep = forwards ? PageTravel : -PageTravel;
        _motion.Animated = true;
        _motion.ChangePage(anchored);
        FinishLayout();
    }

    /// <summary>The top edge is where the pill was, not pushed up to fit the display.</summary>
    private bool IsAnchored() =>
        _docked || (PresentationSource.FromVisual(this) is HwndSource source && _anchor is { } a && NativeMethods.Bounds(source.Handle).Top == a.Y);

    private void DrawMotion()
    {
        if (!_motion.Mounted) Panel.Visibility = Visibility.Collapsed;
        Pill.Visibility = _motion.IsOpen && _motion.Pill.Value == 0 ? Visibility.Collapsed : Visibility.Visible;
        Panel.Opacity = _motion.Panel.Value;
        Pill.Opacity = _motion.Pill.Value;

        Page.Opacity = _motion.Page.Value;
        PageOffset.X = _pageStep * (1 - _motion.Page.Value);
        LeavingPage.Opacity = _motion.Leaving.Value;
        LeavingOffset.X = -_pageStep * _motion.Page.Value;
        if (!_motion.Leaving.Running && LeavingPage.Content is not null) LeavingPage.Content = null;
        if (!_motion.Height.Running || !_motion.Mounted) Root.MinHeight = 0;

        DrawSurface();
        if (_glided != _motion.Glide.Value)
        {
            _glided = _motion.Glide.Value;
            Place();
        }
    }

    private void OnRootResized(object sender, SizeChangedEventArgs e) => DrawSurface();

    private void DrawSurface()
    {
        var dock = _motion.Dock.Value;
        IslandShape shape;
        if (_motion.Mounted)
        {
            _height = Panel.ActualHeight;
            if (_motion.Height.Running) _height = IslandShape.Mix(_heightFrom, _height, _motion.Height.Value);
            var (left, top) = PillPlace();
            (PillOffset.X, PillOffset.Y) = (left - (Root.ActualWidth - _pillSize.Width) / 2, top);
            shape = IslandShape.Between(
                IslandShape.Pill(left, top, _pillSize.Width, _pillSize.Height, dock),
                IslandShape.Panel(Panel.ActualWidth, _height, dock), _motion.Shape.Value);
        }
        else
        {
            (PillOffset.X, PillOffset.Y) = (0, 0);
            shape = IslandShape.Pill(0, 0, _pillSize.Width, _pillSize.Height, dock);
        }

        Canvas.SetLeft(Surface, shape.Left);
        Canvas.SetTop(Surface, shape.Top);
        Surface.Width = shape.Width;
        Surface.Height = shape.Height;
        Surface.CornerRadius = new CornerRadius(shape.TopRadius, shape.TopRadius, shape.BottomRadius, shape.BottomRadius);
        DrawGlass(shape);

        if (_motion.Shape.Running || _motion.Height.Running)
        {
            // Square top corners go above the window, where they can't be seen.
            var above = Math.Max(0, shape.BottomRadius - shape.TopRadius);
            _clip.Rect = new Rect(shape.Left, shape.Top - above, shape.Width, shape.Height + above);
            _clip.RadiusX = _clip.RadiusY = shape.BottomRadius;
            Panel.Clip ??= _clip;
        }
        else if (Panel.Clip is not null) Panel.Clip = null;
    }

    /// <summary>Where the pill is inside the open panel's window. Near the edge of a display it isn't in the middle.</summary>
    private (double Left, double Top) PillPlace()
    {
        var window = Resting(Pixels(Root.ActualWidth), Pixels(Root.ActualHeight), _opensUp);
        var pill = Resting(Pixels(_pillSize.Width), Pixels(_pillSize.Height), false);
        return ((pill.Left - window.Left) / Scale, (pill.Top - window.Top) / Scale);
    }

    private void ShowPillHover(bool on)
    {
        var time = IslandMotion.HoverTime.TotalMilliseconds;
        Motion.Run(Pill, PillHalo, OpacityProperty, on ? 1 : 0, time);
        var size = on && Motion.Enabled ? 1.12 : 1;
        foreach (var scale in new[] { PillMarkScale, PillIconScale })
        {
            Motion.Run(Pill, scale, ScaleTransform.ScaleXProperty, size, time);
            Motion.Run(Pill, scale, ScaleTransform.ScaleYProperty, size, time);
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!IsExpanded && _motion.Mounted) e.Handled = true; // The closing panel still has the keyboard.
    }

    private IntPtr OnWindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == NativeMethods.WM_WINDOWPOSCHANGING)
        {
            // WPF resizes the window, then draws it, then lets it be moved. Do all three at once when its corner moves.
            var position = Marshal.PtrToStructure<NativeMethods.WindowPos>(lParam);
            if ((position.Flags & (NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE)) == NativeMethods.SWP_NOMOVE)
            {
                (position.Left, position.Top) = Placement(position.Width, position.Height);
                var now = NativeMethods.Bounds(window);
                if (IsVisible && (position.Left, position.Top) != (now.Left, now.Top) && (position.Width, position.Height) != (now.Right - now.Left, now.Bottom - now.Top))
                {
                    try { LayeredWindow.Show(window, Root, position.Left, position.Top, position.Width, position.Height, Scale); }
                    catch (Exception e)
                    {
                        // This only hides a flicker, so the window must still move without it.
                        if (!_pictureFailed) ErrorLog.Write(e);
                        _pictureFailed = true;
                    }
                    MoveGlass(window); // If that worked, Windows sees nothing left to change and won't say the window moved.
                }
                position.Flags &= ~NativeMethods.SWP_NOMOVE;
                Marshal.StructureToPtr(position, lParam, false);
            }
        }
        else if (message == NativeMethods.WM_WINDOWPOSCHANGED) MoveGlass(window);
        return IntPtr.Zero;
    }
}
