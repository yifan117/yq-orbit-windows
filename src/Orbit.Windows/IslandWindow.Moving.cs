using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Orbit.Core;
using Orbit.Windows.Platform;

namespace Orbit.Windows;

/// <summary>
/// Moving the island. Positions are physical pixels because displays can have different scaling,
/// which WPF's own Left and Top don't handle.
/// </summary>
public partial class IslandWindow
{
    private const double PillHeight = 32;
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

    /// <summary>Square against the top edge when docked, rounded all the way round when floating.</summary>
    private void Shape()
    {
        Resources["PillCorners"] = _docked ? new CornerRadius(0, 0, 14, 14) : new CornerRadius(PillHeight / 2);
        Resources["PanelCorners"] = _docked ? new CornerRadius(0, 0, 24, 24) : new CornerRadius(24);
        // A floating island can sit on something dark, so give it an edge.
        Resources["Edge"] = new Thickness(_docked ? 0 : 1);
    }

    private void Place()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source) return;
        var area = Area();
        var (width, height) = (Pixels(ActualWidth), Pixels(ActualHeight));
        var (left, top) = _docked || _anchor is not { } anchor
            ? IslandPlacement.Docked(width, area)
            : IslandPlacement.Floating(anchor.X, anchor.Y, width, height, Pixels(PillHeight), IsExpanded && _opensUp, area);
        NativeMethods.MoveWindow(source.Handle, left, top);
    }

    /// <summary>Settled once per opening, so switching tabs never flips the panel to the other side.</summary>
    private void ChooseDirection()
    {
        _opensUp = !_docked && _anchor is { } a && IslandPlacement.OpensUp(a.Y, Pixels(PillHeight), Pixels(TallestPanel), Area());
        Panel.RenderTransformOrigin = new Point(0.5, _opensUp ? 1 : 0);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.InvokeAsync(Place);
    }

    private void OnGrab(object sender, MouseButtonEventArgs e)
    {
        _hoverOpen.Stop();
        _press = NativeMethods.Cursor();
        _grab = e.GetPosition(this);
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
        var left = cursor.X - Pixels(_grab.X);
        var top = cursor.Y - Pixels(_grab.Y);
        var docked = IslandPlacement.Docks(left + width / 2, top, area, Scale);
        (left, top) = IslandPlacement.Keep(left, top, width, height, area);
        if (docked) _opensUp = false;
        _anchor = (left + width / 2, IsExpanded && _opensUp ? top + height - Pixels(PillHeight) : top);
        if (docked != _docked)
        {
            _docked = docked;
            Shape();
        }
        Place();
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        _press = null;
        if (!_moving) return;
        e.Handled = true;
        ReleaseMouseCapture();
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
        _docked = true;
        _opensUp = false;
        Panel.RenderTransformOrigin = new Point(0.5, 0);
        Shape();
        Place();
        SavePosition();
    }
}
