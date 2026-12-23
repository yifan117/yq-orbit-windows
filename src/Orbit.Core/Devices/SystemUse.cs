namespace Orbit.Core.Devices;

/// <param name="Percent">Null when Windows doesn't know.</param>
public sealed record BatteryState(int? Percent, bool PluggedIn, bool Charging, TimeSpan? Left)
{
    /// <summary>Reads what Windows' GetSystemPowerStatus returns.</summary>
    /// <returns>Null when the PC has no battery, or Windows can't tell.</returns>
    public static BatteryState? From(byte line, byte flags, byte percent, uint secondsLeft)
    {
        const byte unknown = 255, none = 128, charging = 8;
        if (flags == unknown || (flags & none) != 0) return null;
        var pluggedIn = line == 1;
        return new BatteryState(ConnectedDevice.Level(percent), pluggedIn, (flags & charging) != 0,
            pluggedIn || secondsLeft == uint.MaxValue ? null : TimeSpan.FromSeconds(secondsLeft));
    }

    public string Level => Percent is { } percent ? $"{percent}%" : "Level unknown";

    public string State => Charging ? "Charging" : PluggedIn ? "Plugged in"
        : Left is { TotalMinutes: >= 1 } left ? $"About {(left.TotalHours >= 1 ? $"{(int)left.TotalHours} h {left.Minutes} min" : $"{left.Minutes} min")} left" : "On battery";
}

/// <summary>Running totals since a drive or network adapter started.</summary>
public readonly record struct Traffic(ulong In, ulong Out);

/// <param name="Address">Its hardware address, or 0 if it has none. Only used to tell adapters apart, and never kept.</param>
public readonly record struct NetworkAdapter(ulong Id, ulong Address, Traffic Total)
{
    /// <summary>
    /// Virtual machines can have two adapters for one connection, which share an address and both count its traffic.
    /// Only the one with the lower number is counted, so it's the same one each time.
    /// </summary>
    public static Dictionary<ulong, Traffic> Totals(IEnumerable<NetworkAdapter> adapters) =>
        adapters.GroupBy(a => a.Address == 0 ? (a.Id, 0UL) : (0UL, a.Address)).Select(g => g.MinBy(a => a.Id)).ToDictionary(a => a.Id, a => a.Total);
}

/// <summary>What Windows says at one moment. Anything it couldn't read is null.</summary>
/// <param name="AtMs">Milliseconds that only go up, including while the PC sleeps.</param>
/// <param name="Cpu">Time spent idle, and all time, across every processor.</param>
/// <param name="Disk">Bytes read and written by every drive.</param>
/// <param name="Network">Bytes received and sent by each adapter in use, by a number Windows gives it.</param>
public sealed record SystemReading(long AtMs, (ulong Idle, ulong Total)? Cpu, (ulong Used, ulong Total)? Memory, Traffic? Disk,
    (ulong Free, ulong Total)? Space, IReadOnlyDictionary<ulong, Traffic>? Network, BatteryState? Battery);

/// <summary>What happened between two readings.</summary>
/// <param name="Cpu">A percentage.</param>
/// <param name="Disk">Bytes a second, read and written.</param>
/// <param name="Network">Bytes a second, received and sent.</param>
public sealed record SystemUse(double? Cpu, Traffic? Disk, Traffic? Network)
{
    /// <summary>A longer gap means the page was closed or the PC slept, and an average over that would mislead.</summary>
    public const int LongestGapMs = 5000;

    public static readonly SystemUse None = new(null, null, null);

    public static SystemUse Between(SystemReading? before, SystemReading now)
    {
        if (before is null || now.AtMs - before.AtMs is < 100 or > LongestGapMs) return None;
        var seconds = (now.AtMs - before.AtMs) / 1000.0;
        return new SystemUse(CpuUse(before.Cpu, now.Cpu), Rate(before.Disk, now.Disk, seconds), NetworkRate(before.Network, now.Network, seconds));
    }

    private static double? CpuUse((ulong Idle, ulong Total)? before, (ulong Idle, ulong Total)? now)
    {
        if (before is not { } a || now is not { } b || b.Total <= a.Total || b.Idle < a.Idle) return null;
        return Math.Clamp(100 * (1 - (double)(b.Idle - a.Idle) / (b.Total - a.Total)), 0, 100);
    }

    /// <summary>A total that went down was reset, as when a drive is unplugged. That interval is skipped, not shown as a burst.</summary>
    private static Traffic? Rate(Traffic? before, Traffic? now, double seconds) =>
        before is { } a && now is { } b && b.In >= a.In && b.Out >= a.Out
            ? new Traffic((ulong)((b.In - a.In) / seconds), (ulong)((b.Out - a.Out) / seconds)) : null;

    private static Traffic? NetworkRate(IReadOnlyDictionary<ulong, Traffic>? before, IReadOnlyDictionary<ulong, Traffic>? now, double seconds)
    {
        if (before is null || now is null) return null;
        ulong received = 0, sent = 0;
        var any = false;
        foreach (var (adapter, total) in now)
        {
            if (!before.TryGetValue(adapter, out var old)) continue; // It just connected. Its total isn't from this interval.
            if (Rate(old, total, seconds) is not { } rate) return null;
            any = true;
            received += rate.In;
            sent += rate.Out;
        }
        return any ? new Traffic(received, sent) : null;
    }
}

/// <summary>Sizes as Windows shows them, with 1,024 bytes to a KB.</summary>
public static class ByteText
{
    private static readonly string[] Units = ["bytes", "KB", "MB", "GB", "TB", "PB", "EB"];

    public static string Size(ulong bytes)
    {
        double value = bytes;
        var unit = 0;
        // 999.5 and over would round to four digits.
        while (value >= 999.5 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        var number = unit == 0 || value >= 99.95 ? value.ToString("0") : value >= 9.995 ? value.ToString("0.#") : value.ToString("0.##");
        return $"{number} {(unit == 0 && bytes == 1 ? "byte" : Units[unit])}";
    }

    public static string Rate(ulong bytes) => (bytes < 1024 && bytes > 0 ? "Under 1 KB" : bytes == 0 ? "0 KB" : Size(bytes)) + "/s";
}

public interface ISystemReader
{
    SystemReading Read();
}
