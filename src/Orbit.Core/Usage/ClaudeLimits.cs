using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orbit.Core.Usage;

/// <summary>One allowance window, such as the five-hour or weekly limit.</summary>
public sealed record RateWindow(string Name, double UsedPercent, int? DurationMinutes, DateTimeOffset? ResetsAt)
{
    public string Title => DurationMinutes switch
    {
        null or <= 0 => "Usage",
        10_080 => "Weekly",
        var n when n % 1440 == 0 => $"{n / 1440}-day",
        var n when n % 60 == 0 => $"{n / 60}-hour",
        var n => $"{n}-minute",
    };

    public string ResetText(DateTimeOffset now)
    {
        if (ResetsAt is not { } reset) return "";
        var left = reset - now;
        if (left <= TimeSpan.Zero) return "Resetting";
        if (left.TotalHours < 24) return $"Resets in {TimeText.Short((int)left.TotalSeconds)}";
        return "Resets " + reset.ToLocalTime().ToString("ddd d MMM, h:mm tt", CultureInfo.InvariantCulture);
    }
}

public enum UsageIssue { Missing, SignedOut, Unavailable, Unsupported, LoginFailed, PlanRequired, TimedOut }

public sealed class UsageException(UsageIssue issue) : Exception(issue.ToString())
{
    public UsageIssue Issue { get; } = issue;

    public string Friendly => Issue switch
    {
        UsageIssue.Missing => "Install Claude Code to check your Claude allowance.",
        UsageIssue.SignedOut => "Sign in to Claude Code to see your allowance.",
        UsageIssue.PlanRequired => "Claude usage requires Pro or a higher eligible plan.",
        UsageIssue.LoginFailed => "Sign-in didn’t finish. Try again.",
        UsageIssue.TimedOut => "Claude Code took too long to answer. Try again.",
        UsageIssue.Unsupported => "Update Claude Code to check usage.",
        _ => "Claude usage isn’t available right now.",
    };
}

public sealed record ClaudeReport(string? Plan, IReadOnlyList<RateWindow> Windows, DateTimeOffset Checked);

/// <summary>
/// Reads Claude allowances through the locally installed Claude Code CLI using its
/// control protocol only. No prompt, tools or model request is sent, and no
/// credential passes through Orbit: the CLI owns sign-in and token storage.
/// </summary>
public static class ClaudeLimits
{
    private static readonly string[] FreePlans = ["free", "claude_free", "claude.ai free", "individual_free"];

    public static bool IsFreePlan(string? plan) => plan is not null && FreePlans.Contains(plan.ToLowerInvariant());

    public static string? FindExecutable()
    {
        var home = UsageLocations.Home;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return ExecutableFinder.Find("claude.exe",
        [
            Path.Combine(home, ".local", "bin", "claude.exe"),
            Path.Combine(home, ".claude", "local", "claude.exe"),
            Path.Combine(local, "Programs", "claude", "claude.exe"),
            Path.Combine(local, "Microsoft", "WinGet", "Links", "claude.exe"),
        ]);
    }

    private static void PrepareEnvironment(ProcessStartInfo info)
    {
        foreach (var key in info.Environment.Keys.ToList())
            if (key.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("CLAUDE_", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("CLAUDECODE", StringComparison.OrdinalIgnoreCase))
                info.Environment.Remove(key);
        info.Environment["DISABLE_AUTOUPDATER"] = "1";
        info.Environment["DISABLE_TELEMETRY"] = "1";
        info.Environment["DISABLE_ERROR_REPORTING"] = "1";
    }

    /// <summary>Runs the CLI's own browser sign-in and waits up to 45 seconds.</summary>
    public static async Task LoginAsync(string executable, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "auth", "login", "--claudeai" }) info.ArgumentList.Add(a);
        PrepareEnvironment(info);
        using var process = Process.Start(info) ?? throw new UsageException(UsageIssue.LoginFailed);
        process.StandardInput.Close();
        _ = process.StandardOutput.ReadToEndAsync(cancel);
        _ = process.StandardError.ReadToEndAsync(cancel);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            cancel.ThrowIfCancellationRequested();
            throw new UsageException(UsageIssue.TimedOut);
        }
        if (process.ExitCode != 0) throw new UsageException(UsageIssue.LoginFailed);
    }

    public static async Task<ClaudeReport> ReadAsync(string executable, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in new[]
        {
            "--print", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--no-session-persistence", "--tools", "", "--strict-mcp-config",
            "--mcp-config", """{"mcpServers":{}}""", "--setting-sources", "",
            "--settings", """{"disableAllHooks":true}""",
        }) info.ArgumentList.Add(a);
        PrepareEnvironment(info);

        using var process = Process.Start(info) ?? throw new UsageException(UsageIssue.Unavailable);
        _ = process.StandardError.ReadToEndAsync(cancel);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            async Task<JsonObject> Ask(string id, JsonObject request)
            {
                var message = new JsonObject { ["type"] = "control_request", ["request_id"] = id, ["request"] = request };
                await process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), timeout.Token);
                await process.StandardInput.FlushAsync(timeout.Token);
                while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
                {
                    if (line.Length > JsonLines.MaxLine) continue;
                    JsonNode? node;
                    try { node = JsonNode.Parse(line); } catch (JsonException) { continue; }
                    if (node?["type"]?.GetValue<string>() != "control_response") continue;
                    if (node["response"] is not JsonObject response || response["request_id"]?.GetValue<string>() != id) continue;
                    return Reply(response);
                }
                throw new UsageException(UsageIssue.Unavailable);
            }

            var initial = await Ask("init", new JsonObject { ["subtype"] = "initialize" });
            var account = initial["account"] as JsonObject;
            var plan = (account?["subscriptionType"] ?? account?["subscription_type"]) as JsonValue;
            if (plan is not null && plan.TryGetValue<string>(out var name) && IsFreePlan(name))
                throw new UsageException(UsageIssue.PlanRequired);
            var usage = await Ask("usage", new JsonObject { ["subtype"] = "get_usage", ["skip_behaviors"] = true });
            return Parse(usage, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new UsageException(UsageIssue.TimedOut);
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
        }
    }

    internal static JsonObject Reply(JsonObject response)
    {
        if (response["error"] is JsonValue errorValue && errorValue.TryGetValue<string>(out var error))
        {
            var text = error.ToLowerInvariant();
            if (new[] { "requires a pro", "free plan", "subscription required", "requires a paid" }.Any(text.Contains))
                throw new UsageException(UsageIssue.PlanRequired);
            if (text.Contains("login") || text.Contains("sign in")) throw new UsageException(UsageIssue.SignedOut);
        }
        if (response["subtype"]?.GetValue<string>() != "success" || response["response"] is not JsonObject result)
            throw new UsageException(UsageIssue.Unsupported);
        return result;
    }

    private static readonly (string Key, string Label, int Minutes)[] Windows =
    [
        ("five_hour", "Claude", 300), ("seven_day", "Claude", 10_080),
        ("seven_day_opus", "Opus", 10_080), ("seven_day_sonnet", "Sonnet", 10_080),
    ];

    public static ClaudeReport Parse(JsonObject usage, DateTimeOffset now)
    {
        string? plan = usage["subscription_type"] is JsonValue p && p.TryGetValue<string>(out var s) ? s : null;
        if (IsFreePlan(plan)) throw new UsageException(UsageIssue.PlanRequired);
        var available = usage["rate_limits_available"] is JsonValue a && a.TryGetValue<bool>(out var ok) && ok;
        if (!available || usage["rate_limits"] is not JsonObject limits)
            throw new UsageException(plan is null ? UsageIssue.SignedOut : UsageIssue.Unavailable);

        var windows = new List<RateWindow>();
        foreach (var (key, label, minutes) in Windows)
        {
            if (limits[key] is not JsonObject window) continue;
            // Booleans are not percentages, even though some JSON readers coerce them.
            if (window["utilization"] is not JsonValue u || u.GetValueKind() != JsonValueKind.Number) continue;
            var percent = u.GetValue<double>();
            if (percent is < 0 or > 100 || double.IsNaN(percent)) continue;
            DateTimeOffset? reset = null;
            if (window["resets_at"] is JsonValue r)
            {
                if (!r.TryGetValue<string>(out var raw) || UsageLocations.Timestamp(raw) is not { } date || date <= now) continue;
                reset = date;
            }
            windows.Add(new RateWindow(label, percent, minutes, reset));
        }
        if (windows.Count == 0) throw new UsageException(UsageIssue.Unavailable);
        return new ClaudeReport(plan, windows, now);
    }
}
