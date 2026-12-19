using Orbit.Core.Awake;
using Orbit.Core.Timers;

namespace Orbit.Core.Tests;

public class TimerAndAwakeTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 19, 9, 0, 0, TimeSpan.FromHours(10.5));

    [Fact]
    public void PauseKeepsFractionsOfASecond()
    {
        var clock = new TestClock(Start);
        var timer = new IntervalTimer(clock, 1, 1);
        timer.Toggle();
        clock.Advance(10.4);
        timer.Toggle();
        Assert.True(timer.Paused);
        Assert.Equal(50, timer.SecondsLeft);
        clock.Advance(500);
        timer.Toggle();
        clock.Advance(49.5);
        timer.Tick();
        Assert.Equal(1, timer.SecondsLeft);
        Assert.True(timer.Running);
    }

    [Fact]
    public void FocusCompletionSwitchesToBreakAndRecordsHistory()
    {
        var clock = new TestClock(Start);
        var timer = new IntervalTimer(clock, 1, 2);
        IntervalKind? finished = null;
        timer.Completed += kind => finished = kind;
        timer.Toggle();
        clock.Advance(60);
        timer.Tick();
        Assert.Equal(IntervalKind.Focus, finished);
        Assert.Equal(IntervalKind.Break, timer.Kind);
        Assert.Equal(120, timer.SecondsLeft);
        Assert.True(timer.Idle);
        Assert.Single(timer.FocusHistory);
    }

    [Fact]
    public void AutoCycleStartsTheNextInterval()
    {
        var clock = new TestClock(Start);
        var timer = new IntervalTimer(clock, 1, 1) { AutoCycle = true };
        timer.Toggle();
        clock.Advance(61);
        timer.Tick();
        Assert.True(timer.Running);
        Assert.Equal(IntervalKind.Break, timer.Kind);
    }

    [Fact]
    public void ExtendAddsFiveMinutesWithoutChangingThePreset()
    {
        var clock = new TestClock(Start);
        var timer = new IntervalTimer(clock, 25, 5);
        timer.Toggle();
        clock.Advance(60);
        timer.Extend();
        Assert.Equal(29 * 60, timer.SecondsLeft);
        Assert.Equal(25, timer.FocusMinutes);
        timer.Reset();
        Assert.Equal(25 * 60, timer.SecondsLeft);
    }

    [Fact]
    public void LengthsOnlyChangeWhileIdle()
    {
        var timer = new IntervalTimer(new TestClock(Start));
        Assert.True(timer.SetMinutes(45));
        timer.Toggle();
        Assert.False(timer.SetMinutes(15));
        Assert.False(timer.Switch(IntervalKind.Break));
        Assert.Equal(45, timer.FocusMinutes);
        Assert.False(new IntervalTimer().SetMinutes(500));
    }

    [Fact]
    public void AwakeSessionsCountDownAndExpire()
    {
        var session = AwakeSession.Start(DurationChoice.For(30), false, Start)!;
        Assert.Equal(1800, session.Remaining(Start));
        Assert.False(session.Expired(Start.AddMinutes(29)));
        Assert.True(session.Expired(Start.AddMinutes(31)));
        Assert.Equal(0, session.Remaining(Start.AddHours(2)));

        var forever = AwakeSession.Start(DurationChoice.Indefinite, true, Start)!;
        Assert.Null(forever.Remaining(Start.AddDays(3)));
        Assert.Equal("PC and display awake", forever.Summary(Start));
        Assert.Null(AwakeSession.Start(DurationChoice.For(0), false, Start));
    }

    [Fact]
    public void DurationLabels()
    {
        Assert.Equal("45 min", DurationChoice.For(45).Label);
        Assert.Equal("2 hr", DurationChoice.For(120).Label);
        Assert.Equal("1 hr 30 min", DurationChoice.For(90).Label);
        Assert.Equal("Indefinitely", DurationChoice.Indefinite.Label);
        Assert.Equal("1:01:05", TimeText.Countdown(3665));
        Assert.Equal("4:05", TimeText.Countdown(245));
        Assert.Equal("2h 5m", TimeText.Short(7500));
    }
}
