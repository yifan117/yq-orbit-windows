using System.Security.Cryptography;
using System.Text;
using Orbit.Core.Updates;

namespace Orbit.Core.Tests;

/// <summary>Whole updates, from the check to the moment an installer would start, against a server on this PC.</summary>
public sealed class UpdateFlowTests : IDisposable
{
    private static readonly Version Windows10 = new(10, 0, 19045);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "orbit-update-tests-" + Guid.NewGuid().ToString("N"));
    private readonly UpdateServer _server = new();
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
    private readonly byte[] _installer = RandomNumberGenerator.GetBytes(300_000);
    private UpdateSource _source;

    public UpdateFlowTests() => _source = Source(15); // Plenty, because a busy build computer can take a second to answer.

    private UpdateSource Source(double stall) => new(_server.Handler, _clock, TimeSpan.FromSeconds(stall));

    /// <summary>For tests where the server stops answering, so they don't take long.</summary>
    private void GiveUpAfter(double seconds)
    {
        _source.Dispose();
        _source = Source(seconds);
    }

    public void Dispose()
    {
        _source.Dispose();
        _server.Dispose();
        _key.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private string StatePath => Path.Combine(_folder, "updates.json");
    private string Downloads => Path.Combine(_folder, "Updates");

    private Updater Updater(string current = "0.1.0-beta.1", bool withKey = true)
    {
        Assert.True(SemVersion.TryParse(current, out var version));
        return new(version, _source, _clock, withKey ? [Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo())] : [], StatePath, Downloads);
    }

    private async Task<PreparedUpdate> PrepareAsync(Updater? updater = null)
    {
        updater ??= Updater();
        Assert.Equal(CheckOutcome.Available, await updater.CheckAsync(default));
        return await updater.PrepareAsync(updater.Available!, Windows10, null, default);
    }

    private async Task RefusedAsync(Updater? updater = null)
    {
        await Assert.ThrowsAsync<UpdateException>(() => PrepareAsync(updater));
        NothingLeft();
    }

    private void NothingLeft() => Assert.Empty(Directory.Exists(Downloads) ? Directory.GetFileSystemEntries(Downloads) : []);

    [Fact]
    public async Task AGoodUpdateIsFoundDownloadedAndStarted()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var updater = Updater();
        Assert.Equal(CheckOutcome.Available, await updater.CheckAsync(default));
        Assert.Equal("New\n\n• Faster music", updater.Available!.Notes);
        Assert.True(updater.Available.HasInstaller);

        double progress = 0;
        var prepared = await updater.PrepareAsync(updater.Available, Windows10, new Progress(p => progress = p), default);
        Assert.Equal(1, progress);
        byte[]? started = null;
        prepared.Launch(path =>
        {
            started = File.ReadAllBytes(path);
            Assert.Equal(UpdateManifest.InstallerName, Path.GetFileName(path));
            if (OperatingSystem.IsWindows())
            {
                // Nothing can swap the file between the check and the start.
                Assert.ThrowsAny<IOException>(() => File.WriteAllText(path, "evil"));
                Assert.ThrowsAny<IOException>(() => File.Delete(path));
                Assert.ThrowsAny<IOException>(() => File.Move(path, path + ".old"));
                Assert.ThrowsAny<IOException>(() => Directory.Move(Path.GetDirectoryName(path)!, Downloads + "-moved"));
            }
        });
        Assert.Equal(_installer, started);

        updater.CleanDownloads();
        NothingLeft();
    }

    [Fact]
    public async Task ARealProgramStartsWhileItsFileIsHeld()
    {
        if (!OperatingSystem.IsWindows()) return;
        var program = File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "HOSTNAME.EXE"));
        _server.Publish("0.1.0-beta.2", program, _key);
        var prepared = await PrepareAsync();
        System.Diagnostics.Process? process = null;
        prepared.Launch(path => process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true }));
        using (process)
        {
            var output = await process!.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            Assert.Equal(Environment.MachineName, output.Trim(), ignoreCase: true);
        }
    }

    private sealed class Progress(Action<double> action) : IProgress<double>
    {
        public void Report(double value) => action(value);
    }

    [Fact]
    public async Task RequestsSayNothingAboutTheUserOrTheirVersion()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        await PrepareAsync();
        Assert.Equal(7, _server.Requests.Count);
        Assert.All(_server.Requests, request =>
        {
            var names = request.Split("\r\n").Skip(1).Where(l => l.Length > 0).Select(l => l.Split(':')[0]).Order();
            Assert.Equal(["Host", "User-Agent"], names);
            Assert.Contains("User-Agent: Orbit-for-Windows\r\n", request);
            Assert.DoesNotContain("beta.1", request);
        });
    }

    [Fact]
    public async Task WithoutAKeyNothingIsDownloaded()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        await RefusedAsync(Updater(withKey: false));
        Assert.Single(_server.Requests); // The check still works.
    }

    [Fact]
    public async Task ABadSignatureIsRefusedBeforeTheInstallerIsFetched()
    {
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _server.Publish("0.1.0-beta.2", _installer, stranger);
        await RefusedAsync();
        Assert.DoesNotContain(_server.Requests, r => r.Contains(UpdateManifest.InstallerName));
    }

    [Fact]
    public async Task ATamperedInstallerIsDeleted()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var tampered = _installer.ToArray();
        tampered[^1] ^= 1;
        _server.File("0.1.0-beta.2", UpdateManifest.InstallerName, tampered);
        await RefusedAsync();
    }

    [Theory]
    [InlineData(-1), InlineData(1)]
    public async Task AnInstallerOfTheWrongSizeIsRefused(int difference)
    {
        _server.Publish("0.1.0-beta.2", _installer, _key, m => m with { Size = m.Size + difference });
        await RefusedAsync();
    }

    [Fact]
    public async Task ReplacingAFileAfterTheDownloadStopsTheInstall()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var prepared = await PrepareAsync();
        void Refused() => Assert.Throws<UpdateException>(() => prepared.Launch(_ => Assert.Fail("It started.")));

        var library = Path.Combine(Path.GetDirectoryName(prepared.FilePath)!, "version.dll");
        File.WriteAllText(library, "evil");
        Refused();
        File.Delete(library);

        var swapped = _installer.ToArray();
        swapped[0] ^= 1;
        File.WriteAllBytes(prepared.FilePath, swapped);
        Refused();
        File.Delete(prepared.FilePath);
        Refused();
    }

    [Fact]
    public async Task ADowngradeIsNeverOffered()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var updater = Updater("0.1.0-beta.3");
        Assert.Equal(CheckOutcome.UpToDate, await updater.CheckAsync(default));
        Assert.Null(updater.Available);
    }

    [Fact]
    public async Task AnOldManifestUnderANewReleaseIsRefused()
    {
        _server.Publish("0.1.0-beta.3", _installer, _key, m => m with { Version = "0.1.0-beta.2" });
        await RefusedAsync();
    }

    [Fact]
    public async Task AnOlderSignedUpdateIsRefusedOnceANewerOneWasSeen()
    {
        _server.Publish("0.1.0-beta.3", _installer, _key);
        (await PrepareAsync()).Delete();
        _server.Publish("0.1.0-beta.2", _installer, _key); // The newer release has vanished.
        await RefusedAsync();
    }

    [Fact]
    public async Task ACutOffDownloadIsDeletedAndCanBeTriedAgain()
    {
        GiveUpAfter(3);
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var address = $"{UpdateServer.AssetHost}/0.1.0-beta.2/{UpdateManifest.InstallerName}?sig=1";
        var good = _server.Replies[address];
        var updater = Updater();

        _server.Replies[address] = good with { CutAfter = 100_000 };
        await Assert.ThrowsAsync<HttpRequestException>(() => PrepareAsync(updater));
        NothingLeft();
        _server.Replies[address] = good with { CutAfter = 100_000, Stall = true };
        await Assert.ThrowsAsync<HttpRequestException>(() => PrepareAsync(updater));
        NothingLeft();

        _server.Replies[address] = good;
        Assert.Equal(_installer, File.ReadAllBytes((await PrepareAsync(updater)).FilePath));
    }

    [Fact]
    public async Task CancellingADownloadLeavesNothingBehind()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var updater = Updater();
        await updater.CheckAsync(default);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => updater.PrepareAsync(updater.Available!, Windows10, new Progress(_ => cancel.Cancel()), cancel.Token));
        NothingLeft();
    }

    [Theory]
    [InlineData("https://example.com/setup.exe"), InlineData("http://github.com/setup.exe"), InlineData("https://github.com:8443/x")]
    [InlineData("file:///C:/Windows/System32/cmd.exe"), InlineData("//example.com/x")]
    public async Task RedirectsElsewhereAreRefused(string target)
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        _server.Replies[UpdateServer.Asset("0.1.0-beta.2", UpdateManifest.InstallerName)] = new(302, [], Headers: ("Location", target));
        await RefusedAsync();
    }

    [Theory]
    [InlineData("//[bad"), InlineData("//"), InlineData("https://["), InlineData("https://github.com:99999/x"), InlineData("https://a..b/x")]
    public async Task AMalformedRedirectIsAFailureThatWaits(string target)
    {
        _server.Replies[UpdateServer.Feed] = new(302, [], Headers: ("Location", target));
        var updater = Updater();
        Assert.Equal(CheckOutcome.Failed, await updater.CheckAsync(default));
        Assert.Equal(TimeSpan.FromHours(1), updater.UntilNextCheck());
    }

    [Fact]
    public async Task AReplyThatTricklesInIsCutOff()
    {
        GiveUpAfter(1);
        _server.Replies[UpdateServer.Feed] = new(200, new byte[10_000], Drip: true);
        Assert.Equal(CheckOutcome.Offline, await Updater().CheckAsync(default).WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task ALimitOnDownloadsIsKeptToo()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        _server.Replies[$"{UpdateServer.AssetHost}/0.1.0-beta.2/{UpdateManifest.InstallerName}?sig=1"] = new(429, [], Headers: ("Retry-After", "7200"));
        var updater = Updater();
        await Assert.ThrowsAsync<RateLimitedException>(() => PrepareAsync(updater));
        var requests = _server.Requests.Count;
        await Assert.ThrowsAsync<RateLimitedException>(() => updater.PrepareAsync(updater.Available!, Windows10, null, default));
        Assert.Equal(requests, _server.Requests.Count);
        NothingLeft();
    }

    [Fact]
    public async Task RedirectingTheFolderDuringALaunchChangesNothing()
    {
        if (!OperatingSystem.IsWindows()) return;
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var prepared = await PrepareAsync();
        var (real, other) = (Downloads + "-real", Downloads + "-other");
        Directory.Move(Downloads, real);
        var copy = Path.Combine(other, Path.GetRelativePath(Downloads, prepared.FilePath));
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllText(copy, "evil");
        Junction(Downloads, real);
        byte[]? started = null;
        prepared.Launch(path =>
        {
            Directory.Delete(Downloads);
            Junction(Downloads, other);
            Assert.Equal("evil", File.ReadAllText(prepared.FilePath));
            started = File.ReadAllBytes(path);
        });
        Directory.Delete(Downloads);
        Assert.Equal(_installer, started);
    }

    private static void Junction(string from, string to)
    {
        using var make = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            ArgumentList = { "/d", "/c", "mklink", "/J", from, to }, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
        })!;
        make.WaitForExit();
        Assert.Equal(0, make.ExitCode);
    }

    [Fact]
    public async Task EndlessRedirectsStop()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var address = UpdateServer.Asset("0.1.0-beta.2", UpdateManifest.FileName);
        _server.Replies[address] = new(302, [], Headers: ("Location", "https://" + address));
        await Assert.ThrowsAsync<HttpRequestException>(() => PrepareAsync());
        NothingLeft();
        Assert.Equal(5, _server.Requests.Count); // The check, then the first address and three redirects.
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task AGoodListThatIsTooBigIsRefused(bool noLength)
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var list = _server.Replies[UpdateServer.Feed].Body;
        _server.Replies[UpdateServer.Feed] = new(200, [.. list, .. Enumerable.Repeat((byte)' ', 5 * 1024 * 1024)], NoLength: noLength);
        Assert.Equal(CheckOutcome.Failed, await Updater().CheckAsync(default));
    }

    [Theory]
    [InlineData(-1), InlineData(1)]
    public async Task TheSizeIsCheckedWhenTheServerDoesNotGiveIt(int difference)
    {
        _server.Publish("0.1.0-beta.2", _installer, _key, m => m with { Size = m.Size + difference });
        var address = $"{UpdateServer.AssetHost}/0.1.0-beta.2/{UpdateManifest.InstallerName}?sig=1";
        _server.Replies[address] = _server.Replies[address] with { NoLength = true };
        await RefusedAsync();
    }

    [Fact]
    public async Task AnOversizedInstallerStopsAtItsSignedSize()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        _server.Replies[$"{UpdateServer.AssetHost}/0.1.0-beta.2/{UpdateManifest.InstallerName}?sig=1"] =
            new(200, [.. _installer, .. new byte[20_000_000]], NoLength: true);
        var updater = Updater();
        await updater.CheckAsync(default);
        double written = 0;
        await Assert.ThrowsAsync<UpdateException>(() => updater.PrepareAsync(updater.Available!, Windows10, new Progress(p => written = p), default));
        Assert.InRange(written, 0, 1); // Nothing past the signed size reached the drive.
        NothingLeft();
    }

    [Fact]
    public async Task ADownloadThatNeverAnswersIsGivenUp()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        GiveUpAfter(2);
        _server.Replies[$"{UpdateServer.AssetHost}/0.1.0-beta.2/{UpdateManifest.InstallerName}?sig=1"] = new(200, _installer, Silent: true);
        await Assert.ThrowsAsync<HttpRequestException>(() => PrepareAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        NothingLeft();
    }

    [Fact]
    public async Task LinkedFoldersAreNeverUsedOrCleaned()
    {
        if (!OperatingSystem.IsWindows()) return;
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var name = Guid.NewGuid().ToString("N");
        var elsewhere = Path.Combine(_folder, "elsewhere");
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(elsewhere, name)).FullName, UpdateManifest.InstallerName);
        File.WriteAllText(file, "keep");

        Junction(Downloads, elsewhere); // The whole folder points elsewhere.
        Updater().CleanDownloads();
        await Assert.ThrowsAsync<UpdateException>(() => PrepareAsync());
        Assert.Equal([file], Directory.GetFiles(elsewhere, "*", SearchOption.AllDirectories));
        Directory.Delete(Downloads);

        Directory.CreateDirectory(Downloads); // One download folder does.
        var link = Path.Combine(Downloads, name);
        Junction(link, Path.GetDirectoryName(file)!);
        Updater().CleanDownloads();
        Assert.True(File.Exists(file));
        Directory.Delete(link);
    }

    [Fact]
    public async Task HugeRepliesAreRefused()
    {
        _server.Replies[UpdateServer.Feed] = new(200, new byte[5 * 1024 * 1024]);
        Assert.Equal(CheckOutcome.Failed, await Updater().CheckAsync(default));
        _server.Publish("0.1.0-beta.2", _installer, _key);
        _server.File("0.1.0-beta.2", UpdateManifest.FileName, new byte[UpdateManifest.MaxBytes + 1]);
        await RefusedAsync();
    }

    [Fact]
    public async Task OfflineChecksKeepWhatIsKnownAndRetryLater()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var updater = Updater();
        await updater.CheckAsync(default);
        var checkedAt = updater.State.LastChecked;
        Assert.Equal(TimeSpan.FromDays(1), updater.UntilNextCheck());

        _server.Dispose();
        _clock.Advance(2 * 86_400);
        Assert.Equal(TimeSpan.Zero, updater.UntilNextCheck());
        Assert.Equal(CheckOutcome.Offline, await updater.CheckAsync(default));
        Assert.Equal(checkedAt, updater.State.LastChecked);
        Assert.NotNull(updater.Available);
        Assert.Equal(TimeSpan.FromHours(1), updater.UntilNextCheck());
        await Assert.ThrowsAsync<HttpRequestException>(() => updater.PrepareAsync(updater.Available!, Windows10, null, default));
        NothingLeft();
    }

    [Fact]
    public async Task RateLimitsAreKeptEvenWhenAskedAgain()
    {
        _server.Replies[UpdateServer.Feed] = new(403, [], Headers: [("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", _clock.Now.AddMinutes(20).ToUnixTimeSeconds().ToString())]);
        var updater = Updater();
        Assert.Equal(CheckOutcome.RateLimited, await updater.CheckAsync(default));
        Assert.Equal(CheckOutcome.RateLimited, await updater.CheckAsync(default));
        Assert.Single(_server.Requests);
        Assert.InRange(updater.UntilNextCheck(), TimeSpan.FromMinutes(19), TimeSpan.FromMinutes(20));
        _clock.Advance(21 * 60);
        _server.Publish("0.1.0-beta.2", _installer, _key);
        Assert.Equal(CheckOutcome.Available, await updater.CheckAsync(default));

        _server.Replies[UpdateServer.Feed] = new(429, [], Headers: ("Retry-After", "99999999"));
        Assert.Equal(CheckOutcome.RateLimited, await updater.CheckAsync(default));
        Assert.InRange(updater.UntilNextCheck(), TimeSpan.FromHours(23), TimeSpan.FromDays(1));
    }

    [Theory]
    [InlineData(404), InlineData(500), InlineData(403), InlineData(200)]
    public async Task OddRepliesAreAQuietFailure(int status)
    {
        _server.Replies[UpdateServer.Feed] = new(status, Encoding.UTF8.GetBytes("<html>"));
        Assert.Equal(CheckOutcome.Failed, await Updater().CheckAsync(default));
    }

    [Fact]
    public async Task TheOfferAndASkipAreRemembered()
    {
        _server.Publish("0.1.0-beta.2", _installer, _key);
        var updater = Updater();
        await updater.CheckAsync(default);
        Assert.False(updater.IsSkipped);
        updater.Skip(true);

        var restarted = Updater();
        Assert.True(restarted.IsSkipped);
        Assert.Equal("New\n\n• Faster music", restarted.Available!.Notes);
        Assert.Null(Updater("0.1.0-beta.2").Available); // The user has updated since.

        _server.Publish("0.1.0-beta.3", _installer, _key);
        await restarted.CheckAsync(default);
        Assert.False(restarted.IsSkipped); // Only the one version was skipped.
        restarted.Skip(true);
        restarted.Skip(false);
        Assert.False(restarted.IsSkipped);
    }

    [Fact]
    public void ADamagedOrEditedStateFileIsHarmless()
    {
        Directory.CreateDirectory(_folder);
        foreach (var text in new[] { "", "{", "null", "[]", """{"LastChecked":"soon"}""", new string(' ', 200_000) })
        {
            File.WriteAllText(StatePath, text);
            Assert.Null(Updater().Available);
        }
        File.WriteAllText(StatePath, """{"AvailableVersion":"0.2.0"}""" + new string(' ', 200_000));
        Assert.Null(Updater().Available);
        File.WriteAllText(StatePath, """{"AvailableVersion":"../../x","LastChecked":"2999-01-01T00:00:00Z"}""");
        Assert.Null(Updater().Available);
        Assert.Equal(TimeSpan.Zero, Updater().UntilNextCheck());
    }

    [Fact]
    public void CleaningUpOnlyTouchesOrbitsOwnDownloads()
    {
        var mine = Directory.CreateDirectory(Path.Combine(Downloads, Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(mine, UpdateManifest.InstallerName), "");
        var withOther = Directory.CreateDirectory(Path.Combine(Downloads, Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(withOther, "notes.txt"), "keep");
        var other = Directory.CreateDirectory(Path.Combine(Downloads, "photos")).FullName;
        File.WriteAllText(Path.Combine(other, UpdateManifest.InstallerName), "keep");
        Updater().CleanDownloads();
        Assert.False(Directory.Exists(mine));
        Assert.True(File.Exists(Path.Combine(withOther, "notes.txt")));
        Assert.True(File.Exists(Path.Combine(other, UpdateManifest.InstallerName)));
    }
}
