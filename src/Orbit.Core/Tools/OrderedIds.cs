namespace Orbit.Core.Tools;

/// <summary>
/// The user's own order for tabs and favourite tools. Saved lists can name things this version doesn't have,
/// so every list is checked against what exists before it's used.
/// </summary>
public static class OrderedIds
{
    public const string PagePrefix = "page:", ToolPrefix = "tool:";
    public const int MaxTabs = 6;

    /// <summary>The Tools page always has a tab, so everything else stays reachable.</summary>
    public const string ToolsTab = PagePrefix + "tools";

    public static readonly IReadOnlyList<string> DefaultTabs =
        [PagePrefix + "music", PagePrefix + "shelf", PagePrefix + "focus", PagePrefix + "awake", PagePrefix + "usage", ToolsTab];

    /// <summary>What My tools holds until the user edits it. New tools appear in All tools and search without changing it.</summary>
    public static readonly IReadOnlyList<string> DefaultFavourites =
        ["launcher", "clipboard", "notes", "snippets", "app-volume", "world-clocks", "math-pad", "text-cleanup", "dev-tools", "compare-text"];

    /// <summary>Drops unknown and repeated ids. Null means the user hasn't changed anything, so the defaults apply.</summary>
    public static List<string> Clean(IEnumerable<string?>? saved, IReadOnlyList<string> defaults, IReadOnlySet<string> known) =>
        (saved ?? defaults).OfType<string>().Where(known.Contains).Distinct().ToList();

    public static List<string> Tabs(IEnumerable<string?>? saved, IReadOnlySet<string> known)
    {
        var tabs = Clean(saved, DefaultTabs, known);
        var at = tabs.IndexOf(ToolsTab);
        if (at >= 0) tabs.RemoveAt(at);
        if (tabs.Count >= MaxTabs) tabs.RemoveRange(MaxTabs - 1, tabs.Count - MaxTabs + 1);
        tabs.Insert(at < 0 ? tabs.Count : Math.Min(at, tabs.Count), ToolsTab);
        return tabs;
    }

    /// <summary>Adds a tab. A full bar needs <paramref name="replace"/>, the tab that gives up its place.</summary>
    /// <returns>False when nothing changed.</returns>
    public static bool Pin(List<string> tabs, string id, string? replace = null)
    {
        if (tabs.Contains(id)) return false;
        if (replace is null)
        {
            if (tabs.Count >= MaxTabs) return false;
            tabs.Add(id);
            return true;
        }
        var at = replace == ToolsTab ? -1 : tabs.IndexOf(replace);
        if (at < 0) return false;
        tabs[at] = id;
        return true;
    }

    public static bool Unpin(List<string> tabs, string id) => id != ToolsTab && tabs.Remove(id);

    public static bool Move<T>(List<T> items, int from, int offset)
    {
        var to = from + offset;
        if (from < 0 || from >= items.Count || to < 0 || to >= items.Count || offset == 0) return false;
        var item = items[from];
        items.RemoveAt(from);
        items.Insert(to, item);
        return true;
    }
}
