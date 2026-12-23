using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Orbit.Core.Devices;
using Orbit.Windows.Platform;
using Orbit.Windows.Views.Tools;

namespace Orbit.Windows.Tests;

/// <summary>The device tools with made-up devices. Nothing here changes a real volume or microphone.</summary>
[Collection(OrbitCollection.Name)]
public sealed class DeviceToolTests(OrbitFixture orbit)
{
    private sealed class FakeAudio : IAudioDevices
    {
        public readonly ConcurrentQueue<string> Calls = new();
        public readonly ManualResetEventSlim Gate = new(true);
        public volatile AudioDevice[] Devices = [];
        public volatile bool Refuse;
        public int Reads;

        public AudioReading Read()
        {
            Interlocked.Increment(ref Reads);
            Gate.Wait();
            return new AudioReading(Devices);
        }

        public void SetVolume(string id, double level)
        {
            Calls.Enqueue($"{id} {level:0.00}");
            Change(id, d => d with { Volume = level });
        }

        public void SetMuted(string id, bool muted)
        {
            Calls.Enqueue($"{id} {(muted ? "mute" : "unmute")}");
            Change(id, d => d with { Muted = muted });
        }

        private void Change(string id, Func<AudioDevice, AudioDevice> change)
        {
            if (Refuse) throw new UnauthorizedAccessException();
            Devices = [.. Devices.Select(d => d.Id == id ? change(d) : d)];
        }
    }

    private sealed class Fake<T>(Func<T> read) : ISystemReader, IConnectedDevices
    {
        SystemReading ISystemReader.Read() => (SystemReading)(object)read()!;
        DeviceReading IConnectedDevices.Read() => (DeviceReading)(object)read()!;
    }

    private static readonly AudioDevice Speakers = new("s", "Speakers", false, true, true, 0.5, false),
        Mic = new("m", "Desk mic", true, true, false, 0.8, false), Headset = new("h", "Headset mic", true, false, true, null, false);

    private static bool Until(Func<bool> condition, double seconds = 5)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed.TotalSeconds > seconds) return false;
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
        return true;
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var inner in All<T>(child)) yield return inner;
        }
    }

    private static bool Says(DependencyObject root, string text) => All<TextBlock>(root).Any(t => t.IsVisible && t.Text.Contains(text));
    private static T Named<T>(DependencyObject root, string name) where T : FrameworkElement => All<T>(root).First(e => AutomationProperties.GetName(e) == name);
    private static bool Has<T>(DependencyObject root, string name) where T : FrameworkElement => All<T>(root).Any(e => e.IsVisible && AutomationProperties.GetName(e) == name);
    private static void Click(DependencyObject root, string name) => Named<Button>(root, name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void InWindow(IslandView view, Action test)
    {
        var window = new Window
        {
            Content = view, Width = 540, Height = 290, Left = -4000, Top = 0, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
        };
        window.Show();
        try { view.Shown(); test(); Assert.False(window.IsActive); }
        finally { view.Hidden(); window.Content = null; window.Close(); }
    }

    /// <summary>What Orbit's once-a-second tick does, sooner.</summary>
    private static bool Ticking(IslandView view, Func<bool> condition, double seconds = 8) => Until(() => { view.Refresh(); return condition(); }, seconds);

    [Fact]
    public void AudioShowsAndChangesEachDevice() => orbit.Run(() =>
    {
        var audio = new FakeAudio { Devices = [Speakers, Mic, Headset] };
        var view = new AudioTool(audio);
        InWindow(view, () =>
        {
            Assert.True(Until(() => Says(view, "Desk mic")));
            Assert.True(Says(view, "Default for calls"));
            Assert.True(Says(view, "Use its own volume control")); // The headset has no volume to change.
            Assert.Equal(0.5, Named<Slider>(view, "Speakers volume").Value);
            Assert.Empty(audio.Calls); // Showing a level never sets it.

            Named<Slider>(view, "Speakers volume").Value = 0.25;
            Assert.True(Until(() => audio.Calls.Contains("s 0.25")));
            Click(view, "Mute Desk mic");
            Assert.True(Until(() => Has<Button>(view, "Unmute Desk mic") && Says(view, "Desk mic is muted.")));
            Click(view, "Unmute Desk mic");
            Assert.True(Until(() => Says(view, "Desk mic is on.")));
            Click(view, "Mute all microphones");
            Assert.True(Until(() => Says(view, "Every microphone is muted.")));
            Assert.False(Named<Button>(view, "Mute all microphones").IsEnabled);
            Assert.Equal(["s 0.25", "m mute", "m unmute", "m mute", "h mute"], audio.Calls);
        });
    });

    [Fact]
    public void AudioNeverClaimsAMuteThatDidNotHappen() => orbit.Run(() =>
    {
        var audio = new FakeAudio { Devices = [Mic], Refuse = true };
        var view = new AudioTool(audio);
        InWindow(view, () =>
        {
            Assert.True(Until(() => Says(view, "Desk mic")));
            Click(view, "Mute Desk mic");
            Assert.True(Until(() => Says(view, "Couldn’t mute Desk mic.")));
            Assert.True(Has<Button>(view, "Mute Desk mic"));
            Named<Slider>(view, "Desk mic volume").Value = 0.1;
            Assert.True(Until(() => Says(view, "Couldn’t change the volume of Desk mic.") && Named<Slider>(view, "Desk mic volume").Value == 0.8));
        });
    });

    [Fact]
    public void AudioFollowsDevicesBeingPluggedInAndRemoved() => orbit.Run(() =>
    {
        var audio = new FakeAudio();
        var view = new AudioTool(audio);
        InWindow(view, () =>
        {
            Assert.True(Until(() => Says(view, "No microphones are connected.") && Says(view, "No speakers or headphones")));
            audio.Devices = [Speakers, Mic];
            Assert.True(Ticking(view, () => Says(view, "Desk mic") && !Says(view, "No microphones")));
            audio.Devices = [Speakers with { Volume = 0.9 }];
            Assert.True(Ticking(view, () => Says(view, "No microphones") && Named<Slider>(view, "Speakers volume").Value == 0.9));
            Assert.Empty(audio.Calls);
        });
    });

    [Fact]
    public void ADriverThatHangsNeverHangsThePage() => orbit.Run(() =>
    {
        var audio = new FakeAudio { Devices = [Mic, Headset] };
        var view = new AudioTool(audio);
        InWindow(view, () =>
        {
            Assert.True(Until(() => Says(view, "Desk mic")));
            audio.Gate.Reset();
            var watch = Stopwatch.StartNew();
            Assert.True(Ticking(view, () => Says(view, "taking a while"), 12));
            var reads = audio.Reads;
            for (var i = 0; i < 20; i++) { view.Hidden(); view.Shown(); view.Refresh(); }
            Assert.Equal(reads, audio.Reads); // Still only the one that hung.
            watch.Restart();
            Click(view, "Mute Desk mic");
            Assert.True(watch.ElapsedMilliseconds < 500);
            audio.Gate.Set();
            Assert.True(Until(() => Says(view, "Desk mic is muted.")));
        });
    });

    [Fact]
    public void NothingIsReadWhileHidden() => orbit.Run(() =>
    {
        var audio = new FakeAudio { Devices = [Mic] };
        var view = new AudioTool(audio);
        InWindow(view, () =>
        {
            Assert.True(Until(() => Says(view, "Desk mic")));
            view.Hidden();
            var reads = audio.Reads;
            Assert.False(Ticking(view, () => audio.Reads > reads, 1.5));
            view.Shown();
            Assert.True(Until(() => audio.Reads == reads + 1));
            Window.GetWindow(view)!.Visibility = Visibility.Hidden; // As for a full-screen app.
            Assert.False(Ticking(view, () => audio.Reads > reads + 1, 1.5));
        });
    });

    [Fact]
    public void StatsShowsADashForWhatWindowsDoesNotSay() => orbit.Run(() =>
    {
        var time = 1000L;
        var now = new SystemReading(time, null, null, null, null, null, null);
        var view = new StatsTool(new Fake<SystemReading>(() => now));
        InWindow(view, () =>
        {
            Assert.True(Until(() => Says(view, "—")));
            Assert.False(Says(view, "0%"));
            Assert.False(Says(view, "Battery"));
            now = new(time += 1000, (0, 0), (8UL << 30, 32UL << 30), new(0, 0), (1UL << 40, 2UL << 40), new Dictionary<ulong, Traffic>(), new(null, false, false, null));
            Assert.True(Ticking(view, () => Says(view, "8 GB of 32 GB") && Says(view, "1 TB free of 2 TB") && Says(view, "Not connected") && Says(view, "Level unknown · On battery")));
            now = new(time + 1000, (60, 100), null, new(2048, 0), null, null, null);
            Assert.True(Ticking(view, () => Says(view, "40%") && Says(view, "Read 2 KB/s · Write 0 KB/s")));
        });
    });

    [Fact]
    public void DevicesShowsUnknownLevelsAsUnknown() => orbit.Run(() =>
    {
        var view = new DevicesTool(new Fake<DeviceReading>(() => new(true, new(null, true, false, null), [new("a", "Mouse", true, 0), new("b", "Keyboard", true, null)])));
        InWindow(view, () =>
        {
            Assert.True(Until(() => Says(view, "Keyboard")));
            Assert.Equal(["Level unknown", "0%", "Level unknown"], All<TextBlock>(view).Select(t => t.Text).Where(t => t is "0%" or "Level unknown"));
        });
        view = new DevicesTool(new Fake<DeviceReading>(() => new(false, null, [])));
        InWindow(view, () => Assert.True(Until(() => Says(view, "Bluetooth is off"))));
        view = new DevicesTool(new Fake<DeviceReading>(() => throw new IOException("A name")));
        InWindow(view, () => Assert.True(Until(() => Says(view, "can’t read your devices"))));
    });

    [HostedFact]
    public void AudioKeepsTheKeyboardWhenDevicesMoveOrLeave() => orbit.Run(() =>
    {
        var audio = new FakeAudio { Devices = [Mic, Headset with { Volume = 0.3 }] };
        var view = new AudioTool(audio);
        var window = new Window { Content = view, Width = 540, Height = 290, Left = 0, Top = 0 };
        window.Show();
        try
        {
            window.Activate();
            view.Shown();
            Assert.True(Until(() => window.IsActive && Says(view, "Headset mic")));
            var slider = Named<Slider>(view, "Headset mic volume");
            slider.Focus();
            Slider.IncreaseSmall.Execute(null, slider); // What the Right arrow does.
            Assert.True(Until(() => audio.Calls.Contains("h 0.32")));

            audio.Devices = [Mic with { Default = false }, Headset with { Volume = 0.3, Default = true }];
            Assert.True(Ticking(view, () => All<Slider>(view).First(s => s.IsVisible) == slider));
            Assert.True(slider.IsKeyboardFocused);
            Named<Button>(view, "Mute Headset mic").Focus();
            Click(view, "Mute Headset mic");
            Assert.True(Until(() => Has<Button>(view, "Unmute Headset mic") && Named<Button>(view, "Unmute Headset mic").IsKeyboardFocused));

            audio.Devices = [Mic];
            Assert.True(Ticking(view, () => Named<Button>(view, "Choose the output in Windows Settings").IsKeyboardFocused));
        }
        finally { view.Hidden(); window.Content = null; window.Close(); }
    });

    /// <summary>Reads this computer and changes nothing.</summary>
    [Fact]
    public void WindowsAnswersEachRead()
    {
        var system = new WindowsSystem();
        var before = system.Read();
        Thread.Sleep(1100);
        var now = system.Read();
        Assert.InRange(SystemUse.Between(before, now).Cpu!.Value, 0, 100);
        Assert.True(now.Memory!.Value.Used < now.Memory.Value.Total);
        Assert.True(now.Space!.Value.Free < now.Space.Value.Total);
        Assert.NotNull(now.Network);
        // Check the layout of Windows' table against .NET's own reading of it. Two adapters for one connection differ by a few per cent.
        var totals = NetworkInterface.GetAllNetworkInterfaces().Select(n => (double)n.GetIPStatistics().BytesReceived).ToList();
        foreach (var adapter in now.Network!.Values)
            Assert.True(totals.Any(t => Math.Abs(t - adapter.In) <= Math.Max(t / 10, 1 << 24)), $"{adapter.In} isn't close to any of {string.Join(", ", totals)}.");
        Assert.True(now.Network.Values.Sum(a => (double)a.In) <= totals.Sum() * 1.1 + (1 << 24), "Some traffic is counted twice.");

        foreach (var device in new WindowsAudio().Read().Devices) Assert.True(device.Id.Length > 0 && device.Name.Length > 0);
        foreach (var device in new WindowsDevices().Read().Devices) Assert.True(device.Battery is null or (>= 0 and <= 100));
    }
}
