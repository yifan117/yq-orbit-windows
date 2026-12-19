using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orbit.Core.Usage;

public sealed record CodexReport(string? Plan, IReadOnlyList<RateWindow> Windows, DateTimeOffset Checked);

/// <summary>
/// Reads ChatGPT allowances from the installed Codex app server over stdio. Codex owns
/// sign-in and token storage. Orbit never reads its credential files or logs its messages.
/// </summary>
public static class CodexLimits
{
    private const int MaxMessage = 2_000_000;

    public static string Friendly(UsageIssue issue) => issue switch
    {
        UsageIssue.Missing => "Install Codex to check your ChatGPT allowance.",
        UsageIssue.SignedOut => "Sign in to Codex to see your allowance.",
        UsageIssue.LoginFailed => "Sign-in didn’t finish. Try again.",
        UsageIssue.TimedOut => "Codex took too long to answer. Try again.",
        UsageIssue.Unsupported => "Codex is using an API key or another provider. Switch to a ChatGPT account in Codex.",
        _ => "ChatGPT usage isn’t available right now.",
    };

    public static string? FindExecutable(IEnumerable<string>? packaged = null) => ExecutableFinder.Find("codex.exe",
        (packaged ?? []).Append(Path.Combine(UsageLocations.Home, ".local", "bin", "codex.exe")));

    /// <summary>Only OpenAI's own HTTPS sign-in pages may be opened.</summary>
    public static Uri? LoginUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        url.Host is "auth.openai.com" or "chatgpt.com" && url.UserInfo.Length == 0 && url.IsDefaultPort ? url : null;

    /// <param name="openLogin">Opens the browser sign-in page. Null reports a signed-out account instead.</param>
    public static async Task<CodexReport> ReadAsync(string executable, Func<Uri, bool>? openLogin, CancellationToken cancel)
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
        info.ArgumentList.Add("app-server");
        using var process = Process.Start(info) ?? throw new UsageException(UsageIssue.Unavailable);
        _ = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var sequence = 0;

        async Task Send(JsonObject message)
        {
            await process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), cancel);
            await process.StandardInput.FlushAsync(cancel);
        }

        async Task<JsonObject> Receive(Func<JsonObject, bool> match, TimeSpan limit)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(limit);
            try
            {
                while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
                {
                    if (line.Length > MaxMessage) throw new UsageException(UsageIssue.Unavailable);
                    JsonObject? message;
                    try { message = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { continue; }
                    if (message is not null && match(message)) return message;
                }
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new UsageException(UsageIssue.TimedOut);
            }
            throw new UsageException(UsageIssue.Unavailable);
        }

        async Task<JsonObject> Ask(string method, JsonObject parameters)
        {
            var id = ++sequence;
            await Send(new JsonObject { ["method"] = method, ["params"] = parameters, ["id"] = id });
            var reply = await Receive(m => m["method"] is null && m["id"] is JsonValue v && v.TryGetValue<int>(out var n) && n == id,
                TimeSpan.FromSeconds(30));
            return reply["result"] as JsonObject ?? throw new UsageException(UsageIssue.Unavailable);
        }

        try
        {
            await Ask("initialize", new JsonObject
            {
                ["clientInfo"] = new JsonObject { ["name"] = "orbit_usage", ["title"] = "Orbit", ["version"] = "1.0" },
            });
            await Send(new JsonObject { ["method"] = "initialized" });

            var identity = await Ask("account/read", new JsonObject { ["refreshToken"] = false });
            if (identity["account"] is not JsonObject && openLogin is not null)
            {
                var login = await Ask("account/login/start", new JsonObject { ["type"] = "chatgpt" });
                var loginId = Text(login, "loginId");
                if (LoginUrl(Text(login, "authUrl")) is not { } url || !openLogin(url)) throw new UsageException(UsageIssue.LoginFailed);
                var done = await Receive(m => Text(m, "method") == "account/login/completed", TimeSpan.FromMinutes(3));
                if (done["params"] is not JsonObject status || Text(status, "loginId") != loginId ||
                    status["success"] is not JsonValue s || !s.TryGetValue<bool>(out var success) || !success)
                    throw new UsageException(UsageIssue.LoginFailed);
                identity = await Ask("account/read", new JsonObject { ["refreshToken"] = false });
            }
            if (identity["account"] is not JsonObject account) throw new UsageException(UsageIssue.SignedOut);
            if (Text(account, "type") != "chatgpt") throw new UsageException(UsageIssue.Unsupported);

            var limits = await Ask("account/rateLimits/read", new JsonObject { ["excludeResetCreditDetails"] = true });
            return Parse(limits, Text(account, "planType"), DateTimeOffset.UtcNow);
        }
        catch (IOException) { throw new UsageException(UsageIssue.Unavailable); }
        finally
        {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
        }
    }

    /// <summary>Newer servers report named buckets; the single snapshot repeats one of them.</summary>
    public static CodexReport Parse(JsonObject result, string? plan, DateTimeOffset now)
    {
        var buckets = new List<(string Name, JsonObject Value)>();
        if (result["rateLimitsByLimitId"] is JsonObject { Count: > 0 } named)
        {
            foreach (var (id, node) in named.OrderBy(p => p.Key, StringComparer.Ordinal))
                if (node is JsonObject bucket) buckets.Add((Text(bucket, "limitName") ?? (id == "codex" ? "Codex" : id), bucket));
        }
        else if (result["rateLimits"] is JsonObject single)
        {
            buckets.Add((Text(single, "limitName") ?? "Codex", single));
        }

        var windows = new List<RateWindow>();
        foreach (var (name, bucket) in buckets)
            foreach (var key in new[] { "primary", "secondary" })
            {
                if (bucket[key] is not JsonObject window || Number(window, "usedPercent") is not { } used || used is < 0 or > 100) continue;
                var minutes = Number(window, "windowDurationMins") is { } m and > 0 and < int.MaxValue ? (int?)m : null;
                DateTimeOffset? reset = Number(window, "resetsAt") is { } r and > 0 and < 253_402_300_800 ? DateTimeOffset.FromUnixTimeSeconds((long)r) : null;
                windows.Add(new RateWindow(name, used, minutes, reset));
            }
        if (windows.Count == 0) throw new UsageException(UsageIssue.Unavailable);
        return new CodexReport(plan, windows, now);
    }

    private static string? Text(JsonObject source, string key) =>
        source[key] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static double? Number(JsonObject source, string key) =>
        source[key] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var n) ? n : null;
}
