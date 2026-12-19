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

/// <summary>Runs update checks when the user wants them, and hands a verified installer over. Use it from the window's thread.</summary>
public sealed class UpdateService : IDisposable
{
    private const string LimitedMessage = "GitHub is limiting requests for now. Try again later.";
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(1); // So a changed clock is noticed.

    private readonly OrbitSettings _settings;
    private readonly Action _save;
    private readonly UpdateSource _source;
    private readonly Updater _updater;
    private readonly DispatcherTimer _timer;
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _download;
    private PreparedUpdate? _prepared;

    public UpdateService(Dispatcher dispatcher, OrbitSettings settings, Action save)
    {
        (_settings, _save) = (settings, save);
        var keys = UpdateKeys.Production;
        IsInstalled = InstalledCopy.IsInstalled;
        _source = new UpdateSource(SystemClock.Instance);
#if DEBUG
        if (UpdateTestServer.FromEnvironment() is { } test) (_source, keys, IsInstalled) = (test.Source, test.Keys, test.Installed);
#endif
        var data = Path.GetDirectoryName(settings.Path ?? OrbitSettings.DefaultPath)!;
        _updater = new Updater(ReadVersion(), _source, SystemClock.Instance, keys, Path.Combine(data, "updates.json"), DownloadFolder(data));
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        _timer.Tick += async (_, _) => await OnTimerAsync();
    }

    /// <summary>Raised when anything below changes.</summary>
    public event Action? Changed;

    public bool IsInstalled { get; }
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
    public bool CanInstallUpdates => IsInstalled && _updater.CanVerify && !Environment.IsPrivilegedProcess;
    public bool CanInstall => CanInstallUpdates && Available is { HasInstaller: true };

    private static SemVersion ReadVersion()
    {
        var text = typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return SemVersion.TryParse(text, out var version) ? version : throw new InvalidOperationException($"{text} isn't a SemVer version.");
    }

    /// <summary>Installers are large, so they stay out of the roaming settings folder.</summary>
    private static string DownloadFolder(string data) => Path.Combine(
        Environment.GetEnvironmentVariable("ORBIT_DATA_DIR") is { Length: > 0 } ? data
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YQ Software Solutions", "Orbit"), "Updates");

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

    private async Task OnTimerAsync()
    {
        _timer.Stop();
        if (_updater.UntilNextCheck() == TimeSpan.Zero) await CheckAsync(quiet: true);
        // A failed install isn't downloaded again every day. The user can still try it.
        if (_settings.InstallUpdatesOnQuit && HasNews && _updater.State.AttemptedVersion != Available!.Version.ToString())
        {
            await DownloadAsync(quiet: true);
            if (Phase == UpdatePhase.Ready && _settings.InstallUpdatesOnQuit) InstallOnQuit(true);
        }
        Schedule(TimeSpan.FromMinutes(1));
    }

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
        if (on) _settings.CheckForUpdates = true;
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
            if (Phase == UpdatePhase.Ready)
            {
                Discard();
                Phase = UpdatePhase.Idle;
            }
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
        catch (UpdateException e) { problem = e.Message; }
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

    public void CancelDownload() => _download?.Cancel();

    /// <summary>Chooses whether the update that is ready goes in when Orbit quits.</summary>
    public void InstallOnQuit(bool on)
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

    /// <summary>Windows is shutting down or signing out, which would interrupt an install. It can wait.</summary>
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
            _updater.RecordAttempt(update.Version);
            update.Launch(path =>
            {
                var start = new ProcessStartInfo(path)
                {
                    UseShellExecute = false, // Runs exactly this file, with no other program or verb involved.
                    WorkingDirectory = Environment.SystemDirectory,
                    ArgumentList = { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" },
                };
                if (reopen) start.ArgumentList.Add("/RELAUNCH");
                using var process = Process.Start(start);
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
        _source.Dispose();
    }
}
