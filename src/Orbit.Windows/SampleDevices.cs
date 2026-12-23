#if DEBUG
using Orbit.Core.Devices;
using Orbit.Windows.Platform;

namespace Orbit.Windows;

/// <summary>Made-up devices for pictures.</summary>
internal sealed class SampleDevices : IAudioDevices, ISystemReader, IConnectedDevices
{
    private const ulong Gb = 1UL << 30, Mb = 1UL << 20;
    private readonly long _start = Environment.TickCount64;

    public static void Use()
    {
        var sample = new SampleDevices();
        DeviceSources.Audio = sample;
        DeviceSources.System = sample;
        DeviceSources.Devices = sample;
    }

    AudioReading IAudioDevices.Read() => new(
    [
        new("1", "Desk speakers", false, true, false, 0.42, false),
        new("2", "Sample headset", false, false, true, 0.65, false),
        new("3", "USB microphone", true, true, false, 0.8, true),
        new("4", "Sample headset microphone", true, false, true, 0.7, false),
    ]);

    public void SetVolume(string id, double level) { }
    public void SetMuted(string id, bool muted) { }

    /// <summary>Totals that grow evenly, so every picture shows the same speeds.</summary>
    SystemReading ISystemReader.Read()
    {
        var now = Environment.TickCount64;
        var ms = (ulong)(now - _start);
        return new SystemReading(now, (ms * 77, ms * 100), (11 * Gb + 300 * Mb, 32 * Gb), new Traffic(ms * 4_300, ms * 1_150), (412 * Gb, 953 * Gb),
            new Dictionary<ulong, Traffic> { [1] = new(ms * 2_600, ms * 190) }, new BatteryState(82, false, false, TimeSpan.FromMinutes(200)));
    }

    DeviceReading IConnectedDevices.Read() => new(true, new BatteryState(82, false, false, TimeSpan.FromMinutes(200)),
    [
        new("1", "Sample headset", true, 64),
        new("2", "Sample keyboard", true, null),
        new("3", "Sample mouse", true, 91),
    ]);
}
#endif
