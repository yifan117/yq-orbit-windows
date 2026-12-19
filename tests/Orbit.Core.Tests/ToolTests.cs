using Orbit.Core.Clipboard;
using Orbit.Core.Settings;
using Orbit.Core.Shelf;
using Orbit.Core.Tools;

namespace Orbit.Core.Tests;

public class ToolTests
{
    private static string[] Results(string text) => MathPad.Evaluate(text).Select(a => a.Text).ToArray();

    [Fact]
    public void MathPadHandlesVariablesPercentagesAndUnits()
    {
        Assert.Equal(["120", "138", "60"], Results("base = 120\nbase + 15%\nbase / 2"));
        Assert.Equal(["12.5", "6", "75", "7.5"], Results("price = 12.50\ncount = 6\nprice * count\n10% of ans"));
        Assert.Equal(["6.2137119224 mi", "1.5 h"], Results("10 km to mi\n90 min in h"));
        Assert.Equal(["2000", "14"], Results("2k # thousands\n(3 + 4) × 2"));
        Assert.Equal(["7", "17"], Results("7\nline1 + 10"));
    }

    [Fact]
    public void MathPadReportsErrorsPerLine()
    {
        var answers = MathPad.Evaluate("1/0\nfoo + 1\n10 km to kg\n(1\nok = 3");
        Assert.Equal(["Division by zero", "Unknown name", "Check expression", "Missing )", "3"], answers.Select(a => a.Text));
        Assert.Equal([true, true, true, true, false], answers.Select(a => a.Error));
        Assert.True(MathPad.Evaluate(new string('1', 9000)).Single().Error);
    }

    [Fact]
    public void TextCleanupChainsSteps()
    {
        var output = TextCleanup.Apply([TextStep.Trim, TextStep.DropBlank, TextStep.Unique, TextStep.SortAscending, TextStep.Number],
            "  pear \n\napple\npear\n Banana");
        Assert.Equal("1. apple\n2. Banana\n3. pear", output);
        Assert.Equal("Creme brulee", TextCleanup.Apply([TextStep.RemoveAccents], "Crème brûlée"));
        Assert.Equal("a, b", TextCleanup.Apply([TextStep.JoinCommas], "a\nb"));
    }

    [Fact]
    public void DevToolsKeepJsonTokensIntact()
    {
        var pretty = DevTools.Run(DevAction.FormatJson, """{"big":12345678901234567890,"a":[1,2],"e":{}}""");
        Assert.Equal("{\n  \"big\": 12345678901234567890,\n  \"a\": [\n    1,\n    2\n  ],\n  \"e\": {}\n}", pretty);
        Assert.Equal("""{"a":"x y"}""", DevTools.Run(DevAction.MinifyJson, "{ \"a\" : \"x y\" }"));
        Assert.Throws<TransformException>(() => DevTools.Run(DevAction.FormatJson, "{\"a\":1,}"));
    }

    [Fact]
    public void DevToolsDetectAndConvert()
    {
        Assert.Equal(DevAction.UnixToDate, DevTools.Guess("1766102400"));
        Assert.Equal(DevAction.DateToUnix, DevTools.Guess("2025-12-19T00:00:00Z"));
        Assert.Equal(DevAction.Base64Decode, DevTools.Guess("aGVsbG8="));
        Assert.Equal("1766102400", DevTools.Run(DevAction.DateToUnix, "2025-12-19T00:00:00Z"));
        Assert.StartsWith("2025-12-19T00:00:00.000Z", DevTools.Run(DevAction.UnixToDate, "1766102400000"));
        Assert.Equal("hello", DevTools.Run(DevAction.Detect, "aGVsbG8="));
        Assert.Equal("a%20b%26c", DevTools.Run(DevAction.UrlEncode, "a b&c"));
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", DevTools.Run(DevAction.Sha256, "hello"));
        Assert.Equal(3, DevTools.Uuids(3).Split('\n').Length);
    }

    [Fact]
    public void LineDiffGroupsChanges()
    {
        var result = LineDiff.Compare("a\nb\nc\nd", "a\nB\nc\nd\ne");
        Assert.Equal(" a|-b|+B| c| d|+e", string.Join("|", result.Rows.Select(r => r.Marker + r.Text)));
        Assert.Equal(2, result.Added);
        Assert.Equal(1, result.Removed);
        Assert.Empty(LineDiff.Compare("", "").Rows);
    }

    [Fact]
    public void WorldClockRowsUseIanaZones()
    {
        var instant = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var rows = WorldClock.Rows(["Asia/Tokyo", "Not/AZone", "Australia/Adelaide"], instant, twentyFourHour: true);
        Assert.Equal(["Tokyo", "Adelaide"], rows.Select(r => r.City));
        Assert.Equal("19:00", rows[0].Time);
        Assert.Equal("UTC+10:30", rows[1].Utc);
        Assert.Equal(["Asia/Tokyo"], WorldClock.Zones("Asia/Tokyo|asia/tokyo|Bad/Zone|Europe/London", "Europe/London"));
    }

    [Fact]
    public void ShelfKeepsUniqueExistingPaths()
    {
        var shelf = new ShelfList();
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var a = Path.Combine(root, "files", "Storyboard.pdf");
        var b = Path.Combine(root, "files", "Outline.txt");
        Assert.Equal(2, shelf.Add([a, b, a.ToUpperInvariant(), "relative.txt"], _ => true));
        Assert.Equal(1, shelf.Prune(p => p == a));
        Assert.Equal("Storyboard.pdf", ShelfList.DisplayName(Assert.Single(shelf.Items)));
    }

    [Fact]
    public void ClipboardHistorySkipsSensitiveCopiesAndKeepsPins()
    {
        var history = new ClipboardHistory();
        var now = DateTimeOffset.UtcNow;
        Assert.False(history.Record("secret", now, sensitive: true));
        Assert.True(history.Record("first", now));
        history.TogglePin(history.Entries[0]);
        for (var i = 0; i < ClipboardHistory.MaxEntries + 5; i++) history.Record($"item {i}", now);
        Assert.Equal(ClipboardHistory.MaxEntries, history.Entries.Count);
        Assert.Contains(history.Entries, e => e.Text == "first" && e.Pinned);
        history.Record("item 3", now);
        Assert.Equal("item 3", history.Entries[0].Text);
        history.Clear();
        Assert.Equal("first", Assert.Single(history.Entries).Text);
    }

    [Fact]
    public void SettingsRoundTripAndRecoverFromBadFiles()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "settings.json");
        var settings = OrbitSettings.Load(path);
        settings.FocusMinutes = 45;
        settings.OpenAIRate = Usage.TokenRate.Astra;
        settings.Save();
        var loaded = OrbitSettings.Load(path);
        Assert.Equal(45, loaded.FocusMinutes);
        Assert.Equal(Usage.TokenRate.Astra, loaded.OpenAIRate);
        File.WriteAllText(path, "{ not json");
        Assert.Equal(25, OrbitSettings.Load(path).FocusMinutes);
        File.WriteAllText(path, """{"FocusMinutes": 900}""");
        Assert.Equal(120, OrbitSettings.Load(path).FocusMinutes);
    }
}
