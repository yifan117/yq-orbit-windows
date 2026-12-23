using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Orbit.Core;
using Orbit.Core.Motion;
using Orbit.Windows.Platform;

namespace Orbit.Windows;

/// <summary>The optional liquid glass look: Windows' blur underneath, with Orbit's own tint and edge highlights over it.</summary>
public partial class IslandWindow
{
    private static readonly Brush GlassTint = Frozen(Color.FromArgb(GlassPolicy.TintAlpha, 6, 6, 9));

    private VisualConditions? _conditions;
    private GlassBackdrop? _glass;
    private GlassBlock _glassBlock;
    private bool _glassFailed;

    /// <summary>Why Orbit looks solid although liquid glass is on, or nothing.</summary>
    public string GlassNote { get; private set; } = "";

    /// <summary>Turns the look on or off to match the setting and what Windows allows now.</summary>
    public void UpdateGlass()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source) return;
        var wanted = App.Host.Settings.LiquidGlass;
        var block = GlassBlock.None;
        if (wanted)
        {
            try
            {
                _conditions ??= new VisualConditions(() => Dispatcher.InvokeAsync(UpdateGlass));
                block = GlassPolicy.Check(_conditions.Now());
            }
            catch (Exception e) { LoseGlass(e); }
        }
        else
        {
            _conditions?.Dispose();
            _conditions = null;
            _glassFailed = false; // Switching it off and on again is how to retry.
        }

        if (!wanted || block != GlassBlock.None || _glassFailed)
        {
            DropGlass();
        }
        else if (_glass is null)
        {
            try { _glass = new GlassBackdrop(); }
            catch (Exception e) { LoseGlass(e); }
        }
        _glassBlock = block;
        ShowLook();
        DrawSurface();
        MoveGlass(source.Handle);
    }

    /// <summary>Whatever goes wrong in Windows' graphics or settings, the solid look always works.</summary>
    private void LoseGlass(Exception e)
    {
        if (!_glassFailed) ErrorLog.Write(e);
        _glassFailed = true;
        DropGlass();
        ShowLook();
    }

    private void DropGlass()
    {
        var glass = _glass;
        _glass = null;
        try { glass?.Dispose(); }
        catch (Exception e) { ErrorLog.Write(e); }
    }

    private void ShowLook()
    {
        GlassNote = _glassFailed ? "Orbit looks solid because Windows couldn’t draw the glass." : GlassPolicy.Explain(_glassBlock);

        var glass = _glass is not null;
        Surface.Background = glass ? GlassTint : Ui.Brush("Island");
        Surface.BorderBrush = Ui.Brush(glass ? "GlassRim" : "CardHover");
        Glow.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Brush Frozen(Color colour)
    {
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        return brush;
    }

    private void DrawGlass(IslandShape shape)
    {
        // Docked, the top edge meets the edge of the display, so it has no rim.
        var top = _docked ? 0 : 1;
        if (_glass is not null)
        {
            try { _glass.SetShape(shape, Scale); }
            catch (Exception e) { LoseGlass(e); }
        }
        Surface.BorderThickness = _glass is null ? new Thickness(top) : new Thickness(1, top, 1, 1);
        if (_glass is null) return;
        Glow.BorderThickness = InnerGlow.BorderThickness = new Thickness(2, top * 2, 2, 2);
        Glow.CornerRadius = Inset(1);
        InnerGlow.CornerRadius = Inset(3);

        CornerRadius Inset(double by)
        {
            var (upper, lower) = (Math.Max(0, shape.TopRadius - by), Math.Max(0, shape.BottomRadius - by));
            return new(upper, upper, lower, lower);
        }
    }

    private void MoveGlass(IntPtr island)
    {
        if (_glass is null) return;
        var at = NativeMethods.Bounds(island);
        _glass.Follow(island, at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top, IsVisible && !_aside);
    }

    private void CloseGlass()
    {
        _conditions?.Dispose();
        _conditions = null;
        DropGlass();
    }
}
