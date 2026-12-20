using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows.Threading;
using Orbit.Core.Settings;
using Orbit.Core.Tests;
using Orbit.Core.Updates;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Tests;

/// <summary>When Orbit downloads and starts an update, and above all when it must not. The installer is never really started.</summary>
public sealed class UpdateServiceTests : IDisposable
{
    private const string Newer = "0.1.0-beta.2";
    private static readonly string InstallerAddress = $"{UpdateServer.AssetHost}/{Newer}/{UpdateManifest.InstallerName}?sig=1";
    private readonly TempFolder _folder = new();
    private readonly UpdateServer _server = new();
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
    private readonly List<ProcessStartInfo> _started = [];
    private readonly byte[] _installer = RandomNumberGenerator.GetBytes(200_000);

    public UpdateServiceTests() => _server.Publish(Newer, _installer, _key);

    public void Dispose()
    {
        _server.Dispose();
        _key.Dispose();
        _folder.Dispose();
    }

    private string Downloads => Path.Combine(_folder.Path, "Updates");
    private int Fetches => _server.Requests.Count(r => r.Contains($"Host: {UpdateServer.AssetHost}") && r.Contains(UpdateManifest.InstallerName));
    private void NothingLeft() => Assert.Empty(Directory.Exists(Downloads) ? Directory.GetFileSystemEntries(Downloads) : []);

    private UpdateService Service(bool automatic = false, bool installed = true, bool elevated = false, bool withKey = true)
    {
        var settings = OrbitSettings.Load(Path.Combine(_folder.Path, "settings.json"));
        settings.CheckForUpdates = settings.InstallUpdatesOnQuit = automatic;
        string[] keys = withKey ? [Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo())] : [];
        return new(Dispatcher.CurrentDispatcher, settings, () => { }, new UpdateParts(new UpdateSource(_server.Handler, _clock, TimeSpan.FromSeconds(5)), keys,
            installed, elevated, _folder.Path, Downloads, _clock, _started.Add));
    }

    /// <summary>Runs a test the way the app runs: on one thread with a dispatcher.</summary>
    private static void OnDispatcher(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var frame = new DispatcherFrame();
            async void Run()
            {
                try { await test().WaitAsync(TimeSpan.FromSeconds(60)); }
                catch (Exception e) { failure = e; }
                frame.Continue = false;
            }
            Run();
            Dispatcher.PushFrame(frame);
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    private static void Quit(UpdateService updates)
    {
        updates.Dispose();
        updates.InstallIfWaiting();
    }

    private async Task HourLaterAsync(UpdateService updates)
    {
        _clock.Advance(3_601);
        await updates.OnTimerAsync();
    }

    private async Task<UpdateService> ReadyAsync()
    {
        var updates = Service();
        await updates.CheckNowAsync();
        await updates.DownloadAsync();
        Assert.Equal(UpdatePhase.Ready, updates.Phase);
        return updates;
    }

    [Fact]
    public void AnUpdateIsInstalledOnQuitOnlyWhenAsked() => OnDispatcher(async () =>
    {
        Quit(await ReadyAsync());
        Assert.Empty(_started);
        NothingLeft();

        var updates = await ReadyAsync();
        updates.InstallOnQuit(true);
        Quit(updates);
        Assert.Equal(["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"], Assert.Single(_started).ArgumentList);
        Assert.False(_started[0].UseShellExecute);
    });

    [Fact]
    public void InstallNowStartsOnceAndAsksToBeReopened() => OnDispatcher(async () =>
    {
        var updates = await ReadyAsync();
        var (first, second) = (updates.InstallNowAsync(), updates.InstallNowAsync());
        Assert.True(await first);
        Assert.False(await second);
        Quit(updates);
        Assert.Equal("/RELAUNCH", Assert.Single(_started).ArgumentList[^1]);
    });

    [Fact]
    public void WindowsShuttingDownDropsTheInstall() => OnDispatcher(async () =>
    {
        var updates = await ReadyAsync();
        updates.InstallOnQuit(true);
        updates.SessionEnding();
        Quit(updates);
        Assert.Empty(_started);
        NothingLeft();
    });

    [Theory]
    [InlineData(false, false, true), InlineData(true, true, true), InlineData(true, false, false)]
    public void PortableElevatedOrKeylessCopiesNeverDownload(bool installed, bool elevated, bool withKey) => OnDispatcher(async () =>
    {
        var updates = Service(automatic: true, installed, elevated, withKey);
        await updates.OnTimerAsync();
        Assert.True(updates.HasNews);
        Assert.False(updates.CanInstall);
        await updates.DownloadAsync();
        Quit(updates);
        Assert.Single(_server.Requests);
        Assert.Empty(_started);
    });

    [Fact]
    public void SkippingDuringACheckDropsAnUpdateWaitingForQuit() => OnDispatcher(async () =>
    {
        var updates = await ReadyAsync();
        updates.InstallOnQuit(true);
        var check = updates.CheckNowAsync();
        Assert.Equal(UpdatePhase.Checking, updates.Phase);
        updates.Skip(true);
        await check;
        Assert.Equal(UpdatePhase.Idle, updates.Phase);
        Assert.False(updates.WillInstallOnQuit);
        Quit(updates);
        Assert.Empty(_started);
        NothingLeft();
    });

    [Fact]
    public void SkippingThenQuittingBeforeTheCheckEndsInstallsNothing() => OnDispatcher(async () =>
    {
        var updates = await ReadyAsync();
        updates.InstallOnQuit(true);
        _server.Replies[UpdateServer.Feed] = _server.Replies[UpdateServer.Feed] with { CutAfter = 5, Stall = true };
        _ = updates.CheckNowAsync();
        updates.Skip(true);
        Quit(updates);
        Assert.Empty(_started);
        NothingLeft();
    });

    [Fact]
    public void AutomaticUpdatesAreDownloadedAndWaitForQuit() => OnDispatcher(async () =>
    {
        var updates = Service(automatic: true);
        await updates.OnTimerAsync();
        Assert.True(updates.WillInstallOnQuit);
        await HourLaterAsync(updates);
        Assert.Equal(1, Fetches);
        Quit(updates);
        Assert.Single(_started);

        // Still the older version afterwards, so it didn't work. Orbit doesn't try again by itself.
        updates = Service(automatic: true);
        await HourLaterAsync(updates);
        Assert.Equal(1, Fetches);
        Quit(updates);
    });

    [Fact]
    public void TurningOneDownLastsUntilTheUserAsksOrANewerOneComes() => OnDispatcher(async () =>
    {
        var updates = Service(automatic: true);
        await updates.OnTimerAsync();
        updates.InstallOnQuit(false);
        await HourLaterAsync(updates);
        Assert.False(updates.WillInstallOnQuit);
        Quit(updates);
        Assert.Empty(_started);

        updates = Service(automatic: true);
        await HourLaterAsync(updates);
        Assert.Equal(UpdatePhase.Idle, updates.Phase);
        updates.SetInstallOnQuit(true);
        await updates.OnTimerAsync();
        Assert.True(updates.WillInstallOnQuit);
        updates.InstallOnQuit(false);

        _server.Publish("0.1.0-beta.3", _installer, _key);
        _clock.Advance(86_401);
        await updates.OnTimerAsync();
        Assert.True(updates.WillInstallOnQuit);
        Assert.Equal("0.1.0-beta.3", updates.Available!.Version.ToString());
        updates.SessionEnding();
        Quit(updates);
    });

    [Fact]
    public void ACancelledAutomaticDownloadStaysCancelled() => OnDispatcher(async () =>
    {
        var good = _server.Replies[InstallerAddress];
        _server.Replies[InstallerAddress] = good with { CutAfter = 1_000, Stall = true };
        var updates = Service(automatic: true);
        var tick = updates.OnTimerAsync();
        while (Fetches == 0) await Task.Delay(10);
        updates.CancelDownload();
        await tick;
        _server.Replies[InstallerAddress] = good;
        for (var i = 0; i < 30; i++) await HourLaterAsync(updates);
        Assert.Equal((1, UpdatePhase.Idle), (Fetches, updates.Phase));

        await updates.DownloadAsync(); // The user can still ask.
        Assert.Equal(UpdatePhase.Ready, updates.Phase);
        Quit(updates);
        Assert.Empty(_started);
    });

    [Fact]
    public void ARefusedUpdateIsNotDownloadedAgainByItself() => OnDispatcher(async () =>
    {
        var bad = _installer.ToArray();
        bad[^1] ^= 1;
        _server.File(Newer, UpdateManifest.InstallerName, bad);
        var updates = Service(automatic: true);
        for (var i = 0; i < 30; i++) await HourLaterAsync(updates);
        Assert.Equal(1, Fetches);
        Quit(updates);
        updates = Service(automatic: true);
        await HourLaterAsync(updates);
        Assert.Equal(1, Fetches);
        Quit(updates);
        NothingLeft();
    });

    [Fact]
    public void AnInterruptedOrLimitedDownloadWaitsADay() => OnDispatcher(async () =>
    {
        var good = _server.Replies[InstallerAddress];
        _server.Replies[InstallerAddress] = good with { CutAfter = 1_000 };
        var updates = Service(automatic: true);
        for (var i = 0; i < 23; i++) await HourLaterAsync(updates);
        Assert.Equal(1, Fetches);
        _server.Replies[InstallerAddress] = new(429, [], Headers: ("Retry-After", "86000"));
        for (var i = 0; i < 23; i++) await HourLaterAsync(updates);
        Assert.Equal(2, Fetches);
        _server.Replies[InstallerAddress] = good;
        for (var i = 0; i < 3; i++) await HourLaterAsync(updates);
        Assert.Equal(3, Fetches);
        Assert.True(updates.WillInstallOnQuit);
        updates.SessionEnding();
        Quit(updates);
    });

    [Fact]
    public void AnAutomaticDownloadThatCannotBeSavedIsTriedTheNextDay() => OnDispatcher(async () =>
    {
        int Attempts() => _server.Requests.Count(r => r.Contains($"Host: {UpdateServer.AssetHost}") && r.Contains(UpdateManifest.FileName + "?"));
        File.WriteAllText(Downloads, ""); // A file where the folder should be.
        var updates = Service(automatic: true);
        for (var i = 0; i < 23; i++) await HourLaterAsync(updates);
        Assert.Equal((1, 0, false), (Attempts(), Fetches, updates.WillInstallOnQuit));
        File.Delete(Downloads);
        for (var i = 0; i < 3; i++) await HourLaterAsync(updates);
        Assert.Equal((2, 1, true), (Attempts(), Fetches, updates.WillInstallOnQuit));
        updates.SessionEnding();
        Quit(updates);

        File.Delete(Path.Combine(_folder.Path, "updates.json"));
        Directory.Delete(Downloads);
        File.WriteAllText(Downloads, "");
        updates = Service();
        await updates.CheckNowAsync();
        await updates.DownloadAsync();
        Assert.Contains("couldn’t save", updates.Problem); // Someone who asks is told why.
        Quit(updates);
    });

    [Fact]
    public void DailyChecksAreOffUntilChosen() => OnDispatcher(async () =>
    {
        var updates = Service();
        updates.Start();
        await Task.Delay(100);
        Assert.Empty(_server.Requests);
        Assert.False(new OrbitSettings().CheckForUpdates);
        Assert.False(new OrbitSettings().InstallUpdatesOnQuit);
        Quit(updates);
    });
}
