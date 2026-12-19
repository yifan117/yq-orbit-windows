namespace Orbit.Core;

/// <summary>Injectable time source so timers and usage periods can be tested deterministically.</summary>
public interface IClock
{
    DateTimeOffset Now { get; }
}

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public DateTimeOffset Now => DateTimeOffset.Now;
}

public static class TimeText
{
    /// <summary>Formats seconds as m:ss, or h:mm:ss from one hour.</summary>
    public static string Countdown(int seconds)
    {
        seconds = Math.Max(0, seconds);
        var h = seconds / 3600;
        var m = seconds % 3600 / 60;
        var s = seconds % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }

    /// <summary>Short remaining label for the collapsed island: 45s, 12m or 2h 5m.</summary>
    public static string Short(int seconds)
    {
        if (seconds < 60) return $"{Math.Max(0, seconds)}s";
        var minutes = (seconds + 59) / 60;
        if (minutes < 60) return $"{minutes}m";
        return minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes / 60}h {minutes % 60}m";
    }
}
