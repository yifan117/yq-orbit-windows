using System.Windows.Interop;
using System.Windows.Threading;
using Orbit.Windows.Platform;

namespace Orbit.Windows;

/// <summary>
/// Keeps Orbit out of its own screenshots. It turns see-through instead of hiding, because hiding would give the keyboard
/// to another app, and Windows might not let Orbit have it back for the picker.
/// </summary>
public partial class IslandWindow
{
    private bool _aside;

    /// <summary>Closes the panel and returns once Orbit has gone from the screen. Always follow with <see cref="ComeBack"/>.</summary>
    internal async Task StepAsideAsync()
    {
        _aside = true;
        Collapse(returnFocus: false);
        FinishMotion();
        Opacity = 0;
        MoveGlass(new WindowInteropHelper(this).Handle);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        // Menus and tips take a moment to fade.
        await Task.Delay(200);
        await Task.Run(ScreenReader.WaitForDrawing);
    }

    internal void ComeBack()
    {
        if (!_aside) return;
        _aside = false;
        ClearValue(OpacityProperty);
        MoveGlass(new WindowInteropHelper(this).Handle);
    }
}
