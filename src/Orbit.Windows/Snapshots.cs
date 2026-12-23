#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Orbit.Core.Awake;
using Orbit.Core.Settings;
using Orbit.Core.Usage;
using Orbit.Windows.Platform;
using Orbit.Windows.Views;
using Orbit.Windows.Views.Tools;

namespace Orbit.Windows;

/// <summary>
/// Renders each page to a PNG with made-up data: <c>Orbit.exe --snapshots FOLDER</c>. Only Orbit's own
/// window is drawn, so captures never include the desktop, real files or a media account.
/// </summary>
internal static class Snapshots
{
    public static async Task RunAsync(App app, string folder)
    {
        folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(Path.Combine(folder, "data"));
        Environment.SetEnvironmentVariable("ORBIT_DATA_DIR", Path.Combine(folder, "data"));
        var host = new OrbitHost(app.Dispatcher, OrbitSettings.Load(Path.Combine(folder, "data", "settings.json")));
        App.Host = host;
        App.ApplyHighlight("Peach");
        try
        {
            var island = new IslandWindow { Left = -4000 };
            island.Show();
            await Save(island, folder, "00-pill-idle");
            for (var step = 1; step <= GuideView.Steps; step++)
            {
                if (step == 1) island.StartGuide();
                else ((GuideView)island.Page.Content).Go(step);
                await Save(island, folder, $"05-guide-{step}");
            }
            host.Settings.ShowGuide = false;
            island.Collapse();
            host.Media.Current = new NowPlaying("Solar Drift", "Orbit Sessions", "Fixture", "Spotify", true, true, true, true, null,
                TimeSpan.FromSeconds(72), TimeSpan.FromSeconds(212), DateTimeOffset.Now, 1);
            host.Timer.SetMinutes(26);
            host.Timer.SetMinutes(25);
            await Save(island, folder, "01-pill-music");

            await Tab(IslandTab.Music, "10-music");
            await Tab(IslandTab.Shelf, "20-shelf-empty");
            var files = new[] { "Storyboard.pdf", "Outline.txt", "A very long file name that has to be trimmed before it reaches the buttons.docx" }
                .Select(n => Path.Combine(folder, "data", n)).ToList();
            foreach (var file in files) File.WriteAllText(file, "");
            host.Shelf.Add(files);
            await Tab(IslandTab.Shelf, "21-shelf");
            await Tab(IslandTab.Focus, "30-focus");
            host.Timer.Toggle();
            await Tab(IslandTab.Focus, "31-focus-running");
            host.Timer.Reset();
            await Tab(IslandTab.Awake, "40-awake");
            host.Settings.KeepDisplayOn = true;
            host.Awake.Start(DurationChoice.For(60), true);
            await Tab(IslandTab.Awake, "41-awake-running");
            host.Awake.Stop();

            await Tab(IslandTab.Usage, "50-usage-off");
            var view = (UsageView)island.Page.Content;
            var now = DateTimeOffset.Now;
            view.Preview(
                [new RateWindow("Codex", 34, 300, now.AddHours(3)), new RateWindow("Codex", 61, 10_080, now.AddDays(4))],
                [new RateWindow("Claude", 88, 300, now.AddMinutes(42)), new RateWindow("Claude", 22, 10_080, now.AddDays(2))],
                History(DateOnly.FromDateTime(now.DateTime)));
            await Save(island, folder, "51-usage");

            SampleDevices.Use(); // Before Tools opens, so no picture can name a real device.
            await Tab(IslandTab.Tools, "60-tools");
            var tools = (ToolsView)island.Page.Content;
            foreach (var text in new[] { "https://example.com/orbit", "Meeting notes\nSecond line", "0.1.0" }) host.Clipboard.Record(text, now);
            var index = 61;
            foreach (var pinned in new[] { "Notes.exe", "Photo editor.lnk" }) File.WriteAllText(Path.Combine(folder, "data", pinned), "");
            host.Launcher.Add(new[] { "Notes.exe", "Photo editor.lnk", "Old game.exe" }.Select(n => Path.Combine(folder, "data", n)));
            host.Snippets.Set("sig", "Kind regards,\nSam Example");
            host.Snippets.Set("addr", "1 Example Street, Adelaide SA 5000");
            foreach (var (query, name) in new[] { ("a", "search"), ("timezone", "search-purpose"), ("nothing like this", "search-empty") })
            {
                tools.Query = query;
                await Save(island, folder, "60-" + name);
            }
            tools.Query = "";
            foreach (var tool in ToolRegistry.All)
            {
                if (tool.Id == "app-volume") continue; // Would show the apps really playing sound.
                tools.Open(tool.Id);
                if (tool.Id == "system-stats") // Speeds need two readings.
                {
                    await Task.Delay(1100);
                    tools.Refresh();
                }
                await Save(island, folder, $"{index++}-{tool.Id}");
            }
            tools.Edit();
            await Save(island, folder, "69-edit");
            host.Layout.Pin("tool:math-pad", "page:shelf");
            tools.Open("math-pad");
            await Save(island, folder, "69-pinned-tab");
            foreach (var (tool, page) in new[] { ("compare-text", "music"), ("world-clocks", "focus"), ("text-cleanup", "awake"), ("app-volume", "usage") })
                host.Layout.Pin("tool:" + tool, "page:" + page);
            await Save(island, folder, "69-pinned-tabs-full");
            host.Layout.ResetTabs();
            await Tab(IslandTab.Settings, "70-settings");

            host.Settings.Floating = true;
            (host.Settings.PillX, host.Settings.PillY) = (400, 200);
            island.Close();
            island = new IslandWindow();
            island.Show();
            await Save(island, folder, "80-pill-floating");
            await Tab(IslandTab.Music, "81-music-floating");
            island.Close();

            async Task Tab(IslandTab tab, string name)
            {
                island.Expand(tab);
                await Save(island, folder, name);
            }
        }
        finally { host.Dispose(); }
    }

    private static TokenHistory History(DateOnly today)
    {
        var history = new TokenHistory();
        for (var i = 0; i < 14; i++)
        {
            if (i == 5) continue;
            history.CodexDays[today.AddDays(-i)] = new TokenMix(90_000 + i * 11_000, 900_000 + i % 4 * 400_000, 0, 12_000 + i * 900);
            history.ClaudeDays[today.AddDays(-i)] = new TokenMix(8_000, 1_500_000 + i % 3 * 700_000, 60_000, 21_000);
        }
        return history;
    }

    private static async Task Save(Window window, string folder, string name)
    {
        await Task.Delay(260); // Let the opening animation finish.
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        const double scale = 2;
        var root = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * scale), (int)Math.Ceiling(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }
}
#endif
