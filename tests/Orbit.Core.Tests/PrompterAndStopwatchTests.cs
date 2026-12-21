using Orbit.Core.Settings;
using Orbit.Core.Tools;

namespace Orbit.Core.Tests;

public class PrompterTests
{
    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    private static PrompterScroll Ready(double speed = 20)
    {
        var scroll = new PrompterScroll(speed);
        scroll.Measure(1000, 200);
        return scroll;
    }

    private static double Play(PrompterScroll scroll, double from, double seconds)
    {
        for (var i = 1; i <= Math.Round(seconds * 10); i++) scroll.Advance(At(from + i / 10.0));
        return from + seconds;
    }

    [Fact]
    public void ScrollsAtItsSpeedAndStopsAtTheEnd()
    {
        var scroll = Ready();
        Assert.Equal(800, scroll.Limit);
        scroll.Start(At(5));
        var now = Play(scroll, 5, 10);
        Assert.Equal(200, scroll.Offset, 6);
        scroll.Speed = 40; // Keeps the place.
        Assert.Equal(200, scroll.Offset, 6);
        now = Play(scroll, now, 5);
        Assert.Equal(400, scroll.Offset, 6);
        scroll.Pause();
        now = Play(scroll, now, 5);
        Assert.Equal(400, scroll.Offset, 6);
        scroll.Start(At(now));
        now = Play(scroll, now, 60);
        Assert.Equal((800, false, true), (scroll.Offset, scroll.Running, scroll.Finished));
        scroll.Start(At(now)); // Reading again starts at the top.
        Assert.Equal((0, true), (scroll.Offset, scroll.Running));
    }

    [Fact]
    public void AStallOrSleepDoesNotSkipAhead()
    {
        var scroll = Ready();
        scroll.Start(At(0));
        scroll.Advance(At(3600));
        Assert.Equal(5, scroll.Offset, 6);
        scroll.Advance(At(3500)); // Never backwards either.
        Assert.Equal(5, scroll.Offset, 6);
    }

    [Fact]
    public void MovingByHandStaysInTheScript()
    {
        var scroll = Ready();
        scroll.Start(At(0));
        scroll.MoveTo(300);
        Assert.Equal((300, true), (scroll.Offset, scroll.Running));
        scroll.MoveTo(double.NegativeInfinity);
        Assert.Equal((0, true), (scroll.Offset, scroll.Running));
        scroll.MoveTo(double.PositiveInfinity);
        Assert.Equal((800, false), (scroll.Offset, scroll.Running));
        scroll.Measure(500, 200); // The script got shorter.
        Assert.Equal(300, scroll.Offset);
        scroll.Measure(100, 200);
        scroll.Start(At(1));
        Assert.Equal((0, false, false), (scroll.Offset, scroll.Running, scroll.Finished));
    }

    [Fact]
    public void WithoutAnimationItTurnsPagesAtTheSamePace()
    {
        var scroll = Ready();
        double Shown() => scroll.Shown(200, 35, animate: false);
        scroll.MoveTo(70);
        scroll.Start(At(0));
        var now = Play(scroll, 0, 6.9);
        Assert.Equal(70, Shown()); // Five whole lines fit, so a page is four of them, 140 in all.
        now = Play(scroll, now, 0.2);
        Assert.Equal(210, Shown());
        scroll.MoveTo(300); // A page starts wherever the reader moved to.
        Assert.Equal(300, Shown());
        Play(scroll, now, 60);
        Assert.Equal(800, Shown());
        Assert.Equal(0, Ready().Shown(10, 35, animate: false)); // Shorter than a line.
    }

    [Theory]
    [InlineData(-5, 8)]
    [InlineData(1000, 90)]
    [InlineData(double.NaN, 28)]
    [InlineData(double.PositiveInfinity, 28)]
    public void SpeedStaysInRange(double asked, double used)
    {
        Assert.Equal(used, new PrompterScroll(asked).Speed);
        var settings = new OrbitSettings { PrompterSpeed = asked };
        settings.Normalise();
        Assert.Equal(used, settings.PrompterSpeed);
    }
}

public class LapTimerTests
{
    private Moment _now = new(50_000, new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.FromHours(10.5)), 7);

    private Moment Clock() => _now;
    private void Pass(double seconds) => _now = _now with { Uptime = _now.Uptime + (long)(seconds * 1000), Now = _now.Now.AddSeconds(seconds) };
    private void ChangeDate(TimeSpan by) => _now = _now with { Now = _now.Now + by };
    private void RestartWindows(double seconds) => _now = new(20_000, _now.Now.AddSeconds(seconds), _now.Boot + 1);

    /// <summary>Quits and reopens Orbit, through the real settings file.</summary>
    private LapTimer Reopen(LapTimer timer)
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "settings.json");
        var settings = OrbitSettings.Load(path);
        settings.Stopwatch = timer.State;
        settings.Save();
        return new(Clock, OrbitSettings.Load(path).Stopwatch);
    }

    [Fact]
    public void StartsStopsLapsAndResets()
    {
        var timer = new LapTimer(Clock);
        Assert.True(timer.Empty);
        Assert.Null(timer.State);
        Assert.False(timer.Lap());
        timer.Toggle();
        Pass(12.4);
        Assert.True(timer.Lap());
        Pass(30);
        Assert.True(timer.Lap());
        Pass(1);
        timer.Toggle();
        Pass(500);
        Assert.Equal(43_400, timer.Elapsed);
        Assert.False(timer.Lap());
        Assert.Equal([12_400, 42_400], timer.Laps);
        Assert.Equal((12_400, 30_000), (timer.LapTime(0), timer.LapTime(1)));
        timer.Toggle();
        Pass(1);
        Assert.Equal(44_400, timer.Elapsed);

        var before = timer.State;
        timer.Reset();
        Assert.Equal((0, false, 0), (timer.Elapsed, timer.Running, timer.Laps.Count));
        Pass(5);
        timer.Restore(before); // Undo, as if it had kept going.
        Assert.Equal(49_400, timer.Elapsed);
        Assert.Equal(2, timer.Laps.Count);
    }

    [Fact]
    public void ChangingTheDateMakesNoDifference()
    {
        var timer = new LapTimer(Clock);
        timer.Toggle();
        Pass(10);
        ChangeDate(TimeSpan.FromDays(400));
        Assert.Equal(10_000, timer.Elapsed);
        timer = Reopen(timer);
        Pass(10);
        ChangeDate(TimeSpan.FromDays(-900));
        timer = Reopen(timer);
        Assert.Equal(20_000, timer.Elapsed);
    }

    [Fact]
    public void KeepsCountingWhileOrbitIsClosed()
    {
        var timer = new LapTimer(Clock);
        timer.Toggle();
        Pass(5);
        timer.Lap();
        Pass(5);
        timer = Reopen(timer);
        Pass(3600);
        timer = Reopen(timer);
        Assert.Equal(3_610_000, timer.Elapsed);
        Assert.Equal([5_000], timer.Laps);
        timer.Toggle();
        timer = Reopen(timer);
        Pass(60);
        Assert.Equal((3_610_000, false), (timer.Elapsed, timer.Running));
    }

    [Fact]
    public void GoesByTheDateOnlyAcrossARestartOfWindows()
    {
        var timer = new LapTimer(Clock);
        timer.Toggle();
        Pass(10);
        var saved = timer.State;
        RestartWindows(90);
        timer = new(Clock, saved);
        Assert.Equal(100_000, timer.Elapsed);
        ChangeDate(TimeSpan.FromHours(5)); // From here it goes by uptime again.
        Pass(1);
        Assert.Equal(101_000, timer.Elapsed);

        // Its state now belongs to this run of Windows, so once saved, opening it again doesn't go by the date.
        timer = Reopen(timer);
        ChangeDate(TimeSpan.FromHours(5));
        Pass(1);
        timer = Reopen(timer);
        Assert.Equal(102_000, timer.Elapsed);

        RestartWindows(0);
        ChangeDate(TimeSpan.FromDays(-3)); // The date is now before it started. It never loses time it had.
        Assert.Equal(102_000, new LapTimer(Clock, timer.State).Elapsed);
    }

    [Fact]
    public void BadSavedValuesAreMadeSafe()
    {
        var timer = new LapTimer(Clock, new(long.MaxValue, true, long.MinValue, DateTimeOffset.MinValue, 7, [-1, 5, 3, 9, long.MaxValue]));
        Assert.Equal(LapTimer.MaxElapsed, timer.Elapsed);
        Assert.Equal([5, 9], timer.Laps);
        Pass(100);
        Assert.Equal(LapTimer.MaxElapsed, timer.Elapsed);
        Assert.Equal("999:59:59.9", LapTimer.Text(timer.Elapsed));

        timer = new(Clock, new(-50, false, 0, default, 0, null));
        Assert.True(timer.Empty);
        timer = new(Clock, new(-50, true, 0, DateTimeOffset.MaxValue, 0, null));
        Assert.Equal(0, timer.Elapsed);
    }

    [Fact]
    public void LapsStopAtTheLimit()
    {
        var timer = new LapTimer(Clock);
        timer.Toggle();
        for (var i = 0; i < LapTimer.MaxLaps; i++) { Pass(1); Assert.True(timer.Lap()); }
        Assert.False(timer.CanLap);
        Assert.False(timer.Lap());
        Assert.Equal(LapTimer.MaxLaps, Reopen(timer).Laps.Count);
    }

    [Theory]
    [InlineData(-5, "0:00.0")]
    [InlineData(999, "0:00.9")]
    [InlineData(59_999, "0:59.9")]
    [InlineData(3_600_000, "1:00:00.0")]
    [InlineData(long.MaxValue, "999:59:59.9")]
    public void ShowsTenths(long milliseconds, string text) => Assert.Equal(text, LapTimer.Text(milliseconds));
}
