namespace Orbit.Core;

/// <summary>The part of a display that windows can use, in physical pixels.</summary>
public readonly record struct ScreenArea(int Left, int Top, int Right, int Bottom)
{
    public int CentreX => Left + (Right - Left) / 2;
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    /// <returns>Null when they don't meet.</returns>
    public ScreenArea? Overlap(ScreenArea other)
    {
        var both = new ScreenArea(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));
        return both.Right > both.Left && both.Bottom > both.Top ? both : null;
    }
}

/// <summary>
/// Where the island sits. Docked, it is a notch at the top centre. Floating, the small pill is anchored
/// by its centre and top edge, and the panel opens from there without leaving the display.
/// </summary>
public static class IslandPlacement
{
    /// <summary>How close to the dock, in unscaled pixels, the island must be to snap into it.</summary>
    public const int DockReachX = 90, DockReachY = 18;

    public static bool Docks(int centreX, int top, ScreenArea area, double scale) =>
        top - area.Top <= DockReachY * scale && Math.Abs(centreX - area.CentreX) <= DockReachX * scale;

    /// <summary>Low on the display there's no room below the pill, so open above it.</summary>
    public static bool OpensUp(int anchorY, int pillHeight, int panelHeight, ScreenArea area) =>
        anchorY + panelHeight > area.Bottom && anchorY + pillHeight - area.Top > area.Bottom - anchorY;

    public static (int Left, int Top) Docked(int width, ScreenArea area) => (area.CentreX - width / 2, area.Top);

    public static (int Left, int Top) Floating(int anchorX, int anchorY, int width, int height, int pillHeight, bool opensUp, ScreenArea area) =>
        Keep(anchorX - width / 2, opensUp ? anchorY + pillHeight - height : anchorY, width, height, area);

    /// <summary>Moves a rectangle the least distance that puts it on the display.</summary>
    public static (int Left, int Top) Keep(int left, int top, int width, int height, ScreenArea area) =>
        (Math.Max(area.Left, Math.Min(left, area.Right - width)), Math.Max(area.Top, Math.Min(top, area.Bottom - height)));
}
