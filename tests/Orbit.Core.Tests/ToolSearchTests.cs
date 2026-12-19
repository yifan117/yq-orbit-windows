using Orbit.Core.Settings;
using Orbit.Core.Tools;

namespace Orbit.Core.Tests;

public class ToolSearchTests
{
    private static readonly SearchItem[] Items =
    [
        new(SearchKind.Tool, "clipboard", "Clipboard", "copy paste history"),
        new(SearchKind.Tool, "world-clocks", "World clocks", "time zones timezone utc city"),
        new(SearchKind.Tool, "dev-tools", "Dev tools", "json unix timestamp base64"),
        new(SearchKind.Tool, "compare-text", "Compare text", "diff changes"),
        new(SearchKind.App, @"C:\Apps\Clock.exe", "Clock", ""),
        new(SearchKind.Page, "page:focus", "Focus", "timer pomodoro break"),
        new(SearchKind.Snippet, "clocks", "clocks", "See you at nine"),
        new(SearchKind.Snippet, "sig", "sig", "Kind regards, timer pomodoro"),
    ];

    private static string[] Find(string query) => ToolSearch.Find(query, Items).Select(i => i.Id).ToArray();

    [Theory]
    [InlineData("timezone", "world-clocks")]
    [InlineData("time zones", "world-clocks")]
    [InlineData("  WORLD   clo ", "world-clocks")]
    [InlineData("json", "dev-tools")]
    [InlineData("pomodoro", "page:focus")]
    [InlineData("SIG", "sig")]
    [InlineData("clocks", "clocks")] // An exact snippet shortcut beats a tool with that word in its name.
    [InlineData("clock", @"C:\Apps\Clock.exe")]
    public void BestMatchComesFirst(string query, string expected) => Assert.Equal(expected, Find(query)[0]);

    [Fact]
    public void NamesBeatPurposeAndEveryWordHasToMatch()
    {
        Assert.Equal(["clipboard", @"C:\Apps\Clock.exe", "clocks", "world-clocks"], Find("cl"));
        Assert.Empty(Find("world json"));
        Assert.Empty(Find("   "));
        Assert.Empty(Find("zzz"));
        Assert.Equal(["page:focus", "sig"], Find("pomodoro"));
    }

    [Fact]
    public void AwkwardQueriesAreOnlyEverText()
    {
        foreach (var query in new[] { "\0", "%TEMP%", "& calc.exe", "\\\\server\\share", "(.*)+$", "\uD83D", new string('a', 100_000) })
            Assert.Empty(Find(query));
    }

    [Fact]
    public void TabsUseDefaultsUntilEdited()
    {
        var known = new HashSet<string>(OrderedIds.DefaultTabs) { "tool:math-pad" };
        Assert.Equal(OrderedIds.DefaultTabs, OrderedIds.Tabs(null, known));
        Assert.Equal([OrderedIds.ToolsTab], OrderedIds.Tabs([], known));
        Assert.Equal(["page:music", OrderedIds.ToolsTab, "tool:math-pad"],
            OrderedIds.Tabs(["tool:removed", "page:music", null, "page:tools", "page:music", "tool:math-pad"], known));
    }

    [Fact]
    public void ToolsKeepsItsTabInAnOverfullBar()
    {
        var many = Enumerable.Range(0, 9).Select(i => $"tool:{i}").ToList();
        var known = new HashSet<string>(many) { OrderedIds.ToolsTab };
        var tabs = OrderedIds.Tabs(many, known);
        Assert.Equal(OrderedIds.MaxTabs, tabs.Count);
        Assert.Equal(OrderedIds.ToolsTab, tabs[^1]);
        Assert.Equal(OrderedIds.MaxTabs, OrderedIds.Tabs([.. many, OrderedIds.ToolsTab], known).Count);
        Assert.Equal(OrderedIds.ToolsTab, OrderedIds.Tabs([OrderedIds.ToolsTab, .. many], known)[0]);
    }

    [Fact]
    public void PinningAFullBarReplacesTheChosenTab()
    {
        var tabs = OrderedIds.DefaultTabs.ToList();
        Assert.False(OrderedIds.Pin(tabs, "tool:math-pad"));
        Assert.False(OrderedIds.Pin(tabs, "tool:math-pad", OrderedIds.ToolsTab));
        Assert.False(OrderedIds.Pin(tabs, "tool:math-pad", "tool:gone"));
        Assert.True(OrderedIds.Pin(tabs, "tool:math-pad", "page:shelf"));
        Assert.Equal("tool:math-pad", tabs[1]);
        Assert.False(OrderedIds.Pin(tabs, "tool:math-pad", "page:music"));
        Assert.False(OrderedIds.Unpin(tabs, OrderedIds.ToolsTab));
        Assert.True(OrderedIds.Unpin(tabs, "page:music"));
        Assert.True(OrderedIds.Pin(tabs, "page:shelf"));
        Assert.True(OrderedIds.Move(tabs, 0, 1));
        Assert.Equal("tool:math-pad", tabs[1]);
        Assert.False(OrderedIds.Move(tabs, 0, -1));
        Assert.False(OrderedIds.Move(tabs, -1, 1));
    }

    [Fact]
    public void SnippetsHaveLimitsAndUniqueShortcuts()
    {
        var list = new SnippetList();
        Assert.Null(list.Set(" Sig ", "Kind regards\nSam"));
        Assert.Null(list.Set("sig", "Thanks"));
        Assert.Equal(new Snippet("sig", "Thanks"), Assert.Single(list.Items));
        Assert.NotNull(list.Set("", "x"));
        Assert.NotNull(list.Set("x", " \n"));
        Assert.NotNull(list.Set("two\nlines", "x"));
        Assert.NotNull(list.Set(new string('a', 37), "x"));
        Assert.NotNull(list.Set("x", new string('a', SnippetList.MaxText + 1)));
        for (var i = 1; i < SnippetList.MaxItems; i++) Assert.Null(list.Set($"s{i}", "x"));
        Assert.NotNull(list.Set("one more", "x"));
        Assert.Null(list.Set("s1", "still editable"));
        Assert.Equal(SnippetList.MaxItems, list.Items.Count);
        Assert.Equal("Kind regards", new Snippet("a", "\n  Kind regards\r\nSam").Preview);
    }

    [Fact]
    public void RenamingASnippetNeverLeavesTwo()
    {
        var list = new SnippetList([new("a", "1"), new("b", "2"), new("c", "3")]);
        Assert.Null(list.Set("d", "1", editing: "a"));
        Assert.Equal(["d", "b", "c"], list.Items.Select(s => s.Shortcut));
        Assert.Null(list.Set("C", "new", editing: "b"));
        Assert.Equal([new("d", "1"), new("C", "new")], list.Items);
        Assert.Null(list.Set("e", "5", editing: "already removed"));
        Assert.True(list.Remove("E"));
        Assert.False(list.Remove("E"));
    }

    [Theory]
    [InlineData(@"\\server\share\app.exe")]
    [InlineData("//server/share/app.exe")]
    [InlineData(@"\\?\C:\Apps\app.exe")]
    [InlineData(@"\\.\C:\Apps\app.exe")]
    [InlineData(@"\??\C:\Apps\app.exe")]
    [InlineData(@"C:app.exe")]
    [InlineData("app.exe")]
    [InlineData(@"..\app.exe")]
    [InlineData("https://example.com/app.exe")]
    [InlineData("file:///C:/Apps/app.exe")]
    [InlineData("shell:startup")]
    [InlineData("\"C:\\Apps\\app.exe\" /run")]
    [InlineData("C:\\Apps\\app.exe\" /run .exe")]
    [InlineData(@"C:\Apps\notes.txt:app.exe")]
    [InlineData("C:\\Apps\\app\n.exe")]
    [InlineData("C:\\Apps\\app\0.exe")]
    [InlineData(@"C:\Apps\run.bat")]
    [InlineData(@"C:\Apps\run.cmd")]
    [InlineData(@"C:\Apps\run.ps1")]
    [InlineData(@"C:\Apps\run.vbs")]
    [InlineData(@"C:\Apps\run.js")]
    [InlineData(@"C:\Apps\run.hta")]
    [InlineData(@"C:\Apps\run.scr")]
    [InlineData(@"C:\Apps\setup.msi")]
    [InlineData(@"C:\Apps\app.exe.bat")]
    [InlineData(@"C:\Apps\app.exe.bat. ")]
    [InlineData(@"C:\Apps")]
    [InlineData("")]
    [InlineData(null)]
    public void LauncherRefusesAnythingButALocalAppOrShortcut(string? path)
    {
        Assert.NotNull(LauncherList.Check(path, out _));
        Assert.Empty(new LauncherList([path]).Items);
    }

    [Theory]
    [InlineData(@"C:\Program Files\A & B (100%) ^test; 'x', %TEMP%\app.exe")]
    [InlineData(@"C:\Apps\Ünïcødé 日本 🚀.lnk")]
    [InlineData(@"C:\Apps\Game.URL")]
    [InlineData(@"C:\Apps\Tool.appref-ms")]
    public void LauncherKeepsSpecialNamesExactly(string path)
    {
        Assert.Null(LauncherList.Check(path, out var kept));
        Assert.Equal(path, kept);
    }

    [Fact]
    public void LauncherCanonicalisesAndHidesDisguises()
    {
        Assert.Null(LauncherList.Check(@"C:/Apps/Sub/..\App.exe. ", out var path));
        Assert.Equal(@"C:\Apps\App.exe", path);
        Assert.Equal("invoicetxt", LauncherList.DisplayName("C:\\Apps\\invoice\u202Etxt.exe"));
        Assert.Equal("\u202E.exe", LauncherList.DisplayName("C:\\Apps\\\u202E.exe"));
    }

    [Fact]
    public void LauncherListStaysUniqueLimitedAndOrdered()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory)!;
        var list = new LauncherList();
        Assert.Null(list.Add([root + "a.exe", root + "A.EXE", root + "b.lnk"]));
        Assert.NotNull(list.Add([root + "c.bat", root + "c.exe"]));
        Assert.Equal([root + "a.exe", root + "b.lnk", root + "c.exe"], list.Items);
        Assert.True(list.Move(root + "c.exe", -1));
        Assert.False(list.Move(root + "a.exe", -1));
        Assert.True(list.Remove(root + "A.exe"));
        Assert.Equal([root + "c.exe", root + "b.lnk"], list.Items);
        Assert.NotNull(list.Add(Enumerable.Range(0, 60).Select(i => $"{root}{i}.exe")));
        Assert.Equal(LauncherList.MaxItems, list.Items.Count);
    }

    private const string Beta1 = """
        {
          "FocusMinutes": 40, "BreakMinutes": 7, "AutoCycle": true, "KeepDisplayOn": true, "Highlight": "Mint", "OpenOnHover": true,
          "Floating": true, "PillX": 400, "PillY": 200, "ClipboardHistory": true, "LocalUsageHistory": true, "CheckClaude": true,
          "CheckChatGPT": true, "OpenAIRate": "Astra", "AnthropicRate": "Opus", "WorldZones": "Asia/Tokyo", "TwentyFourHour": true,
          "Shelf": ["C:\\a.txt"], "FocusHistory": ["2026-12-19T10:00:00+10:30"], "AwakeUntil": "2026-12-19T12:00:00+10:30"
        }
        """;

    [Fact]
    public void SettingsFromBeta1KeepEverything()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "settings.json");
        File.WriteAllText(path, Beta1);
        var settings = OrbitSettings.Load(path);
        Assert.Null(settings.Tabs);
        Assert.Null(settings.FavouriteTools);
        settings.Save();
        Assert.False(File.Exists(Path.Combine(temp.Path, "settings.damaged.json")));
        using var before = System.Text.Json.JsonDocument.Parse(Beta1);
        using var after = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        foreach (var property in before.RootElement.EnumerateObject())
            Assert.Equal(property.Value.ToString().Replace(" ", ""), System.Text.RegularExpressions.Regex.Replace(after.RootElement.GetProperty(property.Name).ToString(), @"\s", ""));
    }

    [Fact]
    public void OneBadSettingDoesNotCostTheRest()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "settings.json");
        var damaged = """
            {"FocusMinutes": 40, "Highlight": null, "Shelf": null, "OpenAIRate": "Gone", "Tabs": 7, "FavouriteTools": ["math-pad", null],
             "LauncherApps": ["\\\\server\\x.exe", null, "C:\\a.exe"], "Snippets": [null, {"Shortcut": "a"}, {"Shortcut": "sig", "Text": "Hi"}]}
            """;
        File.WriteAllText(path, damaged);
        var settings = OrbitSettings.Load(path);
        Assert.Equal(40, settings.FocusMinutes);
        Assert.Null(settings.Tabs);
        Assert.Equal([@"C:\a.exe"], settings.LauncherApps);
        Assert.Equal([new Snippet("sig", "Hi")], settings.Snippets);
        settings.Save();
        Assert.Equal(damaged, File.ReadAllText(Path.Combine(temp.Path, "settings.damaged.json")));
        Assert.Equal(40, OrbitSettings.Load(path).FocusMinutes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{ not json")]
    [InlineData("""{"Tabs": 1, "Tabs": 2}""")]
    public void UnreadableSettingsStartFreshAndAreKept(string text)
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "settings.json");
        File.WriteAllText(path, text);
        var settings = OrbitSettings.Load(path);
        Assert.Equal(25, settings.FocusMinutes);
        settings.Save();
        if (text != "null") Assert.Equal(text, File.ReadAllText(Path.Combine(temp.Path, "settings.damaged.json")));
    }
}
