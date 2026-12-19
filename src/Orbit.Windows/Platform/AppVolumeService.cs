using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace Orbit.Windows.Platform;

public sealed class AppVolume
{
    internal AudioSessionControl? Session { get; init; }
    internal MMDevice? Device { get; init; }
    public required string Name { get; init; }
    public required bool IsMaster { get; init; }

    public float Volume
    {
        get => IsMaster ? Device!.AudioEndpointVolume.MasterVolumeLevelScalar : Session!.SimpleAudioVolume.Volume;
        set
        {
            var level = Math.Clamp(value, 0f, 1f);
            if (IsMaster) Device!.AudioEndpointVolume.MasterVolumeLevelScalar = level;
            else Session!.SimpleAudioVolume.Volume = level;
        }
    }

    public bool Muted
    {
        get => IsMaster ? Device!.AudioEndpointVolume.Mute : Session!.SimpleAudioVolume.Mute;
        set
        {
            if (IsMaster) Device!.AudioEndpointVolume.Mute = value;
            else Session!.SimpleAudioVolume.Mute = value;
        }
    }
}

/// <summary>Per-app volume for the default playback device, through the Windows audio session API.</summary>
public sealed class AppVolumeService : IDisposable
{
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;

    public string DeviceName => _device?.FriendlyName ?? "";

    /// <summary>Lists the device's master volume followed by each app with an active audio session.</summary>
    public List<AppVolume> Refresh()
    {
        var list = new List<AppVolume>();
        try
        {
            _enumerator ??= new MMDeviceEnumerator();
            _device?.Dispose();
            _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            list.Add(new AppVolume { Name = "All sound", IsMaster = true, Device = _device });

            var manager = _device.AudioSessionManager;
            manager.RefreshSessions();
            var sessions = manager.Sessions;
            var seen = new HashSet<uint>();
            for (var i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (session.IsSystemSoundsSession || session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) continue;
                var pid = session.GetProcessID;
                if (!seen.Add(pid)) continue;
                list.Add(new AppVolume { Name = AppName(session, pid), IsMaster = false, Session = session });
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // No playback device, or the audio service restarted. Show what we have.
        }
        return list;
    }

    private static string AppName(AudioSessionControl session, uint pid)
    {
        if (!string.IsNullOrWhiteSpace(session.DisplayName) && !session.DisplayName.StartsWith('@')) return session.DisplayName;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            var description = process.MainModule?.FileVersionInfo.FileDescription;
            return string.IsNullOrWhiteSpace(description) ? process.ProcessName : description;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return $"App {pid}";
        }
    }

    public void Dispose()
    {
        _device?.Dispose();
        _enumerator?.Dispose();
    }
}
