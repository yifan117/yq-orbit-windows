using System.Text.Json.Nodes;
using Orbit.Core.Settings;
using Orbit.Core.Usage;

namespace Orbit.Core.Tests;

public class LimitsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CodexPrefersNamedBucketsOverTheRepeatedSnapshot()
    {
        var json = JsonNode.Parse("""
            {"rateLimits":{"primary":{"usedPercent":10,"windowDurationMins":300,"resetsAt":1797724800}},
             "rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":10,"windowDurationMins":300,"resetsAt":1797724800},
             "secondary":{"usedPercent":140,"windowDurationMins":10080}},
             "extra":{"limitName":"Extra","primary":{"usedPercent":25,"windowDurationMins":10080}}}}
            """)!.AsObject();
        var report = CodexLimits.Parse(json, "plus", Now);
        Assert.Equal(["Codex", "Extra"], report.Windows.Select(w => w.Name));
        Assert.Equal("5-hour", report.Windows[0].Title);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797724800), report.Windows[0].ResetsAt);
        Assert.Equal("Weekly", report.Windows[1].Title);
    }

    [Fact]
    public void CodexWithoutReadableWindowsIsUnavailableRatherThanZero()
    {
        var error = Assert.Throws<UsageException>(() => CodexLimits.Parse(new JsonObject(), null, Now));
        Assert.Equal(UsageIssue.Unavailable, error.Issue);
    }

    [Theory]
    [InlineData("https://auth.openai.com/oauth/authorize?x=1", true)]
    [InlineData("https://chatgpt.com/login", true)]
    [InlineData("http://auth.openai.com/", false)]
    [InlineData("https://auth.openai.com.example.org/", false)]
    [InlineData("https://user@chatgpt.com/", false)]
    [InlineData("https://chatgpt.com:8443/", false)]
    [InlineData(null, false)]
    public void OnlyOpenAISignInPagesAreOpened(string? url, bool allowed) =>
        Assert.Equal(allowed, CodexLimits.LoginUrl(url) is not null);

    [Fact]
    public void ProgramsAreFoundInKnownFoldersBeforePath()
    {
        using var temp = new TempFolder();
        var known = temp.File("known/tool.exe", "");
        var onPath = Path.GetFullPath(temp.File("bin/tool.exe", ""));
        var path = "relative" + Path.PathSeparator + Path.GetDirectoryName(onPath);
        Assert.Equal(known, ExecutableFinder.Find("tool.exe", [known], path));
        Assert.Equal(onPath, ExecutableFinder.Find("tool.exe", [known + ".missing"], path));
        Assert.Null(ExecutableFinder.Find("tool.exe", [], "relative"));
    }

    [Fact]
    public void ClipboardAndLocalHistoryAreOptIn()
    {
        var settings = new OrbitSettings();
        Assert.False(settings.ClipboardHistory);
        Assert.False(settings.LocalUsageHistory);
        Assert.False(settings.CheckClaude || settings.CheckChatGPT);
    }

    [Fact]
    public void SavingWaitsOutABriefLockOnTheSettingsFile()
    {
        using var temp = new TempFolder();
        var path = temp.File("settings.json", "{}");
        var settings = OrbitSettings.Load(path);
        settings.FocusMinutes = 42;
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var waits = 0;
        settings.Save(_ => { if (++waits == 2) held.Dispose(); });
        Assert.Equal(2, waits);
        Assert.Equal(42, OrbitSettings.Load(path).FocusMinutes);
    }

    [Fact]
    public void SavingGivesUpOnALastingLockAndKeepsTheOldSettings()
    {
        using var temp = new TempFolder();
        var path = temp.File("settings.json", "{}");
        var settings = OrbitSettings.Load(path);
        settings.FocusMinutes = 42;
        var waits = 0;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => settings.Save(_ => waits++));
        Assert.Equal(4, waits);
        Assert.Equal(25, OrbitSettings.Load(path).FocusMinutes);
    }
}
