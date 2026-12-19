using System.Text.Json.Nodes;
using Orbit.Core.Usage;

namespace Orbit.Core.Tests;

public class UsageTests
{
    private static string Claude(string id, string time, int input, int output, int read = 0, int write = 0, string model = "claude-sonnet-5-5") =>
        new JsonObject
        {
            ["type"] = "assistant",
            ["timestamp"] = time,
            ["message"] = new JsonObject
            {
                ["id"] = id,
                ["model"] = model,
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "usage" }),
                ["usage"] = new JsonObject
                {
                    ["input_tokens"] = input, ["output_tokens"] = output,
                    ["cache_read_input_tokens"] = read, ["cache_creation_input_tokens"] = write,
                },
            },
        }.ToJsonString();

    private static string Codex(string time, int input, int cached, int output) =>
        new JsonObject
        {
            ["timestamp"] = time,
            ["type"] = "event_msg",
            ["payload"] = new JsonObject
            {
                ["type"] = "token_count",
                ["info"] = new JsonObject
                {
                    ["total_token_usage"] = new JsonObject
                    {
                        ["input_tokens"] = input, ["cached_input_tokens"] = cached, ["output_tokens"] = output,
                        ["reasoning_output_tokens"] = 0, ["total_tokens"] = input + output,
                    },
                },
            },
        }.ToJsonString();

    [Fact]
    public void ClaudeMessagesAreCountedOnceWithTheirFullestCounters()
    {
        using var temp = new TempFolder();
        temp.File("claude/project-a/one.jsonl", string.Join("\n",
            Claude("msg_1", "2026-12-18T23:00:00Z", 10, 1),
            Claude("msg_1", "2026-12-18T23:00:01Z", 10, 50, read: 100),
            """{"type":"user","message":{"content":"hello"}}""",
            Claude("msg_2", "2026-12-19T02:00:00Z", 5, 5, model: "<synthetic>"),
            "") );
        // A resumed session repeats msg_1 in another file.
        temp.File("claude/project-b/two.jsonl", Claude("msg_1", "2026-12-18T23:00:01Z", 10, 50, read: 100) + "\n");

        var adelaide = TimeZoneInfo.FindSystemTimeZoneById("Australia/Adelaide");
        var history = new TokenHistoryScanner(adelaide).Scan(Path.Combine(temp.Path, "none"), Path.Combine(temp.Path, "claude"));

        Assert.Equal(1, history.ClaudeMessages);
        Assert.Equal(160, history.Claude.Total);
        // 23:00 UTC on 18 Dec is 9:30 am on 19 Dec in Adelaide.
        Assert.Equal(160, history.ClaudeDays[new DateOnly(2026, 12, 19)].Total);
        Assert.False(history.Incomplete);
    }

    [Fact]
    public void CodexCumulativeTotalsBecomeDailyDeltas()
    {
        using var temp = new TempFolder();
        var path = temp.File("codex/2026/12/19/rollout-a.jsonl", string.Join("\n",
            Codex("2026-12-18T10:00:00Z", 100, 40, 10),
            Codex("2026-12-18T10:00:00Z", 100, 40, 10),
            Codex("2026-12-19T10:00:00Z", 300, 140, 30),
            "") );
        temp.File("codex/2026/12/19/notes.jsonl", Codex("2026-12-19T10:00:00Z", 999, 0, 1) + "\n");

        var scanner = new TokenHistoryScanner(TimeZoneInfo.Utc);
        var history = scanner.Scan(Path.Combine(temp.Path, "codex"), Path.Combine(temp.Path, "none"));
        Assert.Equal(1, history.CodexSessions);
        Assert.Equal(110, history.CodexDays[new DateOnly(2026, 12, 18)].Total);
        Assert.Equal(new TokenMix(100, 100, 0, 20), history.CodexDays[new DateOnly(2026, 12, 19)]);

        // Appending continues from the previous offset; a counter restart counts from zero.
        File.AppendAllText(path, Codex("2026-12-20T10:00:00Z", 50, 0, 5) + "\n");
        history = scanner.Scan(Path.Combine(temp.Path, "codex"), Path.Combine(temp.Path, "none"));
        Assert.Equal(55, history.CodexDays[new DateOnly(2026, 12, 20)].Total);
        Assert.Equal(330 + 55, history.Codex.Total);
    }

    [Fact]
    public void InvalidCodexCountersAreIgnored()
    {
        Assert.Null(TokenHistoryScanner.CodexEvent("""{"type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":10,"cached_input_tokens":20,"output_tokens":1,"total_tokens":11}}}}"""u8));
        Assert.Null(TokenHistoryScanner.CodexEvent("not json"u8));
        Assert.NotNull(TokenHistoryScanner.CodexEvent("""{"type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":10,"cached_input_tokens":2,"output_tokens":1,"total_tokens":11}}}}"""u8));
    }

    [Fact]
    public void PeriodsPriceEachProviderAndKeepMissingDataAbsent()
    {
        var history = new TokenHistory();
        history.ClaudeDays[new DateOnly(2026, 12, 15)] = new TokenMix(1_000_000, 0, 0, 0);
        history.ClaudeDays[new DateOnly(2026, 12, 19)] = new TokenMix(0, 0, 0, 1_000_000);
        var today = new DateOnly(2026, 12, 19); // A Saturday; the ISO week began Monday the 14th.

        Assert.Equal(new DateOnly(2026, 12, 14), UsagePeriod.Week.Start(today));
        var day = UsagePeriod.Today.Reading(today, history, TokenRate.Sol, TokenRate.Sonnet);
        Assert.Equal(new UsageReading(1_000_000, 10), day);
        var week = UsagePeriod.Week.Reading(today, history, TokenRate.Sol, TokenRate.Sonnet);
        Assert.Equal(new UsageReading(2_000_000, 12), week);
        Assert.Null(UsagePeriod.Month.Reading(today, history, TokenRate.Sol, TokenRate.Sonnet, UsageProvider.ChatGPT));
        Assert.Equal("1.5M", UsagePeriods.Tokens(1_500_000));
    }

    [Fact]
    public void ClaudeLimitsParseWindowsAndRejectBadValues()
    {
        var now = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
        var usage = JsonNode.Parse("""
        {"subscription_type":"max","rate_limits_available":true,"rate_limits":{
          "five_hour":{"utilization":42.5,"resets_at":"2026-12-19T03:00:00.000Z"},
          "seven_day":{"utilization":true},
          "seven_day_opus":{"utilization":120},
          "seven_day_sonnet":{"utilization":10,"resets_at":"2026-12-18T00:00:00Z"}}}
        """)!.AsObject();
        var report = ClaudeLimits.Parse(usage, now);
        var window = Assert.Single(report.Windows);
        Assert.Equal("5-hour", window.Title);
        Assert.Equal(42.5, window.UsedPercent);
        Assert.Equal("Resets in 3h", window.ResetText(now));
        Assert.Equal("max", report.Plan);
    }

    [Fact]
    public void ClaudeLimitsReportPlanAndSignInProblems()
    {
        var now = DateTimeOffset.UtcNow;
        var free = Assert.Throws<UsageException>(() => ClaudeLimits.Parse(JsonNode.Parse("""{"subscription_type":"free"}""")!.AsObject(), now));
        Assert.Equal(UsageIssue.PlanRequired, free.Issue);
        var signedOut = Assert.Throws<UsageException>(() => ClaudeLimits.Parse(JsonNode.Parse("""{"rate_limits_available":false}""")!.AsObject(), now));
        Assert.Equal(UsageIssue.SignedOut, signedOut.Issue);
        var error = Assert.Throws<UsageException>(() => ClaudeLimits.Reply(JsonNode.Parse("""{"subtype":"error","error":"Please login first"}""")!.AsObject()));
        Assert.Equal(UsageIssue.SignedOut, error.Issue);
    }

    [Fact]
    public void WindowTitles()
    {
        Assert.Equal("Weekly", new RateWindow("x", 1, 10_080, null).Title);
        Assert.Equal("2-day", new RateWindow("x", 1, 2880, null).Title);
        Assert.Equal("90-minute", new RateWindow("x", 1, 90, null).Title);
        Assert.Equal("Usage", new RateWindow("x", 1, null, null).Title);
    }
}
