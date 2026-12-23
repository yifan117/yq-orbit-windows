using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using Orbit.Core.Devices;

namespace Orbit.Windows.Platform;

/// <summary>
/// Sound devices through the Windows Core Audio API. It only reads and sets their volume and mute. It never opens a stream,
/// so it can't hear the microphone. Windows has no documented way for an app to change the default device.
/// </summary>
internal sealed class WindowsAudio : IAudioDevices
{
    /// <summary>Windows takes about 50 ms to give each name, and they rarely change, so they're kept for a minute.</summary>
    private const int NameLastsMs = 60_000;
    private readonly Dictionary<string, (string? Name, long At)> _names = [];

    public AudioReading Read()
    {
        using var all = new MMDeviceEnumerator();
        var devices = new List<AudioDevice>();
        foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
        {
            var main = DefaultId(all, flow, Role.Multimedia);
            var calls = DefaultId(all, flow, Role.Communications);
            foreach (var device in all.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (device)
                {
                    try { devices.Add(Describe(device, flow == DataFlow.Capture, main, calls)); }
                    catch (COMException) { } // Unplugged since the list was made.
                }
            }
        }
        foreach (var gone in _names.Keys.Except(devices.Select(d => d.Id)).ToList()) _names.Remove(gone);
        return new AudioReading(devices);
    }

    private AudioDevice Describe(MMDevice device, bool input, string? main, string? calls)
    {
        var id = device.ID;
        double? volume = null;
        bool? muted = null;
        try
        {
            var controls = device.AudioEndpointVolume;
            volume = AudioDevice.Level(controls.MasterVolumeLevelScalar);
            muted = controls.Mute;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or NotImplementedException) { } // It has no controls. Still list it.
        return new AudioDevice(id, DeviceName.Clean(Name(device, id), input ? "Microphone" : "Speakers"), input, id == main, id == calls, volume, muted);
    }

    private string? Name(MMDevice device, string id)
    {
        var now = Environment.TickCount64;
        if (_names.TryGetValue(id, out var kept) && now - kept.At < NameLastsMs) return kept.Name;
        string? name = null;
        // NAudio's FriendlyName does the same, but reads the whole list twice.
        var wanted = PropertyKeys.PKEY_Device_FriendlyName;
        var all = device.Properties;
        for (var i = 0; i < all.Count && name is null; i++)
        {
            var key = all.Get(i);
            if (key.propertyId == wanted.propertyId && key.formatId == wanted.formatId) name = all.GetValue(i).Value as string;
        }
        _names[id] = (name, now);
        return name;
    }

    private static string? DefaultId(MMDeviceEnumerator all, DataFlow flow, Role role)
    {
        try
        {
            using var device = all.GetDefaultAudioEndpoint(flow, role);
            return device.ID;
        }
        catch (COMException) { return null; } // There isn't one.
    }

    public void SetVolume(string id, double level) => Change(id, c => c.MasterVolumeLevelScalar = (float)Math.Clamp(level, 0, 1));

    public void SetMuted(string id, bool muted) => Change(id, c =>
    {
        c.Mute = muted;
        if (c.Mute != muted) throw new InvalidOperationException(); // Never let someone think they're muted when they aren't.
    });

    private static void Change(string id, Action<AudioEndpointVolume> change)
    {
        using var all = new MMDeviceEnumerator();
        using var device = all.GetDevice(id);
        change(device.AudioEndpointVolume);
    }
}
