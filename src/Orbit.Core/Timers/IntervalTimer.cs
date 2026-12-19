namespace Orbit.Core.Timers;

public enum IntervalKind { Focus, Break }

/// <summary>
/// Focus and Break timer. Holds an end time while running and the remaining
/// seconds while paused, so repeated pauses never lose fractions of a second.
/// Call <see cref="Tick"/> from a UI timer; it raises <see cref="Completed"/> once per interval.
/// </summary>
public sealed class IntervalTimer
{
    public static readonly int[] FocusPresets = [15, 25, 45, 60];
    public static readonly int[] BreakPresets = [5, 10, 15, 30];
    public const int MaxFocusMinutes = 120;
    public const int MaxBreakMinutes = 60;
    public const int ExtendMinutes = 5;

    private readonly IClock _clock;
    private DateTimeOffset? _end;
    private double? _pausedSeconds;

    public IntervalTimer(IClock? clock = null, int focusMinutes = 25, int breakMinutes = 5)
    {
        _clock = clock ?? SystemClock.Instance;
        FocusMinutes = Math.Clamp(focusMinutes, 1, MaxFocusMinutes);
        BreakMinutes = Math.Clamp(breakMinutes, 1, MaxBreakMinutes);
        SecondsLeft = FocusMinutes * 60;
    }

    public event Action<IntervalKind>? Completed;
    public event Action? Changed;

    public IntervalKind Kind { get; private set; } = IntervalKind.Focus;
    public int FocusMinutes { get; private set; }
    public int BreakMinutes { get; private set; }
    public int SecondsLeft { get; private set; }
    public bool AutoCycle { get; set; }
    public bool Running => _end is not null;
    public bool Paused => _end is null && _pausedSeconds is not null;
    public bool Idle => !Running && !Paused;
    public int IntervalMinutes => Kind == IntervalKind.Break ? BreakMinutes : FocusMinutes;
    public int ExtraMinutes { get; private set; }
    public int SessionSeconds => (IntervalMinutes + ExtraMinutes) * 60;
    public List<DateTimeOffset> FocusHistory { get; } = [];

    /// <summary>Fraction of the current interval still remaining, 0 to 1.</summary>
    public double Remaining => SessionSeconds == 0 ? 0 : Math.Clamp((double)SecondsLeft / SessionSeconds, 0, 1);

    public string ActionLabel => Running ? "Pause" : Paused ? "Resume" : "Start";

    /// <summary>Changes the length of the current kind. Ignored while a session is running or paused.</summary>
    public bool SetMinutes(int minutes)
    {
        var max = Kind == IntervalKind.Break ? MaxBreakMinutes : MaxFocusMinutes;
        if (!Idle || minutes < 1 || minutes > max) return false;
        if (Kind == IntervalKind.Break) BreakMinutes = minutes; else FocusMinutes = minutes;
        SecondsLeft = minutes * 60;
        Changed?.Invoke();
        return true;
    }

    public bool Switch(IntervalKind kind)
    {
        if (!Idle || kind == Kind) return false;
        Kind = kind;
        SecondsLeft = IntervalMinutes * 60;
        Changed?.Invoke();
        return true;
    }

    public void Toggle()
    {
        var now = _clock.Now;
        if (_end is { } end)
        {
            Tick();
            if (_end != end) return; // Completed during this tick.
            _pausedSeconds = (end - now).TotalSeconds;
            _end = null;
        }
        else
        {
            var seconds = _pausedSeconds ?? IntervalMinutes * 60.0;
            _pausedSeconds = null;
            SecondsLeft = (int)Math.Ceiling(seconds);
            _end = now.AddSeconds(seconds);
        }
        Changed?.Invoke();
    }

    /// <summary>Adds five minutes to a running or paused session, or to the idle preset.</summary>
    public void Extend()
    {
        if (_end is { } end)
        {
            if (end <= _clock.Now) { Tick(); return; }
            ExtraMinutes += ExtendMinutes;
            _end = end.AddMinutes(ExtendMinutes);
            Tick();
        }
        else if (_pausedSeconds is { } paused)
        {
            ExtraMinutes += ExtendMinutes;
            _pausedSeconds = paused + ExtendMinutes * 60;
            SecondsLeft = (int)Math.Ceiling(_pausedSeconds.Value);
            Changed?.Invoke();
        }
        else
        {
            SetMinutes(Math.Min(IntervalMinutes + ExtendMinutes,
                Kind == IntervalKind.Break ? MaxBreakMinutes : MaxFocusMinutes));
        }
    }

    public void Reset()
    {
        _end = null;
        _pausedSeconds = null;
        ExtraMinutes = 0;
        SecondsLeft = IntervalMinutes * 60;
        Changed?.Invoke();
    }

    public void Tick()
    {
        if (_end is not { } end) return;
        var now = _clock.Now;
        SecondsLeft = Math.Max(0, (int)Math.Ceiling((end - now).TotalSeconds));
        if (SecondsLeft > 0) { Changed?.Invoke(); return; }

        var finished = Kind;
        _end = null;
        ExtraMinutes = 0;
        if (finished == IntervalKind.Focus)
        {
            FocusHistory.Add(end);
            if (FocusHistory.Count > 1000) FocusHistory.RemoveRange(0, FocusHistory.Count - 1000);
        }
        Kind = finished == IntervalKind.Focus ? IntervalKind.Break : IntervalKind.Focus;
        SecondsLeft = IntervalMinutes * 60;
        Completed?.Invoke(finished);
        if (AutoCycle) Toggle(); else Changed?.Invoke();
    }

    /// <summary>Focus sessions completed since local midnight.</summary>
    public int CompletedToday()
    {
        var today = _clock.Now.Date;
        return FocusHistory.Count(d => d.ToLocalTime().Date == today);
    }
}
