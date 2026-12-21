namespace Orbit.Core.Tools;

/// <summary>The time now, by two clocks.</summary>
/// <param name="Uptime">Milliseconds since Windows started. It includes sleep and ignores changes to the date and time.</param>
/// <param name="Boot">Differs each time Windows starts, because uptime begins again.</param>
public readonly record struct Moment(long Uptime, DateTimeOffset Now, long Boot);

/// <summary>What the stopwatch needs to carry on after Orbit is closed. Times are in milliseconds.</summary>
/// <param name="Banked">Time from before the last start.</param>
/// <param name="Laps">The total at the end of each lap.</param>
public sealed record LapTimerState(long Banked, bool Running, long Uptime, DateTimeOffset Now, long Boot, IReadOnlyList<long>? Laps);

/// <summary>A stopwatch. It holds when it started, not a running count, so nothing is lost while Orbit is hidden or closed.</summary>
public sealed class LapTimer
{
    public const int MaxLaps = 100;

    /// <summary>Just under 1,000 hours, which is as much as fits.</summary>
    public const long MaxElapsed = 999L * 3_600_000 + 3_599_999;

    private readonly Func<Moment> _clock;
    private readonly List<long> _laps = [];
    private long _banked;
    private Moment? _started;

    public LapTimer(Func<Moment> clock, LapTimerState? saved = null)
    {
        _clock = clock;
        Restore(saved);
    }

    public bool Running => _started is not null;
    public bool Empty => !Running && _banked == 0;
    public bool CanLap => Running && _laps.Count < MaxLaps;

    /// <summary>The total at the end of each lap, first lap first.</summary>
    public IReadOnlyList<long> Laps => _laps;

    /// <summary>Milliseconds so far.</summary>
    public long Elapsed => _started is { } start ? Total(_banked, start, _clock()) : _banked;

    public LapTimerState? State => Empty ? null
        : new(_banked, Running, _started?.Uptime ?? 0, _started?.Now ?? default, _started?.Boot ?? 0, [.. _laps]);

    public void Restore(LapTimerState? saved)
    {
        _laps.Clear();
        _started = null;
        _banked = Math.Clamp(saved?.Banked ?? 0, 0, MaxElapsed);
        if (saved is null) return;
        if (saved.Running)
        {
            // Work out the time so far now, then count by uptime, so a later change to the PC's date can't affect it.
            var now = _clock();
            _banked = Total(_banked, new(saved.Uptime, saved.Now, saved.Boot), now);
            _started = now;
        }
        foreach (var lap in saved.Laps ?? [])
            if (_laps.Count < MaxLaps && lap <= _banked && lap >= (_laps.Count == 0 ? 0 : _laps[^1])) _laps.Add(lap);
    }

    public void Toggle()
    {
        if (Running)
        {
            _banked = Elapsed;
            _started = null;
        }
        else _started = _clock();
    }

    public bool Lap()
    {
        if (!CanLap) return false;
        _laps.Add(Elapsed);
        return true;
    }

    public void Reset() => Restore(null);

    /// <summary>How long lap <paramref name="index"/> took by itself.</summary>
    public long LapTime(int index) => _laps[index] - (index == 0 ? 0 : _laps[index - 1]);

    private static long Total(long banked, Moment start, Moment now)
    {
        // Only the date and time carry over a restart of Windows.
        var since = start.Boot == now.Boot && now.Uptime >= start.Uptime
            ? now.Uptime - start.Uptime
            : (now.Now - start.Now).TotalMilliseconds;
        return (long)Math.Clamp(banked + since, banked, MaxElapsed);
    }

    /// <summary>m:ss.t, or h:mm:ss.t from one hour.</summary>
    public static string Text(long milliseconds)
    {
        milliseconds = Math.Clamp(milliseconds, 0, MaxElapsed);
        return $"{TimeText.Countdown((int)(milliseconds / 1000))}.{milliseconds % 1000 / 100}";
    }
}
