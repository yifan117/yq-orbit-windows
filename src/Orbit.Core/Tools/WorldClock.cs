using System.Globalization;

namespace Orbit.Core.Tools;

/// <summary>World clocks using IANA zone IDs, which .NET 8 resolves on Windows through ICU.</summary>
public static class WorldClock
{
    public const int MaxZones = 12;

    public sealed record Row(string Id, string City, string Date, string Time, string Utc, bool Daylight)
    {
        public string Summary => $"{City} · {Date} · {Time} ({Utc})";
    }

    public static readonly string[] Suggestions =
    [
        "Australia/Adelaide", "Australia/Sydney", "Australia/Perth", "Pacific/Auckland", "Asia/Tokyo",
        "Asia/Shanghai", "Asia/Singapore", "Asia/Kolkata", "Europe/London", "Europe/Paris",
        "America/New_York", "America/Chicago", "America/Los_Angeles", "UTC",
    ];

    public static string City(string id) => (id.Split('/').LastOrDefault() ?? id).Replace('_', ' ');

    public static TimeZoneInfo? Find(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    /// <summary>Parses the saved list, dropping unknown, duplicate and home-zone entries.</summary>
    public static List<string> Zones(string saved, string? homeId)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (homeId is not null) seen.Add(homeId);
        return saved.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(z => z == "GMT" ? "UTC" : z)
            .Where(z => Find(z) is not null && seen.Add(z))
            .Take(MaxZones)
            .ToList();
    }

    public static string Offset(TimeSpan offset)
    {
        var sign = offset < TimeSpan.Zero ? "−" : "+";
        var abs = offset.Duration();
        return $"{sign}{abs.Hours:00}:{abs.Minutes:00}";
    }

    public static List<Row> Rows(IEnumerable<string> ids, DateTimeOffset instant, bool twentyFourHour)
    {
        var rows = new List<Row>();
        foreach (var id in ids)
        {
            if (Find(id) is not { } zone) continue;
            var local = TimeZoneInfo.ConvertTime(instant, zone);
            rows.Add(new Row(id, City(id),
                local.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture),
                local.ToString(twentyFourHour ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture),
                "UTC" + Offset(local.Offset),
                local.Hour is >= 7 and < 19));
        }
        return rows;
    }
}
