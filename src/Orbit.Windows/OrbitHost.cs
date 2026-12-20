using System.Media;
using System.Windows.Threading;
using Orbit.Core;
using Orbit.Core.Clipboard;
using Orbit.Core.Settings;
using Orbit.Core.Shelf;
using Orbit.Core.Timers;
using Orbit.Core.Tools;
using Orbit.Core.Usage;
using Orbit.Windows.Platform;
using Orbit.Windows.Views.Tools;

namespace Orbit.Windows;

/// <summary>Owns Orbit's state and services. Views read from it and call into it.</summary>
public sealed class OrbitHost : IDisposable
{
    private readonly DispatcherTimer _tick;

    public OrbitHost(Dispatcher dispatcher, OrbitSettings? settings = null)
    {
        Settings = settings ?? OrbitSettings.Load();
        Timer = new IntervalTimer(SystemClock.Instance, Settings.FocusMinutes, Settings.BreakMinutes) { AutoCycle = Settings.AutoCycle };
        Timer.FocusHistory.AddRange(Settings.FocusHistory);
        Timer.Completed += OnIntervalCompleted;
        Timer.Changed += () => Changed?.Invoke();

        Shelf = new ShelfList();
        Shelf.Add(Settings.Shelf);
        Shelf.Changed += () => { Settings.Shelf = [.. Shelf.Items]; Save(); Changed?.Invoke(); };

        Launcher = new LauncherList(Settings.LauncherApps);
        Launcher.Changed += () => { Settings.LauncherApps = [.. Launcher.Items]; Save(); };
        Snippets = new SnippetList(Settings.Snippets);
        Snippets.Changed += () => { Settings.Snippets = [.. Snippets.Items]; Save(); };
        Layout = new ToolLayout(Settings, Save);

        Clipboard = new ClipboardHistory();
        ClipboardWatcher = new ClipboardWatcher(Clipboard);
        Awake = new AwakeService();
        Awake.Changed += () =>
        {
            Settings.AwakeUntil = Awake.Session?.Ends;
            Save();
            Changed?.Invoke();
        };
        if (Settings.AwakeUntil is { } until) Awake.Resume(until, Settings.KeepDisplayOn);

        Media = new MediaService(dispatcher);
        Media.Changed += () => Changed?.Invoke();
        Volumes = new AppVolumeService();
        Usage = new TokenHistoryScanner();
        Updates = new UpdateService(dispatcher, Settings, Save);
        Updates.Changed += () => Changed?.Invoke();

        _tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            Timer.Tick();
            Awake.Tick();
            Tick?.Invoke();
        }, dispatcher);
    }

    public OrbitSettings Settings { get; }
    public IntervalTimer Timer { get; }
    public ShelfList Shelf { get; }
    public LauncherList Launcher { get; }
    public SnippetList Snippets { get; }
    public ToolLayout Layout { get; }
    public ClipboardHistory Clipboard { get; }
    public ClipboardWatcher ClipboardWatcher { get; }
    public AwakeService Awake { get; }
    public MediaService Media { get; }
    public AppVolumeService Volumes { get; }
    public TokenHistoryScanner Usage { get; }
    public UpdateService Updates { get; }

    /// <summary>Raised when anything shown in the collapsed island may have changed.</summary>
    public event Action? Changed;
    /// <summary>Raised once a second.</summary>
    public event Action? Tick;
    /// <summary>Raised to show a short message from the tray, e.g. "Focus complete".</summary>
    public event Action<string, string>? Notify;

    public async Task StartAsync()
    {
        _tick.Start();
        Updates.Start();
        await Media.StartAsync();
    }

    private void OnIntervalCompleted(IntervalKind kind)
    {
        Settings.FocusHistory = [.. Timer.FocusHistory];
        Save();
        SystemSounds.Asterisk.Play();
        Notify?.Invoke(kind == IntervalKind.Focus ? "Focus complete" : "Break complete",
            kind == IntervalKind.Focus ? $"Time for a {Timer.BreakMinutes}-minute break." : "Ready to focus again?");
    }

    public void SaveTimerPreferences()
    {
        Settings.FocusMinutes = Timer.FocusMinutes;
        Settings.BreakMinutes = Timer.BreakMinutes;
        Settings.AutoCycle = Timer.AutoCycle;
        Save();
    }

    /// <summary>Turning history off also forgets what was remembered, pinned or not.</summary>
    public void SetClipboardHistory(bool on)
    {
        Settings.ClipboardHistory = on;
        ClipboardWatcher.SetEnabled(on);
        if (!on) Clipboard.Reset();
        Save();
    }

    public void Save()
    {
        try { Settings.Save(); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { ErrorLog.Write(e); }
    }

    public void Dispose()
    {
        _tick.Stop();
        Awake.Dispose();
        Media.Dispose();
        Volumes.Dispose();
        ClipboardWatcher.Dispose();
        Updates.Dispose();
        Save();
    }
}
