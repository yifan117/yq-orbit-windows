namespace Orbit.Core.Screen;

public enum PickKind { Area, Window, Display, Colour }

/// <summary>A window as it sits on the screen. Orbit keeps no titles or app names.</summary>
/// <param name="Blocked">Its app has asked Windows to keep it out of screenshots.</param>
public sealed record ScreenWindow(ScreenArea Bounds, bool Blocked = false);

/// <summary>
/// Follows the pointer and keys while the user picks something on the screen. Everything is in physical pixels, which
/// can be negative for displays to the left of or above the main one.
/// </summary>
public sealed class ScreenPick
{
    /// <summary>A shorter drag than this is taken as a stray click.</summary>
    public const int MinSide = 4;

    private readonly IReadOnlyList<ScreenArea> _displays;
    private readonly IReadOnlyList<ScreenWindow> _windows;
    private readonly bool _canSwitch;
    private (int X, int Y)? _anchor;
    private bool _pressed;

    /// <param name="displays">At least one.</param>
    /// <param name="windows">From front to back.</param>
    /// <param name="canSwitch">Lets the user change between an area and a window part-way, as on the Mac.</param>
    public ScreenPick(PickKind kind, IReadOnlyList<ScreenArea> displays, IReadOnlyList<ScreenWindow> windows, (int X, int Y) pointer, bool canSwitch = false)
    {
        ArgumentOutOfRangeException.ThrowIfZero(displays.Count);
        (Kind, _displays, _windows, _canSwitch) = (kind, displays, windows, canSwitch);
        MoveTo(pointer.X, pointer.Y);
    }

    public PickKind Kind { get; private set; }
    public (int X, int Y) Pointer { get; private set; }
    public bool Dragging => _anchor is not null;
    public bool CanSwitch => _canSwitch && !Dragging && Kind is PickKind.Area or PickKind.Window;

    /// <summary>What would be picked now, or null when there's nothing yet.</summary>
    public ScreenArea? Selection => Kind switch
    {
        PickKind.Area => _anchor is { } a
            ? new(Math.Min(a.X, Pointer.X), Math.Min(a.Y, Pointer.Y), Math.Max(a.X, Pointer.X) + 1, Math.Max(a.Y, Pointer.Y) + 1) : null,
        PickKind.Window => _windows.FirstOrDefault(w => w.Bounds.Contains(Pointer.X, Pointer.Y))?.Bounds is { } window
            ? ScreenCrop.Clip(window, _displays) : null,
        PickKind.Display => _displays.First(d => d.Contains(Pointer.X, Pointer.Y)),
        _ => new(Pointer.X, Pointer.Y, Pointer.X + 1, Pointer.Y + 1),
    };

    /// <summary>Moves to a point, or the nearest one that's on a display.</summary>
    public void MoveTo(int x, int y) => Pointer = _displays.Select(d => (X: Math.Clamp(x, d.Left, d.Right - 1), Y: Math.Clamp(y, d.Top, d.Bottom - 1)))
        .MinBy(p => Square(p.X - (long)x) + Square(p.Y - (long)y));

    private static long Square(long n) => n * n;

    public void Press()
    {
        _pressed = true;
        if (Kind == PickKind.Area) _anchor ??= Pointer;
    }

    /// <returns>True when that finished the pick.</returns>
    public bool Release()
    {
        if (!_pressed) return false;
        _pressed = false;
        if (Kind != PickKind.Area) return Selection is not null;
        if (Selection is { } area && Math.Max(area.Width, area.Height) >= MinSide) return true;
        _anchor = null;
        return false;
    }

    /// <summary>The Enter key: marks a corner, then the opposite one. For anything else, picks it.</summary>
    /// <returns>True when that finished the pick.</returns>
    public bool Confirm()
    {
        if (_pressed) return false; // Mid-drag, letting go decides.
        if (Kind == PickKind.Area && !Dragging)
        {
            _anchor = Pointer;
            return false;
        }
        _pressed = true;
        return Release();
    }

    /// <summary>Something else took the pointer part-way through a drag.</summary>
    public void DropDrag()
    {
        _pressed = false;
        _anchor = null;
    }

    public void Switch()
    {
        if (CanSwitch) Kind = Kind == PickKind.Area ? PickKind.Window : PickKind.Area;
    }

    /// <summary>Whether part of an area shows a window that blocks screenshots, so it will be blank or missing.</summary>
    public bool IsBlocked(ScreenArea area)
    {
        for (var i = 0; i < _windows.Count; i++)
        {
            if (!_windows[i].Blocked || _windows[i].Bounds.Overlap(area) is not { } part) continue;
            if (!_windows.Take(i).Any(front => front.Bounds.Overlap(part) == part)) return true;
        }
        return false;
    }
}

/// <summary>Works out which pixels of which display make up an area.</summary>
public static class ScreenCrop
{
    /// <summary>A piece of one display, and where it goes in the result.</summary>
    public readonly record struct Part(int Display, ScreenArea Source, int Left, int Top);

    /// <summary>The smallest area that holds everything visible, or null when none of it is on a display.</summary>
    public static ScreenArea? Clip(ScreenArea area, IReadOnlyList<ScreenArea> displays)
    {
        ScreenArea? all = null;
        foreach (var display in displays)
        {
            if (display.Overlap(area) is not { } part) continue;
            all = all is not { } a ? part
                : new(Math.Min(a.Left, part.Left), Math.Min(a.Top, part.Top), Math.Max(a.Right, part.Right), Math.Max(a.Bottom, part.Bottom));
        }
        return all;
    }

    /// <returns>Pieces with <see cref="Part.Source"/> measured from the top left of their own display.</returns>
    public static List<Part> Parts(ScreenArea area, IReadOnlyList<ScreenArea> displays)
    {
        var parts = new List<Part>();
        for (var i = 0; i < displays.Count; i++)
        {
            if (displays[i].Overlap(area) is not { } on) continue;
            var (x, y) = (displays[i].Left, displays[i].Top);
            parts.Add(new(i, new(on.Left - x, on.Top - y, on.Right - x, on.Bottom - y), on.Left - area.Left, on.Top - area.Top));
        }
        return parts;
    }
}

public readonly record struct Rgb(byte R, byte G, byte B)
{
    /// <summary>As the Mac app copies it, such as #FF8229.</summary>
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
}

public static class CaptureName
{
    public static string For(DateTime now) => "Orbit " + now.ToString("yyyy-MM-dd 'at' HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture);
}
