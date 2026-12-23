using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Orbit.Core;
using Orbit.Core.Screen;
using Orbit.Windows.Platform;
using Orbit.Windows.Views.Tools;

namespace Orbit.Windows.Tests;

/// <summary>
/// Capture, Copy text and Eyedropper. Away from GitHub's computers these only use pictures made here, in windows that are
/// off every display and never take the keyboard, and they leave the pointer and clipboard alone.
/// </summary>
[Collection("Orbit")]
public sealed class ScreenToolTests(OrbitFixture orbit)
{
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

    private static Button Button(DependencyObject root, string text) => All<Button>(root).First(b => b.Content as string == text);
    private static void Click(DependencyObject root, string text) => Button(root, text).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    private static bool Says(DependencyObject root, string text) => All<TextBlock>(root).Any(t => t.IsVisible && t.Text.Contains(text));

    private static void InWindow(IslandView view, Action test)
    {
        var window = new Window
        {
            Content = view, Width = 540, Height = 330, Left = -9000, Top = 0, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
        };
        window.Show();
        try { view.Shown(); test(); Assert.False(window.IsActive); }
        finally { view.Hidden(); window.Content = null; window.Close(); }
    }

    /// <summary>A display whose every pixel says where it is.</summary>
    private static DisplayPicture Display(ScreenArea bounds, byte blue)
    {
        var pixels = new byte[4 * bounds.Width * bounds.Height];
        for (var i = 0; i < pixels.Length / 4; i++)
            (pixels[4 * i], pixels[4 * i + 1], pixels[4 * i + 2]) = (blue, (byte)(i / bounds.Width), (byte)(i % bounds.Width));
        var picture = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96, PixelFormats.Bgr32, null, pixels, 4 * bounds.Width);
        picture.Freeze();
        return new(bounds, picture);
    }

    private static readonly DisplayPicture[] Two = [Display(new(-9000, -500, -8800, -350), 1), Display(new(-8800, -450, -8600, -300), 2)];

    private static ScreenPick Pick(PickKind kind, bool canSwitch = false) => new(kind, Two.Select(d => d.Bounds).ToList(), [], (-8990, -490), canSwitch);

    private static BitmapSource Words(string text, double size, Brush ink, Brush paper)
    {
        var words = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, ink, 1);
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.DrawRectangle(paper, null, new Rect(0, 0, words.Width + 4, words.Height + 4));
            draw.DrawText(words, new Point(2, 2));
        }
        var picture = new RenderTargetBitmap((int)words.Width + 4, (int)words.Height + 4, 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        var plain = new FormatConvertedBitmap(picture, PixelFormats.Bgr32, null, 0);
        plain.Freeze();
        return plain;
    }

    [Fact]
    public void CroppingJoinsDisplaysAndFillsGapsWithBlack() => orbit.Run(() =>
    {
        var crop = ScreenReader.Crop(new(-8802, -451, -8798, -449), Two);
        var pixels = new byte[4 * 4 * 2];
        crop.CopyPixels(pixels, 16, 0);
        Rgb At(int x, int y) => new(pixels[16 * y + 4 * x + 2], pixels[16 * y + 4 * x + 1], pixels[16 * y + 4 * x]);
        Assert.Equal(new Rgb(198, 49, 1), At(0, 0));
        Assert.Equal(new Rgb(0, 0, 0), At(2, 0)); // Above the second display.
        Assert.Equal(new Rgb(0, 0, 2), At(2, 1));
        Assert.Equal(new Rgb(199, 50, 1), ScreenReader.Pixel(-8801, -450, Two));
        Assert.Throws<ScreenProblem>(() => ScreenReader.Crop(new(0, 0, 60_000, 60_000), Two));
    });

    [Fact]
    public void ThePickerCoversEachDisplayExactlyAndFinishes() => orbit.Run(() =>
    {
        var before = GetForegroundWindow();
        var pick = Pick(PickKind.Area);
        var overlay = new ScreenOverlay(pick, Two, live: false);
        var end = overlay.RunAsync();
        Assert.Equal(Two.Select(d => d.Bounds), overlay.Covers.Select(c => NativeMethods.Bounds(new System.Windows.Interop.WindowInteropHelper(c).Handle)));
        overlay.Press(-8900, -400);
        overlay.Release(-8700, -380);
        Assert.True(Until(() => end.IsCompleted));
        Assert.Equal(PickEnd.Picked, end.Result);
        Assert.Equal(new ScreenArea(-8900, -400, -8699, -379), pick.Selection);
        Assert.Empty(overlay.Covers);
        Assert.Equal(before, GetForegroundWindow());
    });

    [Fact]
    public void KeysPickToo() => orbit.Run(() =>
    {
        var pick = Pick(PickKind.Area, canSwitch: true);
        var overlay = new ScreenOverlay(pick, Two, live: false);
        var end = overlay.RunAsync();
        Assert.False(overlay.Use(Key.A, ModifierKeys.None));
        overlay.Use(Key.Space, ModifierKeys.None);
        Assert.Equal(PickKind.Window, pick.Kind);
        overlay.Use(Key.Space, ModifierKeys.None);
        overlay.Use(Key.Enter, ModifierKeys.None);
        overlay.Use(Key.Right, ModifierKeys.Shift);
        overlay.Use(Key.Down, ModifierKeys.None);
        overlay.Use(Key.Enter, ModifierKeys.None);
        Assert.True(Until(() => end.IsCompleted));
        Assert.Equal((PickEnd.Picked, new ScreenArea(-8990, -490, -8979, -488)), (end.Result, pick.Selection!.Value));
    });

    [Theory]
    [InlineData("escape")]
    [InlineData("idle")]
    [InlineData("error")]
    [InlineData("closed")]
    [InlineData("lock")]
    [InlineData("display")]
    [InlineData("sleep")]
    public void NothingCanLeaveThePickerOnTheScreen(string cause) => orbit.Run(() =>
    {
        var overlay = new ScreenOverlay(Pick(PickKind.Colour), Two, live: false, idleLimit: cause == "idle" ? TimeSpan.FromSeconds(0.3) : null);
        var end = overlay.RunAsync();
        overlay.Press(-8900, -400); // Even part-way through a press.
        Assert.True(overlay.Covers[0].IsVisible);
        var expected = PickEnd.Interrupted;
        void Swallow(object sender, DispatcherUnhandledExceptionEventArgs e) => e.Handled = e.Exception.Message == "Test fault";
        Dispatcher.CurrentDispatcher.UnhandledException += Swallow;
        try
        {
            switch (cause)
            {
                case "escape": Assert.True(overlay.Use(Key.Escape, ModifierKeys.None)); expected = PickEnd.Cancelled; break;
                case "error": Dispatcher.CurrentDispatcher.BeginInvoke(() => throw new InvalidOperationException("Test fault")); break;
                case "closed": overlay.Covers[1].Close(); break;
                case "lock": TellSystemEvents(0x02B1, 7); break;
                case "display": TellSystemEvents(0x007E, 32); break;
                case "sleep": TellSystemEvents(0x0218, 4); break;
            }
            Assert.True(Until(() => end.IsCompleted));
        }
        finally { Dispatcher.CurrentDispatcher.UnhandledException -= Swallow; }
        Assert.Equal(expected, end.Result);
        Assert.Empty(overlay.Covers);
        Assert.False(File.Exists(Path.Combine(orbit.Folder, "errors.log")));
        Assert.DoesNotContain(Application.Current.Windows.OfType<Window>(), w => w.IsVisible);
    });

    /// <summary>Gives this process's own listener the message Windows would send. No other app sees it.</summary>
    private static void TellSystemEvents(uint message, int about)
    {
        var told = 0;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var process);
            var name = new char[64];
            if (process != Environment.ProcessId || !new string(name, 0, GetClassName(window, name, 64)).StartsWith(".NET-BroadcastEventWindow", StringComparison.Ordinal)) return true;
            PostMessage(window, message, about, 0);
            told++;
            return true;
        }, 0);
        Assert.Equal(1, told);
    }

    [Theory]
    [InlineData(12, false)]
    [InlineData(12, true)]
    [InlineData(28, false)]
    public void WindowsReadsWordsInAPicture(double size, bool dark) => orbit.Run(() =>
    {
        if (ScreenText.Engine() is not { } engine) return; // This PC has no recognition language.
        var picture = Words("Meet at the harbour\nBring 3 blue tickets", size, dark ? Brushes.White : Brushes.Black, dark ? Brushes.Black : Brushes.White);
        var reading = ScreenText.ReadAsync(picture, engine);
        Assert.True(Until(() => reading.IsCompleted, 30));
        Assert.Equal("Meet at the harbour" + Environment.NewLine + "Bring 3 blue tickets", reading.Result);

        reading = ScreenText.ReadAsync(ScreenReader.Crop(new(-8990, -490, -8985, -485), Two), engine); // Tiny, with nothing in it.
        Assert.True(Until(() => reading.IsCompleted, 30));
        Assert.Equal("", reading.Result);
    });

    [Fact]
    public void CopyTextExplainsAMissingLanguageWithoutReadingTheScreen() => orbit.Run(() =>
    {
        var view = new CopyTextTool((_, _, _) => throw new InvalidOperationException(), () => null);
        InWindow(view, () =>
        {
            Assert.True(Says(view, "no language installed"));
            Assert.False(Button(view, "Choose an area").IsVisible);
            Assert.True(Button(view, "Open Windows Settings").IsVisible);
        });
    });

    [Fact]
    public void ACaptureIsOnlySavedWhenAskedAndNeverOverwrites() => orbit.Run(() =>
    {
        var folder = Directory.CreateDirectory(Path.Combine(orbit.Folder, "captures")).FullName;
        App.Host.Settings.CaptureFolder = folder;
        App.Host.Shelf.Clear();
        var picture = ScreenReader.Crop(new(-9000, -500, -8950, -470), Two);
        var result = new ScreenResult(picture);
        var view = new CaptureTool((_, _, _) => Task.FromResult(result));
        InWindow(view, () =>
        {
            Assert.False(Button(view, "Copy").IsEnabled);
            Click(view, "Area");
            Assert.True(Until(() => Says(view, "50 × 30. Not saved yet.")));
            Assert.Empty(Directory.GetFiles(folder));

            Click(view, "Save");
            Assert.True(Until(() => Says(view, "Saved Orbit ")));
            var saved = Assert.Single(Directory.GetFiles(folder));
            var before = File.ReadAllBytes(saved);
            Assert.False(Button(view, "Save").IsEnabled);
            Click(view, "Add to Shelf");
            Assert.True(Until(() => Says(view, "added it to the Shelf")));
            Assert.Equal([saved], App.Host.Shelf.Items);
            Assert.Single(Directory.GetFiles(folder)); // The same file, not another one.

            using (var file = File.OpenRead(saved))
            {
                var frame = BitmapDecoder.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                var pixel = new byte[4];
                new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0).CopyPixels(new Int32Rect(7, 9, 1, 1), pixel, 4, 0);
                Assert.Equal((1, 9, 7), (pixel[0], pixel[1], pixel[2]));
            }

            // Two in the same second get different names.
            Click(view, "Window");
            Assert.True(Until(() => Says(view, "Not saved yet.")));
            Click(view, "Add to Shelf");
            Assert.True(Until(() => App.Host.Shelf.Items.Count == 2));
            Assert.Equal(before, File.ReadAllBytes(saved));

            App.Host.Settings.CaptureFolder = Path.Combine(folder, "gone");
            result = new(picture, Blocked: true);
            Click(view, "Display");
            Assert.True(Until(() => Says(view, "blocks screenshots, so its window")));
            Click(view, "Save");
            Assert.True(Until(() => Says(view, "Couldn’t find") || Says(view, "isn’t there any more")));
            Assert.True(Button(view, "Save").IsEnabled); // Nothing lost.

            result = new(); // Cancelled: the last picture stays.
            Click(view, "Area");
            Assert.True(Button(view, "Copy").IsEnabled);
            result = new(Problem: "Stopped.");
            Click(view, "Area");
            Assert.True(Until(() => Says(view, "Stopped.")));
            Click(view, "Discard");
            Assert.False(Button(view, "Copy").IsEnabled);
            Assert.Null(All<Image>(view).Single().Source);
        });
        Assert.DoesNotContain(Directory.GetFiles(folder), f => f.EndsWith(".tmp"));
        App.Host.Settings.CaptureFolder = null;
        App.Host.Shelf.Clear();
    });

    [HostedFact]
    public void CopiesGoOnTheClipboardOnlyWhenAsked() => orbit.Run(() =>
    {
        Clipboard.SetText("Before");
        ScreenResult? next = new(ScreenReader.Crop(new(-9000, -500, -8950, -470), Two));
        var capture = new CaptureTool((_, _, _) => Task.FromResult(next));
        InWindow(capture, () =>
        {
            Click(capture, "Area");
            Until(() => Says(capture, "Not saved yet."));
            Assert.Equal("Before", Clipboard.GetText());
            Click(capture, "Copy");
            Assert.True(Until(() => Says(capture, "Copied.")));
            var copied = Clipboard.GetImage();
            Assert.Equal((50, 30), (copied!.PixelWidth, copied.PixelHeight));
            Assert.True(Clipboard.ContainsData("PNG"));
        });
        next = new(Colour: new(255, 130, 41));
        var dropper = new EyedropperTool((_, _, _) => Task.FromResult(next));
        InWindow(dropper, () =>
        {
            Click(dropper, "Pick a colour");
            Assert.True(Until(() => Says(dropper, "#FF8229 copied.")));
            Assert.Equal("#FF8229", Clipboard.GetText());
        });
        if (ScreenText.Engine() is null) return;
        next = new(Words("Harbour tickets", 14, Brushes.Black, Brushes.White));
        var text = new CopyTextTool((_, _, _) => Task.FromResult(next));
        InWindow(text, () =>
        {
            Click(text, "Choose an area");
            Assert.True(Until(() => Says(text, "Copied 1 line."), 30));
            Assert.Equal("Harbour tickets", Clipboard.GetText());
        });
    });

    /// <summary>The whole thing on a real screen, with the real pointer and keys.</summary>
    [HostedFact]
    public void PickingFromTheRealScreenLeavesOrbitOut() => orbit.Run(() =>
    {
        App.Host.Settings.ShowGuide = false;
        var backdrop = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, WindowState = WindowState.Maximized, Topmost = true,
            Background = new SolidColorBrush(Color.FromRgb(10, 120, 200)), ShowInTaskbar = false,
        };
        backdrop.Show();
        var island = new IslandWindow();
        island.Show();
        try
        {
            island.SearchTools();
            Assert.True(Until(() => island.IsActive));
            var screen = ScreenReader.Displays()[0];

            var display = Start(PickKind.Display);
            MoveTo(500, 500);
            Mouse(down: true); Mouse(down: false);
            var picture = Finish(display).Picture!;
            Assert.Equal((screen.Width, screen.Height), (picture.PixelWidth, picture.PixelHeight));
            var row = new byte[4 * screen.Width];
            picture.CopyPixels(new Int32Rect(0, 5, screen.Width, 1), row, row.Length, 0);
            for (var x = 0; x < screen.Width; x++) Assert.Equal((200, 120, 10), (row[4 * x], row[4 * x + 1], row[4 * x + 2])); // No notch.
            Assert.True(Until(() => island.IsActive && island.IsExpanded && island.Opacity == 1));

            var colour = Start(PickKind.Colour);
            MoveTo(300, 600);
            Assert.True(Until(() => true));
            Send(0x0D);
            Assert.Equal(new Rgb(10, 120, 200), Finish(colour).Colour);

            var area = Start(PickKind.Area);
            MoveTo(200, 200); Mouse(down: true); Until(() => false, 0.1); MoveTo(299, 249); Until(() => false, 0.1); Mouse(down: false);
            picture = Finish(area).Picture!;
            Assert.Equal((100, 50), (picture.PixelWidth, picture.PixelHeight));

            var cancelled = Start(PickKind.Area);
            Send(0x1B);
            Assert.Equal(new ScreenResult(), Finish(cancelled));
            Assert.True(Until(() => island.IsExpanded));

            // Another window comes forward. The picker goes away and leaves it the keyboard.
            var lost = Start(PickKind.Window);
            var other = new Window { Width = 200, Height = 100, Topmost = true };
            other.Show();
            other.Activate();
            Assert.StartsWith("Stopped", Finish(lost).Problem);
            Assert.True(other.IsActive);
            Assert.False(island.IsExpanded);
            Assert.Equal(1, island.Opacity);
            other.Close();

            Task<ScreenResult> Start(PickKind kind)
            {
                var pick = ScreenPicker.PickAsync(island, kind);
                Assert.True(Until(() => Cover() is { IsActive: true }, 10));
                return pick;
            }
            ScreenResult Finish(Task<ScreenResult> pick)
            {
                Assert.True(Until(() => pick.IsCompleted));
                Assert.Null(Cover());
                return pick.Result;
            }
            static Window? Cover() => Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.Title.StartsWith("Orbit. "));
        }
        finally { island.Close(); backdrop.Close(); }

        static void MoveTo(int x, int y) => Assert.True(SetCursorPos(x, y));
        static void Mouse(bool down) => mouse_event(down ? 2u : 4u, 0, 0, 0, 0);
        static void Send(byte key) { keybd_event(key, 0, 0, 0); keybd_event(key, 0, 2, 0); }
    });

    [HostedFact]
    public void AWindowThatBlocksScreenshotsStaysBlocked() => orbit.Run(() =>
    {
        var secret = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Left = 100, Top = 100, Width = 300, Height = 200, Topmost = true, Background = Brushes.Red };
        secret.Show();
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(secret).Handle;
            Assert.True(SetWindowDisplayAffinity(handle, 1));
            Until(() => false, 0.5);
            var bounds = NativeMethods.Bounds(handle);
            var middle = ScreenReader.Pixel(bounds.Left + 50, bounds.Top + 50, [new(bounds, ScreenReader.Read(bounds))]);
            Assert.NotEqual(new Rgb(255, 0, 0), middle);
        }
        finally { secret.Close(); }
    });

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int x, int y, uint data, nuint extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    private delegate bool WindowProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowProc add, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, [Out] char[] name, int length);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, nint w, nint l);
}
