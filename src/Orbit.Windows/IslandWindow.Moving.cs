using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Orbit.Core;
using Orbit.Core.Motion;
using Orbit.Windows.Platform;

namespace Orbit.Windows;

/// <summary>
/// Moving the island. Positions are physical pixels because displays can have different scaling,
/// which WPF's own Left and Top don't handle.
/// </summary>
public partial class IslandWindow
{
    private const double PillHeight = IslandShape.PillHeight;
    private const double TallestPanel = 520;

    private bool _docked = true;
    /// <summary>The pill's centre and top edge. Null until the island has been moved.</summary>
    private (int X, int Y)? _anchor;
    private bool _opensUp;
    private NativeMethods.Point? _press;
    private Point _grab;
    private bool _moving;

    private double Scale => System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
    private int Pixels(double units) => (int)Math.Round(units * Scale);
    private ScreenArea Area() => NativeMethods.AreaAt(_anchor is { } a ? new NativeMethods.Point(a.X, a.Y) : default);

    private void RestorePosition()
    {
        var settings = App.Host.Settings;
        _docked = !settings.Floating;
        if (settings is { PillX: { } x, PillY: { } y }) _anchor = (x, y);
        Shape();
    }

    /// <summary>What changes at once when docking. DrawSurface moves the corners.</summary>
    private void Shape()
    {
        Resources["PanelCorners"] = _docked ? new CornerRadius(0, 0, 24, 24) : new CornerRadius(24);
        // A floating island can sit on something dark, so give it an edge.
        Resources["Edge"] = new Thickness(_docked ? 0 : 1);
    }

    private void Place()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source) return;
        var (left, top) = Placement(Pixels(ActualWidth), Pixels(ActualHeight));
        NativeMethods.MoveWindow(source.Handle, left, top);
    }

    /// <summary>Where a window of this size goes now, part of the way there while it glides.</summary>
    private (int Left, int Top) Placement(int width, int height)
    {
        var (left, top) = Resting(width, height, _motion.Mounted && _opensUp);
        var glide = _motion.Glide.Value;
        if (glide >= 1) return (left, top);
        // Glide by the centre, so opening or closing on the way doesn't pull it sideways.
        return ((int)Math.Round(IslandShape.Mix(_glideFrom.CentreX - width / 2, left, glide)),
            (int)Math.Round(IslandShape.Mix(_glideFrom.Top, top, glide)));
    }

    private (int Left, int Top) Resting(int width, int height, bool opensUp)
    {
        var area = Area();
        return _docked || _anchor is not { } anchor
            ? IslandPlacement.Docked(width, area)
            : IslandPlacement.Floating(anchor.X, anchor.Y, width, height, Pixels(PillHeight), opensUp, area);
    }

    /// <summary>Docks or undocks, gliding from where the window is now.</summary>
    private void SetDocked(bool docked)
    {
        if (PresentationSource.FromVisual(this) is HwndSource source) _glideFrom = NativeMethods.Bounds(source.Handle);
        _docked = docked;
        Shape();
        _motion.Animated = Motion.Enabled;
        _motion.SetDocked(docked);
        Animate();
    }

    /// <summary>Settled once per opening, so switching tabs never flips the panel to the other side.</summary>
    private void ChooseDirection()
    {
        _opensUp = !_docked && _anchor is { } a && IslandPlacement.OpensUp(a.Y, Pixels(PillHeight), Pixels(TallestPanel), Area());
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.InvokeAsync(Place);
    }

    private void OnGrab(object sender, MouseButtonEventArgs e)
    {
        _hoverOpen.Stop();
        if (!IsExpanded) FinishMotion(); // Take hold of the pill, not of a closing panel.
        var press = NativeMethods.MessagePoint(); // A quick flick has already moved the pointer on.
        _press = press;
        _grab = PointFromScreen(new Point(press.X, press.Y));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        // Buttons capture the mouse themselves and don't get here. Without it, a quick flick leaves the window before the drag starts.
        if (_press is not null) CaptureMouse();
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_press is not { } press) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _press = null; return; }
        var cursor = NativeMethods.Cursor();
        if (!_moving)
        {
            if (Math.Abs(cursor.X - press.X) < Pixels(SystemParameters.MinimumHorizontalDragDistance) &&
                Math.Abs(cursor.Y - press.Y) < Pixels(SystemParameters.MinimumVerticalDragDistance)) return;
            _moving = true;
            CaptureMouse(); // Also takes the press away from the button, so letting go isn't a click.
            Cursor = Cursors.SizeAll;
        }
        MoveTo(cursor);
        e.Handled = true;
    }

    private void MoveTo(NativeMethods.Point cursor)
    {
        var area = NativeMethods.AreaAt(cursor);
        var (width, height) = (Pixels(ActualWidth), Pixels(ActualHeight));
        // A shortcut can close the panel during a drag. Keep hold of what is left.
        var left = cursor.X - Math.Min(Pixels(_grab.X), width);
        var top = cursor.Y - Math.Min(Pixels(_grab.Y), height);
        var docked = IslandPlacement.Docks(left + width / 2, top, area, Scale);
        (left, top) = IslandPlacement.Keep(left, top, width, height, area);
        if (docked) _opensUp = false;
        _anchor = (left + width / 2, _motion.Mounted && _opensUp ? top + height - Pixels(PillHeight) : top);
        if (docked != _docked) SetDocked(docked);
        Place();
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        _press = null;
        if (_moving)
        {
            MoveTo(NativeMethods.MessagePoint()); // The last moves of a quick drag can be skipped.
            e.Handled = true;
        }
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_moving || IsMouseCaptured) return;
        _moving = false;
        _press = null;
        ClearValue(CursorProperty);
        SavePosition();
    }

    private void SavePosition()
    {
        var settings = App.Host.Settings;
        settings.Floating = !_docked;
        (settings.PillX, settings.PillY) = (_anchor?.X, _anchor?.Y);
        App.Host.Save();
    }

    public bool IsDocked => _docked;

    /// <summary>Puts the island back at the top centre of the display it's on.</summary>
    public void ReturnToTop()
    {
        _opensUp = false;
        SetDocked(true);
        Place();
        SavePosition();
    }
}
