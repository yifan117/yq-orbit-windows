namespace Orbit.Core.Awake;

/// <summary>How long to keep the PC awake. Null minutes means until stopped.</summary>
public readonly record struct DurationChoice(int? Minutes)
{
    public static readonly DurationChoice Indefinite = new(null);
    public static DurationChoice For(int minutes) => new(minutes);

    public static readonly (string Label, DurationChoice Choice)[] Presets =
    [
        ("15m", For(15)), ("30m", For(30)), ("1h", For(60)), ("2h", For(120)), ("∞", Indefinite),
    ];

    public bool Valid => Minutes is null || Minutes is >= 1 and <= 5999;

    public string Label
    {
        get
        {
            if (Minutes is not { } value) return "Indefinitely";
            var hours = value / 60;
            var minutes = value % 60;
            if (hours == 0) return $"{minutes} min";
            return minutes == 0 ? $"{hours} hr" : $"{hours} hr {minutes} min";
        }
    }
}

/// <summary>An active Awake session. Persisted so a timed session survives an app restart.</summary>
public sealed record AwakeSession(DateTimeOffset Started, DateTimeOffset? Ends, bool KeepDisplayOn)
{
    public static AwakeSession? Start(DurationChoice choice, bool keepDisplayOn, DateTimeOffset now)
    {
        if (!choice.Valid) return null;
        return new AwakeSession(now, choice.Minutes is { } m ? now.AddMinutes(m) : null, keepDisplayOn);
    }

    /// <summary>Seconds remaining, or null when indefinite. Never negative.</summary>
    public int? Remaining(DateTimeOffset now) =>
        Ends is { } end ? Math.Max(0, (int)Math.Ceiling((end - now).TotalSeconds)) : null;

    public bool Expired(DateTimeOffset now) => Remaining(now) == 0;

    public string Summary(DateTimeOffset now) => Remaining(now) switch
    {
        null => KeepDisplayOn ? "PC and display awake" : "PC awake · display can sleep",
        var s => $"{TimeText.Short(s.Value)} left · " + (KeepDisplayOn ? "display on" : "display can sleep"),
    };
}
