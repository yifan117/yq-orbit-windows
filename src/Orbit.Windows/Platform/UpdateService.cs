using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows.Threading;
using Orbit.Core;
using Orbit.Core.Settings;
using Orbit.Core.Updates;

namespace Orbit.Windows.Platform;

public enum UpdatePhase { Idle, Checking, Downloading, Ready, Starting }

/// <summary>What an <see cref="UpdateService"/> works with, so tests can use a local server and never start a real installer.</summary>
internal sealed record UpdateParts(UpdateSource Source, IReadOnlyList<string> Keys, bool IsInstalled, bool IsElevated, string DataFolder,
    string Downloads, IClock Clock, Action<ProcessStartInfo> Start)
{
    public static UpdateParts Real(OrbitSettings settings)
    {
        var data = Path.GetDirectoryName(settings.Path ?? OrbitSettings.DefaultPath)!;
        // Installers are large, so they stay out of the roaming settings folder.
        var local = Environment.GetEnvironmentVariable("ORBIT_DATA_DIR") is { Length: > 0 } ? data
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YQ Software Solutions", "Orbit");
        var parts = new UpdateParts(new UpdateSource(SystemClock.Instance), UpdateKeys.Production, InstalledCopy.IsInstalled, Environment.IsPrivilegedProcess,
            data, Path.Combine(local, "Updates"), SystemClock.Instance, start => Process.Start(start)?.Dispose());
#if DEBUG
        // GitHub's test computers run everything as administrator, where Orbit would refuse to download.
        if (UpdateTestServer.FromEnvironment() is { } test)
            return parts with { Source = test.Source, Keys = test.Keys, IsInstalled = test.Installed, IsElevated = false };
#endif
        return parts;
    }
}

/// <summary>Runs update checks when the user wants them, and hands a verified installer over. Use it from the window's thread.</summary>
public sealed class UpdateService : IDisposable
{
    private const string LimitedMessage = "GitHub is limiting requests for now. Try again later.";
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(1); // So a changed clock is noticed.

    private readonly OrbitSettings _settings;
    private readonly Action _save;
    private readonly UpdateParts _parts;
    private readonly Updater _updater;
    private readonly DispatcherTimer _timer;
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _download;
    private PreparedUpdate? _prepared;
    private DateTimeOffset _nextAutomatic;

    public UpdateService(Dispatcher dispatcher, OrbitSettings settings, Action save) : this(dispatcher, settings, save, UpdateParts.Real(settings)) { }

    internal UpdateService(Dispatcher dispatcher, OrbitSettings settings, Action save, UpdateParts parts)
    {
        (_settings, _save, _parts) = (settings, save, parts);
        _updater = new Updater(ReadVersion(), parts.Source, parts.Clock, parts.Keys, Path.Combine(parts.DataFolder, "updates.json"), parts.Downloads);
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        _timer.Tick += async (_, _) => await OnTimerAsync();
    }

    /// <summary>Raised when anything below changes.</summary>
    public event Action? Changed;

    public bool IsInstalled => _parts.IsInstalled;
    public AvailableUpdate? Available => _updater.Available;
    public bool IsSkipped => _updater.IsSkipped;
    /// <summary>There is a newer version that the user hasn't skipped.</summary>
    public bool HasNews => Available is not null && !IsSkipped;
    public DateTimeOffset? LastChecked => _updater.State.LastChecked;
    public UpdatePhase Phase { get; private set; }
    /// <summary>How much has been downloaded, from 0 to 1.</summary>
    public double Progress { get; private set; }
    /// <summary>Why the last thing the user asked for didn't work, or null.</summary>
    public string? Problem { get; private set; }
    public bool WillInstallOnQuit { get; private set; }
    /// <summary>Whether this copy can install updates itself. Not when run as administrator, because other apps can write to its folders.</summary>
    public bool CanInstallUpdates => IsInstalled && _updater.CanVerify && !_parts.IsElevated;
    public bool CanInstall => CanInstallUpdates && Available is { HasInstaller: true };

    private static SemVersion ReadVersion()
    {
        var text = typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return SemVersion.TryParse(text, out var version) ? version : throw new InvalidOperationException($"{text} isn't a SemVer version.");
    }

    /// <summary>Starts daily checks if the user chose them. Otherwise nothing runs.</summary>
    public void Start()
    {
        if (IsInstalled) Task.Run(_updater.CleanDownloads);
        Schedule(StartupDelay);
    }

    private void Schedule(TimeSpan atLeast)
    {
        _timer.Stop();
        if (!_settings.CheckForUpdates || _closing.IsCancellationRequested) return;
        var wait = _updater.UntilNextCheck();
        if (wait > LongestWait) wait = LongestWait;
        _timer.Interval = wait > atLeast ? wait : atLeast;
        _timer.Start();
    }

    internal async Task OnTimerAsync()
    {
        _timer.Stop();
        if (_updater.UntilNextCheck() == TimeSpan.Zero) await CheckAsync(quiet: true);
        if (MayInstallByItself && Phase == UpdatePhase.Idle && _parts.Clock.Now >= _nextAutomatic)
        {
            _nextAutomatic = _parts.Clock.Now + TimeSpan.FromDays(1); // A download that stops isn't repeated every hour.
            await DownloadAsync(quiet: true);
        }
        // Check again, because the user may have changed their mind during the download.
        if (MayInstallByItself && Phase == UpdatePhase.Ready && !WillInstallOnQuit) Arm(true);
        Schedule(TimeSpan.FromMinutes(1));
    }

    /// <summary>The user wants automatic installs, and hasn't skipped, cancelled or turned down this version.</summary>
    private bool MayInstallByItself => _settings.InstallUpdatesOnQuit && HasNews && !_updater.IsHeld;

    public async Task CheckNowAsync()
    {
        await CheckAsync(quiet: false);
        Schedule(TimeSpan.FromMinutes(1));
    }

    private async Task CheckAsync(bool quiet)
    {
        if (Phase is not (UpdatePhase.Idle or UpdatePhase.Ready)) return;
        Set(UpdatePhase.Checking, null);
        string? problem;
        try
        {
            problem = await Task.Run(() => _updater.CheckAsync(_closing.Token)) switch
            {
                CheckOutcome.Offline => "Orbit couldn’t reach GitHub. Check your connection and try again.",
                CheckOutcome.RateLimited => LimitedMessage,
                CheckOutcome.Failed => "Orbit couldn’t read GitHub’s reply. Try again later.",
                _ => null,
            };
        }
        catch (Exception e) when (!_closing.IsCancellationRequested) { ErrorLog.Write(e); problem = "Orbit couldn’t check for updates."; }
        catch { return; } // Orbit is quitting.
        if (_prepared is not null && !_prepared.Version.Equals(Available?.Version)) Discard();
        Set(_prepared is null ? UpdatePhase.Idle : UpdatePhase.Ready, quiet ? null : problem);
    }

    public void SetDailyChecks(bool on)
    {
        _settings.CheckForUpdates = on;
        if (!on) (_settings.InstallUpdatesOnQuit, WillInstallOnQuit) = (false, false); // It relies on the checks.
        _save();
        Schedule(TimeSpan.FromSeconds(1));
        Changed?.Invoke();
    }

    public void SetInstallOnQuit(bool on)
    {
        _settings.InstallUpdatesOnQuit = on;
        if (on)
        {
            _settings.CheckForUpdates = true;
            _nextAutomatic = default;
            _updater.Hold(null); // Asking for it again includes a version turned down earlier.
        }
        WillInstallOnQuit = on && _prepared is not null;
        _save();
        Schedule(TimeSpan.FromSeconds(1));
        Changed?.Invoke();
    }

    public void Skip(bool skip)
    {
        _updater.Skip(skip);
        if (skip)
        {
            _download?.Cancel();
            Discard(); // Also while a check runs, when an earlier download can be waiting for Orbit to quit.
            if (Phase == UpdatePhase.Ready) Phase = UpdatePhase.Idle;
        }
        Changed?.Invoke();
    }

    public Task DownloadAsync() => DownloadAsync(quiet: false);

    private async Task DownloadAsync(bool quiet)
    {
        if (Phase != UpdatePhase.Idle || !CanInstall) return;
        using var cancel = _download = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var update = Available!;
        Progress = 0;
        Set(UpdatePhase.Downloading, null);
        string? problem = null;
        try { _prepared = await Task.Run(() => _updater.PrepareAsync(update, Environment.OSVersion.Version, new Percent(this), cancel.Token)); }
        catch (OperationCanceledException) { }
        catch (UpdateException e)
        {
            problem = e.Message;
            _updater.Hold(update.Version); // It would be refused again.
        }
        catch (UpdateNotSavedException e) { problem = e.Message; } // Nothing is wrong with the update, so it can be tried again.
        catch (RateLimitedException) { problem = LimitedMessage; }
        catch (HttpRequestException) { problem = "The download stopped. Check your connection and try again."; }
        catch (Exception e) { ErrorLog.Write(e); problem = "Orbit couldn’t download the update."; }
        _download = null;
        if (cancel.IsCancellationRequested) Discard(); // It may have finished just before.
        if (_closing.IsCancellationRequested) return;
        Set(_prepared is null ? UpdatePhase.Idle : UpdatePhase.Ready, quiet ? null : problem);
    }

    /// <summary>Passes on whole percentages, not every small piece that arrives.</summary>
    private sealed class Percent(UpdateService service) : IProgress<double>
    {
        private int _shown;

        public void Report(double value)
        {
            var percent = (int)(value * 100);
            if (percent == _shown) return;
            _shown = percent;
            service._timer.Dispatcher.InvokeAsync(() =>
            {
                service.Progress = value;
                service.Changed?.Invoke();
            }, DispatcherPriority.Background);
        }
    }

    public void CancelDownload()
    {
        if (_download is null) return;
        _download.Cancel();
        _updater.Hold(Available?.Version);
    }

    /// <summary>The user chooses whether the update that is ready goes in when Orbit quits. Saying no lasts for this version.</summary>
    public void InstallOnQuit(bool on)
    {
        _updater.Hold(on ? null : Available?.Version);
        Arm(on);
    }

    private void Arm(bool on)
    {
        WillInstallOnQuit = on && _prepared is not null;
        Changed?.Invoke();
    }

    /// <summary>Starts the installer. True means Orbit should quit now, and the installer opens it again.</summary>
    public async Task<bool> InstallNowAsync()
    {
        if (Phase != UpdatePhase.Ready || _prepared is not { } update) return false;
        (_prepared, WillInstallOnQuit) = (null, false);
        Set(UpdatePhase.Starting, null);
        var problem = await Task.Run(() => TryStart(update, reopen: true));
        if (problem is null) return true;
        update.Delete();
        Set(UpdatePhase.Idle, problem);
        return false;
    }

    /// <summary>Windows is shutting down or signing out, or setup is closing Orbit, so this isn't the time to install. It can wait.</summary>
    public void SessionEnding() => WillInstallOnQuit = false;

    /// <summary>The last thing Orbit does: installs the update if the user asked for that.</summary>
    public void InstallIfWaiting()
    {
        if (_prepared is not { } update) return;
        if (!WillInstallOnQuit || TryStart(update, reopen: false) is not null) update.Delete();
    }

    /// <returns>Null if it started, otherwise what went wrong.</returns>
    private string? TryStart(PreparedUpdate update, bool reopen)
    {
        try
        {
            _updater.Hold(update.Version); // If it fails, it isn't repeated unless the user asks.
            update.Launch(path =>
            {
                var start = new ProcessStartInfo(path)
                {
                    UseShellExecute = false, // Runs exactly this file, with no other program or verb involved.
                    WorkingDirectory = Environment.SystemDirectory,
                    ArgumentList = { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" },
                };
                if (reopen) start.ArgumentList.Add("/RELAUNCH");
                _parts.Start(start);
            });
            return null;
        }
        catch (UpdateException e) { return e.Message; }
        catch (Win32Exception e)
        {
            ErrorLog.Write(e);
            return "Windows didn’t let the update start.";
        }
    }

    private void Discard()
    {
        _prepared?.Delete();
        (_prepared, WillInstallOnQuit) = (null, false);
    }

    private void Set(UpdatePhase phase, string? problem)
    {
        (Phase, Problem) = (phase, problem);
        Changed?.Invoke();
    }

    /// <summary>Stops checks and downloads. An update waiting to install is kept for <see cref="InstallIfWaiting"/>.</summary>
    public void Dispose()
    {
        _timer.Stop();
        _closing.Cancel();
        _parts.Source.Dispose();
    }
}
