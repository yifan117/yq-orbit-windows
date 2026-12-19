using System.Globalization;
using System.Text.Json;

namespace Orbit.Core.Usage;

/// <summary>Local token history from Claude Code and Codex logs on this PC, grouped by local day.</summary>
public sealed class TokenHistory
{
    public TokenMix Codex;
    public TokenMix Claude;
    public int CodexSessions { get; internal set; }
    public int ClaudeMessages { get; internal set; }
    /// <summary>Some files or lines couldn't be read, so totals may be low.</summary>
    public bool Incomplete { get; internal set; }
    public Dictionary<DateOnly, TokenMix> CodexDays { get; } = [];
    public Dictionary<DateOnly, TokenMix> ClaudeDays { get; } = [];
    public bool IsEmpty => CodexDays.Count == 0 && ClaudeDays.Count == 0;
}

public static class UsageLocations
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string ClaudeProjects =>
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir && Path.IsPathRooted(dir)
            ? Path.Combine(dir, "projects")
            : Path.Combine(Home, ".claude", "projects");

    public static string CodexSessions =>
        Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } dir && Path.IsPathRooted(dir)
            ? Path.Combine(dir, "sessions")
            : Path.Combine(Home, ".codex", "sessions");

    internal static DateTimeOffset? Timestamp(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;
}

/// <summary>
/// Scans local logs incrementally. Unchanged files are served from cache, and a Codex
/// session that grew is read only from where the last scan stopped.
/// </summary>
public sealed class TokenHistoryScanner
{
    private sealed record FileStamp(long Size, DateTime Modified);

    private sealed class CodexFile
    {
        public FileStamp Stamp = new(0, default);
        public long Offset;
        public TokenMix Previous;
        public Dictionary<DateOnly, TokenMix> Days = [];
        public bool Partial;
    }

    private sealed class ClaudeFile
    {
        public FileStamp Stamp = new(0, default);
        public Dictionary<string, (DateTimeOffset? Date, TokenMix Mix)> Messages = [];
        public bool Partial;
    }

    private readonly TimeZoneInfo _zone;
    private Dictionary<string, CodexFile> _codex = [];
    private Dictionary<string, ClaudeFile> _claude = [];

    public TokenHistoryScanner(TimeZoneInfo? zone = null) => _zone = zone ?? TimeZoneInfo.Local;

    public DateOnly DayOf(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, _zone).DateTime);

    public TokenHistory Scan(string? codexRoot = null, string? claudeRoot = null, CancellationToken cancel = default)
    {
        var history = new TokenHistory();
        ScanCodex(codexRoot ?? UsageLocations.CodexSessions, history, cancel);
        ScanClaude(claudeRoot ?? UsageLocations.ClaudeProjects, history, cancel);
        return history;
    }

    private static IEnumerable<(string Path, FileStamp Stamp)> Files(string root, Func<string, bool> include, TokenHistory history)
    {
        if (!Directory.Exists(root)) yield break;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        IEnumerable<string> paths;
        try { paths = Directory.EnumerateFiles(root, "*.jsonl", options).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { history.Incomplete = true; yield break; }
        foreach (var path in paths)
        {
            if (!include(Path.GetFileName(path))) continue;
            FileInfo info;
            try { info = new FileInfo(path); _ = info.Length; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { history.Incomplete = true; continue; }
            yield return (path, new FileStamp(info.Length, info.LastWriteTimeUtc));
        }
    }

    private void ScanCodex(string root, TokenHistory history, CancellationToken cancel)
    {
        var current = new Dictionary<string, CodexFile>();
        foreach (var (path, stamp) in Files(root, n => n.StartsWith("rollout-", StringComparison.Ordinal), history))
        {
            cancel.ThrowIfCancellationRequested();
            if (!_codex.TryGetValue(path, out var file) || stamp.Size < file.Stamp.Size) file = new CodexFile();
            if (file.Stamp != stamp)
            {
                try { ReadCodex(path, file, cancel); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { history.Incomplete = true; continue; }
                file.Stamp = stamp;
            }
            current[path] = file;
            if (file.Partial) history.Incomplete = true;
            if (file.Days.Count == 0) continue;
            history.CodexSessions++;
            foreach (var (day, mix) in file.Days)
            {
                history.Codex.Add(mix);
                history.CodexDays[day] = history.CodexDays.GetValueOrDefault(day) + mix;
            }
        }
        _codex = current;
    }

    /// <summary>
    /// Codex writes cumulative totals. Only the increase since the previous event is
    /// attributed to that event's day; a drop means the counter restarted.
    /// </summary>
    private void ReadCodex(string path, CodexFile file, CancellationToken cancel)
    {
        var (offset, partial) = JsonLines.Read(path, file.Offset, "\"token_count\"", line =>
        {
            if (CodexEvent(line.Span) is not (var timestamp, var mix)) return;
            if (UsageLocations.Timestamp(timestamp) is not { } date) { file.Partial = true; return; }
            if (mix.Total == file.Previous.Total) return;
            var start = mix.Total < file.Previous.Total ? default : file.Previous;
            var delta = new TokenMix(mix.Input - start.Input, mix.Cached - start.Cached, 0, mix.Output - start.Output);
            file.Previous = mix;
            if (Math.Min(delta.Input, Math.Min(delta.Cached, delta.Output)) < 0) { file.Partial = true; return; }
            var day = DayOf(date);
            file.Days[day] = file.Days.GetValueOrDefault(day) + delta;
        }, cancel);
        file.Offset = offset;
        file.Partial |= partial;
    }

    internal static (string? Timestamp, TokenMix Mix)? CodexEvent(ReadOnlySpan<byte> line)
    {
        try
        {
            var reader = new Utf8JsonReader(line);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (Str(root, "type") != "event_msg" || !root.TryGetProperty("payload", out var payload)) return null;
            if (Str(payload, "type") != "token_count") return null;
            if (!payload.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object) return null;
            if (!info.TryGetProperty("total_token_usage", out var counts)) return null;
            var input = Num(counts, "input_tokens");
            var cached = Num(counts, "cached_input_tokens");
            var output = Num(counts, "output_tokens");
            var total = Num(counts, "total_tokens");
            if (input is not { } i || cached is not { } c || output is not { } o || total is not { } t) return null;
            // Reasoning is part of output. Cached reads are already in input.
            if (i < 0 || c < 0 || o < 0 || c > i || t <= 0 || i != t - o) return null;
            return (Str(root, "timestamp"), new TokenMix(i - c, c, 0, o));
        }
        catch (JsonException) { return null; }
    }

    private void ScanClaude(string root, TokenHistory history, CancellationToken cancel)
    {
        var current = new Dictionary<string, ClaudeFile>();
        var unique = new Dictionary<string, (DateTimeOffset? Date, TokenMix Mix)>();
        foreach (var (path, stamp) in Files(root, _ => true, history))
        {
            cancel.ThrowIfCancellationRequested();
            if (!_claude.TryGetValue(path, out var file) || file.Stamp != stamp)
            {
                file = new ClaudeFile();
                try
                {
                    var (_, partial) = JsonLines.Read(path, 0, "\"usage\"", line =>
                    {
                        switch (ClaudeEvent(line.Span))
                        {
                            case null: return;
                            case { Id: null }: file.Partial = true; return;
                            case (var id, var date, var mix):
                                if (!file.Messages.TryGetValue(id!, out var saved) || saved.Mix.Total <= mix.Total)
                                    file.Messages[id!] = (date, mix);
                                return;
                        }
                    }, cancel);
                    file.Partial |= partial;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { history.Incomplete = true; continue; }
                file.Stamp = stamp;
            }
            current[path] = file;
            if (file.Partial) history.Incomplete = true;
            // Forked or resumed sessions repeat message IDs across files. Keep the fullest counters.
            foreach (var (id, value) in file.Messages)
                if (!unique.TryGetValue(id, out var saved) || saved.Mix.Total < value.Mix.Total) unique[id] = value;
        }
        _claude = current;
        history.ClaudeMessages = unique.Count;
        foreach (var (date, mix) in unique.Values)
        {
            history.Claude.Add(mix);
            if (date is { } d)
            {
                var day = DayOf(d);
                history.ClaudeDays[day] = history.ClaudeDays.GetValueOrDefault(day) + mix;
            }
        }
    }

    /// <summary>Returns null for lines that aren't assistant usage, or Id null for malformed ones.</summary>
    internal static (string? Id, DateTimeOffset? Date, TokenMix Mix)? ClaudeEvent(ReadOnlySpan<byte> line)
    {
        try
        {
            var reader = new Utf8JsonReader(line);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Str(root, "type") != "assistant") return null;
            if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return null;
            if (Str(message, "model") == "<synthetic>") return null;
            var id = Str(message, "id");
            if (string.IsNullOrEmpty(id) || id.Length > 256 || !message.TryGetProperty("usage", out var usage))
                return (null, null, default);
            var input = Num(usage, "input_tokens");
            var output = Num(usage, "output_tokens");
            var write = Num(usage, "cache_creation_input_tokens") ?? 0;
            var read = Num(usage, "cache_read_input_tokens") ?? 0;
            const long max = 1_000_000_000_000;
            if (input is not { } i || output is not { } o || new[] { i, o, write, read }.Any(v => v is < 0 or > max))
                return (null, null, default);
            return (id, UsageLocations.Timestamp(Str(root, "timestamp")), new TokenMix(i, read, write, o));
        }
        catch (JsonException) { return (null, null, default); }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
}
