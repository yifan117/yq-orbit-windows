using Orbit.Core.Devices;

namespace Orbit.Windows.Platform;

/// <summary>Where the device tools read from. Tests and pictures swap in made-up devices.</summary>
internal static class DeviceSources
{
    public static IAudioDevices Audio { get; set; } = new WindowsAudio();
    public static ISystemReader System { get; set; } = new WindowsSystem();
    public static IConnectedDevices Devices { get; set; } = new WindowsDevices();
}
