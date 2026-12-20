namespace Orbit.Core.Tools;

/// <summary>
/// How far a script has scrolled, in the same units as its height. The caller passes a time that never goes backwards.
/// </summary>
public sealed class PrompterScroll
{
    public const double MinSpeed = 8, MaxSpeed = 90, DefaultSpeed = 28;

    /// <summary>After a stall or sleep the script carries on from where it was, instead of jumping ahead.</summary>
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(250);

    private TimeSpan? _last;
    private double _speed;
    private double _from;

    public PrompterScroll(double speed = DefaultSpeed) => Speed = speed;

    /// <summary>Units a second. Changing it keeps the place.</summary>
    public double Speed
    {
        get => _speed;
        set => _speed = double.IsFinite(value) ? Math.Clamp(value, MinSpeed, MaxSpeed) : DefaultSpeed;
    }

    public double Offset { get; private set; }

    /// <summary>The offset that shows the end of the script. Zero when it all fits.</summary>
    public double Limit { get; private set; }

    public bool Running => _last is not null;
    public bool Finished => Limit > 0 && Offset >= Limit;

    public void Measure(double height, double viewport)
    {
        Limit = Math.Max(0, height - viewport);
        if (Offset >= Limit) MoveTo(Limit);
    }

    /// <summary>Starts, or starts again from the top once finished.</summary>
    public void Start(TimeSpan now)
    {
        if (Limit <= 0 || Running) return;
        if (Finished) Offset = 0;
        (_last, _from) = (now, Offset);
    }

    public void Pause() => _last = null;

    public void Advance(TimeSpan now)
    {
        if (_last is not { } last) return;
        var step = now - last;
        if (step > LongestStep) step = LongestStep;
        if (step > TimeSpan.Zero) Offset = Math.Min(Limit, Offset + step.TotalSeconds * Speed);
        _last = now;
        if (Offset >= Limit) Pause();
    }

    /// <summary>Moves by hand, or back to the top. It keeps running if there is more to read.</summary>
    public void MoveTo(double offset)
    {
        _from = Offset = Math.Clamp(offset, 0, Limit);
        if (Offset >= Limit) Pause();
    }

    /// <summary>
    /// Where to draw the script. With Windows' animations off it turns a page at a time, at the same reading speed,
    /// and repeats the last line of each page.
    /// </summary>
    public double Shown(double viewport, double line, bool animate)
    {
        if (animate || !Running) return Offset;
        var lines = Math.Max(1, Math.Floor(viewport / line) - 1);
        var page = lines * line;
        return _from + Math.Floor((Offset - _from) / page) * page;
    }
}
