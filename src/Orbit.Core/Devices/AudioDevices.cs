namespace Orbit.Core.Devices;

/// <param name="Default">Windows uses it for ordinary sound, or for recording.</param>
/// <param name="ForCalls">Windows uses it for calls.</param>
/// <param name="Volume">From 0 to 1, or null if it has no volume to change.</param>
/// <param name="Muted">Null if it can't be muted.</param>
public sealed record AudioDevice(string Id, string Name, bool Input, bool Default, bool ForCalls, double? Volume, bool? Muted)
{
    /// <summary>Drivers can report anything, so a level that isn't a level counts as none.</summary>
    public static double? Level(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : null;
}

public sealed record AudioReading(IReadOnlyList<AudioDevice> Devices)
{
    /// <summary>The device in use comes first, then the one for calls, then the rest by name.</summary>
    public List<AudioDevice> Of(bool input) =>
        [.. Devices.Where(d => d.Input == input).OrderByDescending(d => d.Default).ThenByDescending(d => d.ForCalls).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.Id, StringComparer.Ordinal)];

    public bool EveryMicrophoneMuted => Devices.Any(d => d.Input) && Devices.Where(d => d.Input).All(d => d.Muted == true);
}

/// <summary>Sound devices that are plugged in and turned on. Nothing here records or listens.</summary>
public interface IAudioDevices
{
    AudioReading Read();

    /// <summary>Throws if the device has gone or refuses.</summary>
    void SetVolume(string id, double level);

    /// <summary>Throws if the device has gone or refuses.</summary>
    void SetMuted(string id, bool muted);
}
