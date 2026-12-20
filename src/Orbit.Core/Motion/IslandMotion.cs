namespace Orbit.Core.Motion;

/// <summary>
/// The island's movement, matched to Orbit for Mac. The window advances it once a frame while something is moving
/// and draws the values. Opening during a close, or the reverse, carries on from what is on screen.
/// </summary>
public sealed class IslandMotion
{
    public static readonly TimeSpan OpenTime = TimeSpan.FromMilliseconds(160);
    public static readonly TimeSpan ShortTime = TimeSpan.FromMilliseconds(110);
    public static readonly TimeSpan FadeOutTime = TimeSpan.FromMilliseconds(75);
    public static readonly TimeSpan HoverTime = TimeSpan.FromMilliseconds(130);
    public static readonly TimeSpan SwitchTime = TimeSpan.FromMilliseconds(140);

    private readonly MotionTrack[] _tracks;

    public IslandMotion(bool docked = true)
    {
        Dock = new(docked ? 1 : 0);
        _tracks = [Shape, Panel, Pill, Dock, Glide, Page, Leaving, Height];
    }

    /// <summary>False makes every change immediate, for Windows' "Animation effects" setting.</summary>
    public bool Animated { get; set; } = true;

    public bool IsOpen { get; private set; }

    /// <summary>The panel takes up space: from the start of opening until it has finished closing.</summary>
    public bool Mounted { get; private set; }

    /// <summary>The outline, from the pill at 0 to the panel at 1.</summary>
    public MotionTrack Shape { get; } = new(0);
    /// <summary>Opacity of the panel's contents.</summary>
    public MotionTrack Panel { get; } = new(0);
    /// <summary>Opacity of the pill's contents.</summary>
    public MotionTrack Pill { get; } = new(1);
    /// <summary>Corners, from floating at 0 to docked at 1.</summary>
    public MotionTrack Dock { get; }
    /// <summary>Position, from where it was at 0 to where it belongs at 1.</summary>
    public MotionTrack Glide { get; } = new(1);
    /// <summary>The page coming in and, as it fades, the one going out.</summary>
    public MotionTrack Page { get; } = new(1);
    public MotionTrack Leaving { get; } = new(0);
    /// <summary>Panel height, from the last page's at 0 to this one's at 1.</summary>
    public MotionTrack Height { get; } = new(1);

    public bool Running => Array.Exists(_tracks, track => track.Running);

    public void Open()
    {
        if (IsOpen) return;
        IsOpen = Mounted = true;
        Move(Shape, 1, OpenTime, MotionCurve.Open);
        Move(Panel, 1, ShortTime, MotionCurve.EaseOut);
        Move(Pill, 0, FadeOutTime, MotionCurve.EaseIn);
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        Move(Shape, 0, ShortTime, MotionCurve.EaseInOut);
        Move(Panel, 0, FadeOutTime, MotionCurve.EaseIn);
        Move(Pill, 1, ShortTime, MotionCurve.EaseOut);
        Unmount();
    }

    /// <summary>Starts a page change. The caller swaps the pages first.</summary>
    /// <param name="resize">Also move the panel's height from the old page's to the new one's.</param>
    public void ChangePage(bool resize)
    {
        Restart(Page, 0, 1, ShortTime);
        Restart(Leaving, 1, 0, FadeOutTime);
        if (resize) Restart(Height, 0, 1, ShortTime); else Height.Jump(1);
    }

    public void SetDocked(bool docked)
    {
        Move(Dock, docked ? 1 : 0, SwitchTime, MotionCurve.EaseOut);
        Restart(Glide, 0, 1, SwitchTime);
    }

    /// <returns>True while another frame is needed.</returns>
    public bool Advance(TimeSpan now)
    {
        foreach (var track in _tracks) track.Advance(now);
        Unmount();
        return Running;
    }

    /// <summary>Puts everything where it was heading, for when no frames arrive.</summary>
    public void Finish()
    {
        foreach (var track in _tracks) track.Finish();
        Unmount();
    }

    private void Unmount()
    {
        if (!IsOpen && !Shape.Running) Mounted = false;
    }

    private void Move(MotionTrack track, double target, TimeSpan time, MotionCurve curve)
    {
        if (Animated) track.To(target, time, curve); else track.Jump(target);
    }

    private void Restart(MotionTrack track, double from, double to, TimeSpan time)
    {
        track.Jump(Animated ? from : to);
        Move(track, to, time, MotionCurve.EaseOut);
    }
}
