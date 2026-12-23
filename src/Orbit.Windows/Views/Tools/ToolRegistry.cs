using Orbit.Core.Settings;
using Orbit.Core.Tools;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Views.Tools;

/// <summary>
/// A tool in Tools. To add one, add a line to <see cref="ToolRegistry.All"/>.
/// <paramref name="Id"/> is saved in people's settings, so never change or reuse it.
/// </summary>
/// <param name="Keywords">Words people might search for, beyond the name.</param>
/// <param name="Create">Called once, the first time the tool is opened.</param>
internal sealed record ToolEntry(string Id, string Name, string Glyph, string Keywords, Func<IslandView> Create)
{
    public string TabId { get; } = OrderedIds.ToolPrefix + Id;
}

/// <summary>One of Orbit's main pages, as a tab and in search.</summary>
internal sealed record PageEntry(IslandTab Tab, string TabId, string Name, string Glyph, string Keywords);

internal static class ToolRegistry
{
    public static readonly IReadOnlyList<ToolEntry> All =
    [
        new("launcher", "Launcher", Glyphs.Launcher, "apps programs shortcuts start open run pin", () => new LauncherTool()),
        new("clipboard", "Clipboard", Glyphs.Clipboard, "copy paste history copied text", () => new ClipboardTool()),
        new("snippets", "Snippets", Glyphs.Snippet, "text templates signature canned replies expansion copy", () => new SnippetsTool()),
        new("notes", "Quick notes", Glyphs.Note, "notepad scratchpad write jot memo draft script", () => new NotesTool()),
        new("prompter", "Prompter", Glyphs.Prompter, "teleprompter autocue script speech read scroll present", () => new PrompterTool()),
        new("app-volume", "App volume", Glyphs.Volume, "audio sound mixer mute speakers output", () => new VolumeTool()),
        new("world-clocks", "World clocks", Glyphs.Globe, "time zones timezone utc gmt city meeting planner", () => new ClocksTool()),
        new("stopwatch", "Stopwatch", Glyphs.Stopwatch, "laps splits elapsed time chronometer count up", () => new StopwatchTool()),
        new("math-pad", "Math pad", Glyphs.Calculator, "calculator maths sums convert percent units variables", () => new MathTool()),
        new("text-cleanup", "Text cleanup", Glyphs.Text, "trim deduplicate sort lines case whitespace", () => new CleanupTool()),
        new("dev-tools", "Dev tools", Glyphs.Code, "developer json format minify url base64 uuid guid sha256 hash unix timestamp", () => new DevTool()),
        new("compare-text", "Compare text", Glyphs.Compare, "diff differences changes revisions side by side", () => new CompareTool()),
        new("convert-zip", "Convert & zip", Glyphs.Convert, "image photo picture jpeg jpg png heic tiff pdf webp archive compress files folders", () => new ConvertTool()),
        new("audio-mic", "Audio & mic", Glyphs.Microphone, "sound microphone speakers headphones headset input output volume mute unmute", () => new AudioTool(DeviceSources.Audio)),
        new("system-stats", "System stats", Glyphs.Stats, "cpu processor memory ram disk drive network speed battery performance monitor", () => new StatsTool(DeviceSources.System)),
        new("devices", "Devices", Glyphs.Devices, "bluetooth battery level charge headphones mouse keyboard connected", () => new DevicesTool(DeviceSources.Devices)),
    ];

    public static readonly IReadOnlyList<PageEntry> Pages =
    [
        new(IslandTab.Music, "page:music", "Music", Glyphs.Music, "media player song track spotify play pause"),
        new(IslandTab.Shelf, "page:shelf", "Shelf", Glyphs.Shelf, "files drop drag hold"),
        new(IslandTab.Focus, "page:focus", "Focus", Glyphs.Focus, "timer pomodoro break countdown"),
        new(IslandTab.Awake, "page:awake", "Awake", Glyphs.Awake, "keep awake sleep display caffeine"),
        new(IslandTab.Usage, "page:usage", "AI usage", Glyphs.Usage, "chatgpt openai codex claude tokens limits allowance cost"),
        new(IslandTab.Tools, OrderedIds.ToolsTab, "Tools", Glyphs.Tools, "search"),
        new(IslandTab.Settings, "page:settings", "Settings", Glyphs.Settings, "preferences options highlight colour color startup sign in hover"),
    ];

    private static readonly Dictionary<string, ToolEntry> ById = All.ToDictionary(t => t.Id); // Throws if two tools share an id.

    public static readonly IReadOnlySet<string> ToolIds = ById.Keys.ToHashSet();

    /// <summary>Everything that can sit in the tab bar. Settings has its own place there.</summary>
    public static readonly IReadOnlySet<string> TabIds =
        All.Select(t => t.TabId).Concat(Pages.Where(p => p.Tab != IslandTab.Settings).Select(p => p.TabId)).ToHashSet();

    public static ToolEntry Tool(string id) => ById[id];
    public static PageEntry Page(IslandTab tab) => Pages.First(p => p.Tab == tab);

    public static IEnumerable<PageEntry> PagesWithoutTabs(IReadOnlyList<string> tabs) =>
        Pages.Where(p => p.Tab != IslandTab.Settings && !tabs.Contains(p.TabId));

    public static (string Name, string Glyph) Tab(string id)
    {
        if (All.FirstOrDefault(t => t.TabId == id) is { } tool) return (tool.Name, tool.Glyph);
        var page = Pages.First(p => p.TabId == id);
        return (page.Name, page.Glyph);
    }
}

/// <summary>The user's tab bar and My tools, kept in settings.</summary>
public sealed class ToolLayout(OrbitSettings settings, Action save)
{
    public event Action? Changed;

    public List<string> Tabs => OrderedIds.Tabs(settings.Tabs, ToolRegistry.TabIds);
    public List<string> Favourites => OrderedIds.Clean(settings.FavouriteTools, OrderedIds.DefaultFavourites, ToolRegistry.ToolIds);

    public void Pin(string id, string? replace = null) => EditTabs(tabs => OrderedIds.Pin(tabs, id, replace));
    public void Unpin(string id) => EditTabs(tabs => OrderedIds.Unpin(tabs, id));
    public void MoveTab(string id, int offset) => EditTabs(tabs => OrderedIds.Move(tabs, tabs.IndexOf(id), offset));

    public void ToggleFavourite(string id) => EditFavourites(list => { if (!list.Remove(id)) list.Add(id); return true; });
    public void MoveFavourite(string id, int offset) => EditFavourites(list => OrderedIds.Move(list, list.IndexOf(id), offset));

    public void ResetTabs()
    {
        settings.Tabs = null;
        Saved();
    }

    public void ResetFavourites()
    {
        settings.FavouriteTools = null;
        Saved();
    }

    private void EditTabs(Func<List<string>, bool> edit)
    {
        var tabs = Tabs;
        if (!edit(tabs)) return;
        settings.Tabs = tabs;
        Saved();
    }

    private void EditFavourites(Func<List<string>, bool> edit)
    {
        var list = Favourites;
        if (!edit(list)) return;
        settings.FavouriteTools = list;
        Saved();
    }

    private void Saved()
    {
        save();
        Changed?.Invoke();
    }
}
