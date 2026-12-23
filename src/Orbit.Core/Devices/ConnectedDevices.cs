namespace Orbit.Core.Devices;

/// <param name="Id">Tells devices apart while Orbit is open. Never shown or saved.</param>
/// <param name="Battery">A percentage, or null when Windows doesn't know it.</param>
public sealed record ConnectedDevice(string Id, string Name, bool Bluetooth, int? Battery)
{
    /// <summary>Anything outside 0 to 100 isn't a level.</summary>
    public static int? Level(int? percent) => percent is >= 0 and <= 100 ? percent : null;

    /// <summary>One entry for each device, which Windows may list more than once, such as for its two kinds of Bluetooth.</summary>
    public static List<ConnectedDevice> Merge(IEnumerable<ConnectedDevice> found) =>
        [.. found.GroupBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First() with { Bluetooth = g.Any(d => d.Bluetooth), Battery = g.Select(d => Level(d.Battery)).FirstOrDefault(b => b is not null) })
            .OrderByDescending(d => d.Bluetooth).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.Id, StringComparer.Ordinal)];
}

/// <param name="Bluetooth">False when this PC has none, or it's off.</param>
/// <param name="Pc">This PC's own battery, or null if it has none.</param>
public sealed record DeviceReading(bool Bluetooth, BatteryState? Pc, IReadOnlyList<ConnectedDevice> Devices);

public interface IConnectedDevices
{
    DeviceReading Read();
}
