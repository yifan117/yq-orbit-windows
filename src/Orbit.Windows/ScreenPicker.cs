using System.Windows.Media.Imaging;
using Orbit.Core.Screen;
using Orbit.Windows.Platform;

namespace Orbit.Windows;

/// <param name="Picture">The part that was picked, or null when nothing was.</param>
/// <param name="Problem">Why nothing was picked, or nothing when the user cancelled.</param>
/// <param name="Blocked">Part of it is blank or missing because an app blocks screenshots.</param>
internal sealed record ScreenResult(BitmapSource? Picture = null, Rgb? Colour = null, string Problem = "", bool Blocked = false);

/// <summary>Takes a still of the displays, lets the user pick part of it, and forgets the rest.</summary>
internal static class ScreenPicker
{
    private const string Interrupted = "Stopped, because something else needed the screen. Try again.";
    private static bool _busy;

    public static async Task<ScreenResult> PickAsync(IslandWindow? island, PickKind kind, bool canSwitch = false)
    {
        if (_busy) return new();
        _busy = true;
        ScreenResult result;
        var reopen = true;
        try
        {
            if (island is not null) await island.StepAsideAsync();
            var bounds = ScreenReader.Displays();
            if (bounds.Count == 0) throw new ScreenProblem("Orbit couldn’t find a display.");
            var windows = kind == PickKind.Colour ? [] : ScreenReader.Windows();
            var displays = bounds.Select(b => new DisplayPicture(b, ScreenReader.Read(b))).ToList();
            var pointer = NativeMethods.Cursor();
            var pick = new ScreenPick(kind, bounds, windows, (pointer.X, pointer.Y), canSwitch);
            var end = await new ScreenOverlay(pick, displays).RunAsync();
            reopen = end != PickEnd.Interrupted; // Whatever came forward keeps the keyboard.
            result = end switch
            {
                PickEnd.Picked when pick.Selection is { } area => kind == PickKind.Colour
                    ? new(Colour: ScreenReader.Pixel(area.Left, area.Top, displays))
                    : new(ScreenReader.Crop(area, displays), Blocked: pick.IsBlocked(area)),
                PickEnd.Interrupted => new(Problem: Interrupted),
                _ => new(),
            };
        }
        catch (ScreenProblem e) { result = new(Problem: e.Message); }
        catch (Exception e)
        {
            ErrorLog.Write(e);
            result = new(Problem: "Something went wrong, so nothing was captured.");
        }
        finally
        {
            _busy = false;
            if (island is { Dispatcher.HasShutdownStarted: false }) island.ComeBack();
        }
        // The stills can be tens of megabytes each, and .NET doesn't notice memory that Windows holds.
        _ = Task.Run(() => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); });
        if (reopen && island is { Dispatcher.HasShutdownStarted: false }) island.Expand(IslandTab.Tools);
        return result;
    }
}
