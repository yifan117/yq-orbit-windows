using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Orbit.Core.Settings;
using Orbit.Core.Tests;
using Orbit.Core.Tools;
using Orbit.Windows.Views;
using Orbit.Windows.Views.Tools;

namespace Orbit.Windows.Tests;

/// <summary>A test that takes the keyboard. It only runs on GitHub's computers, so it can't type into someone's own apps.</summary>
public sealed class HostedFactAttribute : FactAttribute
{
    public HostedFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") Skip = "Takes the keyboard, so it only runs on GitHub.";
    }
}

/// <summary>An app that can announce its own end without ending.</summary>
internal sealed class TestApp : Application
{
    public void Quit() => OnExit(null!);
    public void SignOut() => OnSessionEnding(null!);
}

/// <summary>Orbit's app and host on their own thread, with settings in a temporary folder.</summary>
public sealed class OrbitFixture : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly Dispatcher _dispatcher;
    private readonly Thread _thread;

    public OrbitFixture()
    {
        Environment.SetEnvironmentVariable("ORBIT_DATA_DIR", _temp.Path);
        var ready = new TaskCompletionSource<Dispatcher>();
        _thread = new Thread(() =>
        {
            try
            {
                // Orbit's look without its App class, whose startup would open Orbit and take the keyboard.
                var app = new TestApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new() { Source = new Uri("pack://application:,,,/Orbit;component/Theme.xaml") });
                App.Host = new OrbitHost(app.Dispatcher, OrbitSettings.Load());
                App.Host.Settings.ShowGuide = false;
                ready.SetResult(app.Dispatcher);
            }
            catch (Exception e) { ready.SetException(e); return; }
            Dispatcher.Run();
        });
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.IsBackground = true;
        _thread.Start();
        _dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    public string Folder => _temp.Path;

    public void Run(Action test)
    {
        Exception? failure = null;
        _dispatcher.Invoke(() => { try { test(); } catch (Exception e) { failure = e; } });
        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
    }

    public void Dispose()
    {
        _dispatcher.Invoke(App.Host.Dispose);
        _dispatcher.InvokeShutdown();
        _thread.Join(5000);
        Environment.SetEnvironmentVariable("ORBIT_DATA_DIR", null);
        _temp.Dispose();
    }
}

/// <summary>Shares one Orbit, since a process can only have one WPF app.</summary>
[CollectionDefinition("Orbit")]
public sealed class OrbitCollection : ICollectionFixture<OrbitFixture>;

/// <summary>
/// Uses the tools in a real window. Keys are raised inside this process, so nothing reaches another app, and the window
/// never becomes active except in a <see cref="HostedFactAttribute"/> test.
/// </summary>
[Collection("Orbit")]
public sealed class ToolViewTests(OrbitFixture orbit)
{
    private string Note => Path.Combine(orbit.Folder, "note.txt");

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    /// <summary>Lets the page draw and its timers run until something is true.</summary>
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

    private static void Wait(double seconds)
    {
        var watch = Stopwatch.StartNew();
        Until(() => watch.Elapsed.TotalSeconds >= seconds, seconds + 1);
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

    private static void Press(UIElement on, Key key) =>
        on.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(on)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });

    private static void InWindow(IslandView view, Action test)
    {
        var window = new Window
        {
            Content = view, Width = 540, Height = 330, Left = -4000, Top = 0, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
        };
        window.Show();
        try
        {
            view.Shown();
            Wait(0.05);
            test();
            Assert.False(window.IsActive);
        }
        finally
        {
            view.Hidden();
            window.Content = null;
            window.Close();
        }
    }

    [Fact]
    public void TheNoteSavesAsYouTypeAndTellsYouWhenItCannot() => orbit.Run(() =>
    {
        var view = new NotesTool();
        InWindow(view, () =>
        {
            var box = All<TextBox>(view).Single();
            Assert.True(Says(view, "not encrypted"));
            box.Text = "Buy milk";
            Assert.True(Says(view, "Saving"));
            Assert.True(Until(() => File.Exists(Note) && File.ReadAllText(Note) == "Buy milk", 3));
            Assert.True(Until(() => Says(view, "8 of 50,000 · Saved")));

            using (new FileStream(Note, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                box.Text = "Buy milk and bread";
                Assert.True(Until(() => Says(view, "Not saved yet")));
            }
            Assert.True(Until(() => File.ReadAllText(Note) == "Buy milk and bread", 3)); // By itself, once it can.
            Assert.False(Says(view, "Not saved yet"));

            box.Text = "Closed straight away";
        });
        Assert.Equal("Closed straight away", File.ReadAllText(Note));

        var again = new NotesTool();
        InWindow(again, () =>
        {
            var box = All<TextBox>(again).Single();
            Assert.Equal("Closed straight away", box.Text);
            Assert.False(box.CanUndo); // Undo can't empty a note that was only opened.
            Assert.Equal(box.Text.Length, box.CaretIndex);
        });
    });

    [Fact]
    public void TheNoteIsSavedWhenOrbitQuitsOrWindowsSignsOut() => orbit.Run(() =>
    {
        var app = (TestApp)Application.Current;
        SharedNote.Set("Typed just before quitting");
        app.Quit();
        Assert.Equal("Typed just before quitting", File.ReadAllText(Note));
        SharedNote.Set("Typed just before signing out");
        app.SignOut();
        Assert.Equal("Typed just before signing out", File.ReadAllText(Note));
        SharedNote.Save(); // Stops its timer.
    });

    [Fact]
    public void ANoteThatCannotBeOpenedCannotBeTypedInto() => orbit.Run(() =>
    {
        SharedNote.Set("Precious");
        SharedNote.Save();
        NotesTool view;
        using (new FileStream(Note, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            SharedNote.Load();
            view = new NotesTool();
        }
        InWindow(view, () =>
        {
            var box = All<TextBox>(view).Single();
            Assert.True(box.IsReadOnly);
            Assert.True(Says(view, "couldn’t open your note"));
            var before = GetForegroundWindow();
            box.Focusable = false; // It would take the keyboard, which only the GitHub test may do.
            Click(view, "Try again");
            Assert.Equal(before, GetForegroundWindow());
            Assert.False(box.IsReadOnly);
            Assert.Equal("Precious", box.Text);
            Assert.False(box.CanUndo); // Undo can't empty it.
        });
        Assert.Equal("Precious", File.ReadAllText(Note));
    });

    [Fact]
    public void TheNoteSaysWhenThereIsNoRoomToKeepAnotherVersion() => orbit.Run(() =>
    {
        var kept = Enumerable.Range(1, NoteFile.MaxKept).Select(n => Path.Combine(orbit.Folder, n == 1 ? "note.kept.txt" : $"note.kept-{n}.txt")).ToList();
        var view = new NotesTool();
        InWindow(view, () =>
        {
            var box = All<TextBox>(view).Single();
            box.Text = "Mine";
            SharedNote.Save();
            kept.ForEach(k => File.WriteAllText(k, k));
            File.WriteAllText(Note, "From another program");
            box.Text = "Mine, longer";
            Assert.True(Until(() => Says(view, "there are already 5")));
            var status = All<TextBlock>(view).Single(t => t.Text.Contains("there are already 5"));
            Assert.True(status.TextWrapping == TextWrapping.Wrap && status.TextTrimming == TextTrimming.None);
            Assert.True(status.TranslatePoint(new Point(0, status.ActualHeight), view).Y <= view.ActualHeight + 1);
            Assert.Equal("From another program", File.ReadAllText(Note));
            File.Delete(kept[4]);
            Assert.True(Until(() => File.ReadAllText(Note) == "Mine, longer")); // By itself.
            Assert.Equal("From another program", File.ReadAllText(kept[4]));
            Assert.True(Until(() => Says(view, "kept as note.kept-5.txt")));
        });
        kept.ForEach(File.Delete);
    });

    [Fact]
    public void APasteThatIsCutShortSaysSoUntilTheNextChange() => orbit.Run(() =>
    {
        var view = new NotesTool();
        InWindow(view, () =>
        {
            var box = All<TextBox>(view).Single();
            // What a paste does, without the clipboard.
            box.Text = "";
            var pasted = new string('a', NoteFile.MaxLength + 1);
            box.RaiseEvent(new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, pasted), false, DataFormats.UnicodeText));
            box.Text = pasted[..NoteFile.MaxLength];
            Assert.True(Until(() => File.Exists(Note) && new FileInfo(Note).Length == NoteFile.MaxLength && Says(view, "· Saved")));
            Assert.True(Says(view, "only the first part was pasted"));
            box.Text = pasted[..10];
            Assert.False(Says(view, "only the first part was pasted"));
        });
    });

    [Fact]
    public void ThePrompterTurnsPagesWithAnimationsOff() => orbit.Run(() =>
    {
        SharedNote.Set(string.Join("\n", Enumerable.Range(1, 40).Select(n => $"Line {n} of the script")));
        App.Host.Settings.PrompterSpeed = 90;
        var view = new PrompterTool(() => false);
        InWindow(view, () =>
        {
            var stage = All<UserControl>(view).Single(c => AutomationProperties.GetName(c) == "Script");
            var place = (TranslateTransform)All<TextBlock>(stage).First(t => t.Text.StartsWith("Line 1 ")).RenderTransform;
            var places = new HashSet<double>();
            Press(stage, Key.Space);
            Assert.True(Until(() => { places.Add(place.Y); return places.Count == 2; }));
            Assert.Contains(0, places);
            Assert.True(places.Min() < -70, $"It moved {-places.Min()}, which is less than a page.");
        });
    });

    [Fact]
    public void ThePrompterReadsPausesAndRestarts() => orbit.Run(() =>
    {
        SharedNote.Set(string.Join("\n", Enumerable.Range(1, 40).Select(n => $"Line {n} of the script")));
        App.Host.Settings.PrompterSpeed = 90;
        var view = new PrompterTool();
        InWindow(view, () =>
        {
            var before = GetForegroundWindow();
            var stage = All<UserControl>(view).Single(c => AutomationProperties.GetName(c) == "Script");
            var script = All<TextBlock>(stage).First(t => t.Text.StartsWith("Line 1 "));
            double At() => -((TranslateTransform)script.RenderTransform).Y;

            Assert.True(stage.Focusable); // Off by default for this kind of control, and without it none of these keys arrive.
            Press(stage, Key.Space);
            Assert.Equal("Pause", All<Button>(view).First().Content);
            Wait(1);
            var moved = At();
            Assert.InRange(moved, SystemParameters.ClientAreaAnimation ? 20 : 0, 100);
            Press(stage, Key.Space);
            var paused = At();
            Wait(0.3);
            Assert.Equal(paused, At());

            Press(stage, Key.Home);
            Assert.Equal(0, At());
            Press(stage, Key.Down);
            Assert.Equal(35, At());
            Press(stage, Key.Left);
            Assert.Equal(86, All<Slider>(view).Single().Value);
            Press(stage, Key.End);
            Assert.True(Says(view, "end of the script"));
            Click(view, "Read again");
            Assert.InRange(At(), 0, 1);
            Click(view, "Restart");
            Assert.Equal("Pause", All<Button>(view).First().Content); // Restarting while it reads keeps reading.
            Wait(0.5);

            view.Hidden();
            Assert.Equal(86, App.Host.Settings.PrompterSpeed);
            paused = At();
            Wait(0.3);
            Assert.Equal(paused, At()); // Nothing runs while it's hidden.

            SharedNote.Set("Short");
            view.Shown();
            Until(() => Says(view, "The whole script fits"));
            Assert.Equal(0, At());
            Assert.False(Button(view, "Read").IsEnabled);
            SharedNote.Set("");
            view.Shown();
            Assert.True(Says(view, "Write your script in Quick notes."));
            Assert.Equal(before, GetForegroundWindow());
        });
    });

    [Fact]
    public void TheStopwatchIsSavedAtEachStep() => orbit.Run(() =>
    {
        App.Host.Settings.Stopwatch = null;
        var view = new StopwatchTool();
        LapTimerState? Saved() => OrbitSettings.Load().Stopwatch;
        InWindow(view, () =>
        {
            Assert.False(Button(view, "Lap").IsEnabled);
            Assert.False(Button(view, "Reset").IsEnabled);
            Press(view, Key.S);
            Assert.True(Saved()!.Running);
            Assert.True(Until(() => Says(view, "0:00.3"), 2));
            Press(view, Key.L);
            Assert.True(Says(view, "Lap 1"));
            Assert.Single(Saved()!.Laps!);
            Click(view, "Stop");
            Assert.False(Saved()!.Running);
            Press(view, Key.L); // Only while it's running.
            Assert.Single(Saved()!.Laps!);
            Press(view, Key.R);
            Assert.Null(Saved());
            Assert.True(Says(view, "0:00.0"));
            Click(view, "Undo");
            Assert.True(Says(view, "Lap 1"));
            Click(view, "Resume");

            view.Hidden();
            var time = All<TextBlock>(view).First(t => t.FontSize == 38);
            var shown = time.Text;
            Wait(0.4);
            Assert.Equal(shown, time.Text); // Nothing draws while it can't be seen.
        });

        // Orbit quits and opens again.
        App.Host.Settings.Stopwatch = Saved();
        Wait(0.5);
        view = new StopwatchTool();
        InWindow(view, () =>
        {
            Assert.True(Says(view, "Lap 1"));
            Assert.True(Until(() => Says(view, "0:01."), 3));
            Click(view, "Stop");
            Click(view, "Reset");
        });
    });

    [Fact]
    public void TheStopwatchGoesByTheDateOnlyOnceAfterWindowsRestarts() => orbit.Run(() =>
    {
        var now = UptimeClock.Now();
        App.Host.Settings.Stopwatch = new(5_000, true, now.Uptime + 1_000_000, now.Now.AddSeconds(-100), now.Boot - 1, [2_000]);
        App.Host.Save();
        _ = new StopwatchTool(); // Opening it is enough. Orbit could close without another word.
        var saved = OrbitSettings.Load().Stopwatch!;
        Assert.Equal((now.Boot, true), (saved.Boot, saved.Running));
        Assert.InRange(saved.Banked, 105_000, 110_000);
        Assert.InRange(saved.Uptime, now.Uptime, now.Uptime + 5_000);
        Assert.Equal([2_000], saved.Laps!);
        App.Host.Settings.Stopwatch = null;
        App.Host.Save();
    });

    [HostedFact]
    public void EachToolWorksFromTheKeyboardInOrbit() => orbit.Run(() =>
    {
        var island = new IslandWindow();
        island.Show();
        try
        {
            island.SearchTools();
            Assert.True(Until(() => island.IsActive && Keyboard.FocusedElement is TextBox));
            var tools = All<ToolsView>(island).Single();
            Find("jot");
            Assert.True(Until(() => Name(Keyboard.FocusedElement) == "Note"));
            ((TextBox)Keyboard.FocusedElement).Text = string.Join("\n", Enumerable.Range(1, 40).Select(n => $"Line {n}"));
            Press((UIElement)Keyboard.FocusedElement, Key.Escape);
            Assert.True(Until(() => Name(Keyboard.FocusedElement).StartsWith("Search")));
            Assert.StartsWith("Line 1\n", File.ReadAllText(Note));

            Find("teleprompter");
            Assert.True(Until(() => Name(Keyboard.FocusedElement) == "Script"));
            Press((UIElement)Keyboard.FocusedElement, Key.Space);
            Assert.True(Says(tools, "Pause") || All<Button>(tools).Any(b => b.Content as string == "Pause"));
            ((UIElement)Keyboard.FocusedElement).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Assert.Equal("Pause", (Keyboard.FocusedElement as Button)?.Content);

            // Another window takes over, and the prompter lets it.
            var other = new Window { Width = 200, Height = 100, Left = 0, Top = 500, Content = new TextBox() };
            other.Show();
            other.Activate();
            Assert.True(Until(() => other.IsActive));
            Wait(1.5);
            Assert.True(other.IsActive);
            Assert.Contains(All<Button>(tools), b => b.Content as string == "Pause");
            other.Close();

            island.SearchTools();
            Assert.True(Until(() => island.IsActive && Name(Keyboard.FocusedElement).StartsWith("Search")));
            Find("chronometer");
            Assert.True(Until(() => (Keyboard.FocusedElement as Button)?.Content as string == "Start"));
            Press((UIElement)Keyboard.FocusedElement, Key.S);
            Wait(0.1); // Stopped within one tick of Windows' clock, it would still be at zero.
            var lap = Button(tools, "Lap");
            lap.Focus();
            Assert.True(lap.IsKeyboardFocused);
            Press(lap, Key.S); // Turns Lap off, so the keyboard needs somewhere to go.
            Assert.True(Until(() => (Keyboard.FocusedElement as Button)?.Content as string == "Resume"));
            Press((UIElement)Keyboard.FocusedElement, Key.R);
            Assert.True(Until(() => (Keyboard.FocusedElement as Button)?.Content as string == "Start"));
            var undo = Button(tools, "Undo");
            undo.Focus();
            undo.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(Until(() => (Keyboard.FocusedElement as Button)?.Content as string == "Resume"));

            void Find(string words)
            {
                var box = (TextBox)Keyboard.FocusedElement;
                box.Text = words;
                var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                box.RaiseEvent(enter);
                Assert.True(enter.Handled);
            }
        }
        finally { island.Close(); }

        static string Name(IInputElement? element) => element is DependencyObject target ? AutomationProperties.GetName(target) : "";
    });
}
