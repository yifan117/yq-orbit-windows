using Orbit.Core.Devices;

namespace Orbit.Core.Tests;

public class LiveFeedTests
{
    private readonly Queue<Action> _background = new();
    private readonly List<string> _log = [];
    private long _now = 1_000;
    private Func<string> _read = () => "reading";

    private LiveFeed<string> Feed(double seconds = 1) =>
        new(() => { _log.Add("read"); return _read(); }, TimeSpan.FromSeconds(seconds), work => work(), () => _now, _background.Enqueue);

    private void Work() => _background.Dequeue()();

    [Fact]
    public void ReadsWhileOpenAndStopsWhenClosed()
    {
        var feed = Feed();
        feed.Tick();
        Assert.Empty(_background); // Nothing before the page opens.
        feed.Start();
        Work();
        Assert.Equal("reading", feed.Latest);
        _now += 300;
        feed.Tick();
        Assert.Empty(_background); // Other changes in Orbit also refresh the page.
        _now += 600;
        feed.Tick();
        Work();
        feed.Stop();
        _now += 60_000;
        feed.Tick();
        Assert.Empty(_background);
        Assert.Equal(["read", "read"], _log);
    }

    [Fact]
    public void AReadThatHangsHoldsUpNothingElse()
    {
        var feed = Feed();
        var raised = 0;
        feed.Changed += () => raised++;
        feed.Start();
        for (var i = 0; i < 100; i++)
        {
            _now += 1000;
            feed.Tick();
            if (i % 10 == 0) { feed.Stop(); feed.Start(); }
        }
        Assert.Single(_background); // One thread at most, however long it takes.
        Assert.True(feed.Slow);
        Assert.True(raised > 0);
        Work();
        Assert.False(feed.Slow);
        Work(); // The one asked for when the page was opened again.
        Assert.Empty(_background);
    }

    [Fact]
    public void AFailureKeepsTheLastReadingAndTriesAgain()
    {
        var feed = Feed();
        feed.Start();
        Work();
        _read = () => throw new InvalidOperationException("Name of a device");
        _now += 1000;
        feed.Tick();
        Work();
        Assert.True(feed.Failed);
        Assert.Equal("reading", feed.Latest);
        _read = () => "better";
        _now += 1000;
        feed.Tick();
        Work();
        Assert.False(feed.Failed);
        Assert.Equal("better", feed.Latest);
    }

    [Fact]
    public void DraggingSendsOnlyTheNewestLevel()
    {
        var feed = Feed();
        feed.Start();
        Work();
        _log.Clear();
        foreach (var level in new[] { 1, 2, 3, 4 }) feed.Do("volume", () => _log.Add($"set {level}"), "failed");
        Assert.True(feed.Changing);
        Work();
        Work();
        Assert.False(feed.Changing);
        Assert.Empty(_background);
        Assert.Equal(["set 1", "read", "set 4", "read"], _log);
    }

    [Fact]
    public void AChangeStillHappensAfterThePageCloses()
    {
        var feed = Feed();
        feed.Start();
        feed.Do("mute", () => _log.Add("mute"), "failed");
        feed.Stop();
        Work();
        Work();
        Assert.Empty(_background);
        Assert.Equal(["read", "mute"], _log); // It doesn't read again for a page nobody can see.
    }

    [Fact]
    public void AChangeThatWaitedTooLongIsDropped()
    {
        var feed = Feed();
        feed.Start();
        feed.Do("mute", () => _log.Add("unmute"), "failed");
        _now += LiveFeed<string>.PatienceMs;
        Work();
        Work();
        Assert.DoesNotContain("unmute", _log);
        Assert.Contains("took too long", feed.Problem);
    }

    [Fact]
    public void AFailedChangeSaysSoUntilOneWorks()
    {
        var feed = Feed();
        feed.Start();
        Work();
        feed.Do("mute", () => throw new UnauthorizedAccessException(), "Couldn’t mute it.");
        Work();
        Assert.Equal("Couldn’t mute it.", feed.Problem);
        _now += 1000;
        feed.Tick();
        Work();
        Assert.Equal("Couldn’t mute it.", feed.Problem); // An ordinary read doesn't hide it.
        feed.Do("mute", () => { }, "Couldn’t mute it.");
        Work();
        Assert.Equal("", feed.Problem);
    }
}

public class SystemUseTests
{
    private const ulong Gb = 1UL << 30;

    private static SystemReading At(long ms, ulong idle = 0, ulong total = 0, Traffic? disk = null, Dictionary<ulong, Traffic>? network = null) =>
        new(ms, (idle, total), null, disk, null, network, null);

    [Fact]
    public void WorksOutUseFromTwoReadings()
    {
        var use = SystemUse.Between(
            At(1000, 100, 200, new(1000, 0), new() { [1] = new(10, 20) }),
            At(3000, 175, 300, new(5000, 200), new() { [1] = new(2010, 220) }));
        Assert.Equal(25, use.Cpu!.Value, 6);
        Assert.Equal(new Traffic(2000, 100), use.Disk);
        Assert.Equal(new Traffic(1000, 100), use.Network);
    }

    [Fact]
    public void TheFirstReadingAndOneAfterSleepShowNothing()
    {
        var before = At(1000, 1, 2, new(1, 1), new() { [1] = new(1, 1) });
        var after = At(1000 + SystemUse.LongestGapMs + 1, 2, 4, new(9, 9), new() { [1] = new(9, 9) });
        Assert.Equal(SystemUse.None, SystemUse.Between(null, before));
        Assert.Equal(SystemUse.None, SystemUse.Between(before, after));
        Assert.Equal(SystemUse.None, SystemUse.Between(before, before));
        Assert.Equal(SystemUse.None, SystemUse.Between(after, before));
    }

    [Fact]
    public void TotalsThatGoBackwardsAreSkipped()
    {
        var use = SystemUse.Between(
            At(1000, 50, 100, new(1000, 1000), new() { [1] = new(1000, 1000) }),
            At(2000, 40, 90, new(10, 2000), new() { [1] = new(10, 2000) }));
        Assert.Equal(SystemUse.None, use);
    }

    [Fact]
    public void AnAdapterThatJustConnectedDoesNotCountItsOldTraffic()
    {
        var use = SystemUse.Between(
            At(1000, network: new() { [1] = new(100, 100), [2] = new(5, 5) }),
            At(2000, network: new() { [1] = new(150, 110), [3] = new(9_000_000, 9_000_000) }));
        Assert.Equal(new Traffic(50, 10), use.Network);
        Assert.Null(SystemUse.Between(At(1000, network: []), At(2000, network: new() { [3] = new(9, 9) })).Network);
    }

    [Fact]
    public void TwoAdaptersForOneConnectionCountOnce()
    {
        // As on a virtual machine with accelerated networking. The last two have no address, so they stay apart.
        var totals = NetworkAdapter.Totals([new(9, 0xAB, new(223, 3)), new(4, 0xAB, new(217, 3)), new(5, 0xCD, new(1, 1)), new(6, 0, new(2, 2)), new(7, 0, new(2, 2))]);
        Assert.Equal(new ulong[] { 4, 5, 6, 7 }, totals.Keys.Order());
        Assert.Equal(new Traffic(217, 3), totals[4]);
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(999, "999 bytes")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1023 * 1024, "1 MB")]
    [InlineData(12_884_901_888, "12 GB")]
    [InlineData(ulong.MaxValue, "16 EB")]
    public void SizesReadLikeWindows(ulong bytes, string text) => Assert.Equal(text, ByteText.Size(bytes).Replace(',', '.'));

    [Theory]
    [InlineData(0, "0 KB/s")]
    [InlineData(3, "Under 1 KB/s")]
    [InlineData(2048, "2 KB/s")]
    public void SpeedsDoNotJumpBetweenBytesAndKilobytes(ulong bytes, string text) => Assert.Equal(text, ByteText.Rate(bytes));

    [Fact]
    public void BatteryLevelsWindowsDoesNotKnowAreUnknown()
    {
        Assert.Null(BatteryState.From(1, 128, 255, uint.MaxValue)); // A desktop PC.
        Assert.Null(BatteryState.From(255, 255, 255, uint.MaxValue));
        var unknown = BatteryState.From(0, 1, 255, uint.MaxValue)!;
        Assert.Null(unknown.Percent);
        Assert.Equal(("Level unknown", "On battery"), (unknown.Level, unknown.State));
        Assert.Equal(("0%", "About 1 h 5 min left"), Words(BatteryState.From(0, 4, 0, 3900)!));
        Assert.Equal(("50%", "Charging"), Words(BatteryState.From(1, 8, 50, 3900)!));
        Assert.Equal(("100%", "Plugged in"), Words(BatteryState.From(1, 1, 100, uint.MaxValue)!));

        static (string, string) Words(BatteryState b) => (b.Level, b.State);
    }
}

public class DeviceListTests
{
    [Fact]
    public void ADeviceListedTwiceIsShownOnceWithTheLevelThatIsKnown()
    {
        var merged = ConnectedDevice.Merge([new("a", "Zed", false, 40), new("B", "Mouse", true, null), new("b", "Mouse", true, 0), new("c", "Amp", true, 200)]);
        Assert.Equal([("Amp", true, null), ("Mouse", true, 0), ("Zed", false, 40)], merged.Select(d => (d.Name, d.Bluetooth, d.Battery)));
    }

    [Theory]
    [InlineData(null, "Fallback")]
    [InlineData(" \u200B\r\n ", "Fallback")]
    [InlineData("Sam\u202Egnp.exe\nsecond", "Samgnp.exe second")]
    [InlineData("Écouteurs 🎧", "Écouteurs 🎧")]
    public void NamesAreCleaned(string? name, string shown) => Assert.Equal(shown, DeviceName.Clean(name, "Fallback"));

    [Fact]
    public void LongNamesAreCutBetweenCharacters()
    {
        var clean = DeviceName.Clean("a" + string.Concat(Enumerable.Repeat("🎧", 5000)), "Fallback");
        Assert.True(clean.Length <= DeviceName.MaxLength);
        Assert.False(char.IsHighSurrogate(clean[^1]));
    }

    [Fact]
    public void TheDeviceInUseComesFirst()
    {
        AudioDevice Mic(string name, bool main = false, bool calls = false, bool? muted = true) => new(name, name, true, main, calls, 1, muted);
        var reading = new AudioReading([Mic("A"), Mic("B", calls: true), Mic("C", main: true), new("S", "S", false, true, true, null, null)]);
        Assert.Equal(["C", "B", "A"], reading.Of(input: true).Select(d => d.Name));
        Assert.True(reading.EveryMicrophoneMuted);
        Assert.False(new AudioReading([Mic("A"), Mic("B", muted: null)]).EveryMicrophoneMuted);
        Assert.False(new AudioReading([]).EveryMicrophoneMuted);
        Assert.Null(AudioDevice.Level(double.NaN));
        Assert.Equal(1, AudioDevice.Level(7));
    }
}
