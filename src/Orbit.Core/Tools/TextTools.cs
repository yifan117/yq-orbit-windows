using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Orbit.Core.Tools;

public sealed class TransformException(string message) : Exception(message);

public enum TextStep
{
    Trim, CollapseSpaces, DropBlank, Unique, SortAscending, SortDescending, Reverse,
    Number, Bullet, JoinSpaces, JoinCommas, Upper, Lower, Title, RemoveAccents,
}

/// <summary>Chainable line clean-ups for pasted text.</summary>
public static class TextCleanup
{
    public const int MaxSteps = 12;
    public const int MaxBytes = 256 * 1024;

    public static string Label(this TextStep step) => step switch
    {
        TextStep.Trim => "Trim lines",
        TextStep.CollapseSpaces => "Collapse spaces",
        TextStep.DropBlank => "Drop blank lines",
        TextStep.Unique => "Remove duplicates",
        TextStep.SortAscending => "Sort A–Z",
        TextStep.SortDescending => "Sort Z–A",
        TextStep.Reverse => "Reverse lines",
        TextStep.Number => "Number lines",
        TextStep.Bullet => "Bullet list",
        TextStep.JoinSpaces => "Join with spaces",
        TextStep.JoinCommas => "Join with commas",
        TextStep.Upper => "UPPERCASE",
        TextStep.Lower => "lowercase",
        TextStep.Title => "Title Case",
        _ => "Remove accents",
    };

    public static string Apply(IReadOnlyList<TextStep> steps, string input)
    {
        if (steps.Count > MaxSteps) throw new TransformException($"Use up to {MaxSteps} steps.");
        if (Encoding.UTF8.GetByteCount(input) > MaxBytes) throw new TransformException("Use up to 256 KiB of text.");
        var lines = input.Replace("\r\n", "\n").Split('\n').ToList();
        var compare = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
        foreach (var step in steps)
        {
            lines = step switch
            {
                TextStep.Trim => lines.Select(l => l.Trim()).ToList(),
                TextStep.CollapseSpaces => lines.Select(l => string.Join(' ', l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).ToList(),
                TextStep.DropBlank => lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList(),
                TextStep.Unique => lines.Distinct().ToList(),
                TextStep.SortAscending => lines.Order(compare).ToList(),
                TextStep.SortDescending => lines.OrderDescending(compare).ToList(),
                TextStep.Reverse => Enumerable.Reverse(lines).ToList(),
                TextStep.Number => lines.Select((l, i) => $"{i + 1}. {l}").ToList(),
                TextStep.Bullet => lines.Select(l => "• " + l).ToList(),
                TextStep.JoinSpaces => [string.Join(' ', lines)],
                TextStep.JoinCommas => [string.Join(", ", lines)],
                TextStep.Upper => lines.Select(l => l.ToUpperInvariant()).ToList(),
                TextStep.Lower => lines.Select(l => l.ToLowerInvariant()).ToList(),
                TextStep.Title => lines.Select(l => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(l.ToLower(CultureInfo.CurrentCulture))).ToList(),
                _ => lines.Select(RemoveAccents).ToList(),
            };
        }
        return string.Join("\n", lines);
    }

    public static string RemoveAccents(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var kept = decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
        return new string(kept.ToArray()).Normalize(NormalizationForm.FormC);
    }
}

public enum DevAction
{
    Detect, FormatJson, MinifyJson, UnixToDate, DateToUnix, Base64Encode, Base64Decode,
    UrlEncode, UrlDecode, Sha256, Sha512, Uuid,
}

/// <summary>Developer conversions: JSON, timestamps, Base64, URL encoding, hashes and UUIDs.</summary>
public static partial class DevTools
{
    public const int MaxBytes = 64 * 1024;

    public static string Label(this DevAction action) => action switch
    {
        DevAction.Detect => "Auto detect",
        DevAction.FormatJson => "Format JSON",
        DevAction.MinifyJson => "Minify JSON",
        DevAction.UnixToDate => "Unix → date",
        DevAction.DateToUnix => "ISO date → Unix",
        DevAction.Base64Encode => "Encode Base64",
        DevAction.Base64Decode => "Decode Base64",
        DevAction.UrlEncode => "Encode URL component",
        DevAction.UrlDecode => "Decode URL component",
        DevAction.Sha256 => "SHA-256",
        DevAction.Sha512 => "SHA-512",
        _ => "Generate UUIDs",
    };

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,3})?(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex IsoPattern();

    public static DevAction? Guess(string value)
    {
        if (value.StartsWith('{') || value.StartsWith('[')) return DevAction.FormatJson;
        var digits = value.TrimStart('-');
        if (digits.Length is 10 or 13 && long.TryParse(value, out _)) return DevAction.UnixToDate;
        if (ParseIso(value) is not null) return DevAction.DateToUnix;
        if (value.Contains('%')) return DevAction.UrlDecode;
        if (value.Length >= 4 && TryBase64Text(value, out var decoded) && !decoded.Any(c => c < 32 && c is not '\n' and not '\r' and not '\t'))
            return DevAction.Base64Decode;
        return null;
    }

    public static string Uuids(int count) =>
        string.Join("\n", Enumerable.Range(0, Math.Clamp(count, 1, 100)).Select(_ => Guid.NewGuid().ToString()));

    private static DateTimeOffset? ParseIso(string value)
    {
        if (value.Length > 35 || !IsoPattern().IsMatch(value)) return null;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    private static bool TryBase64Text(string value, out string text)
    {
        text = "";
        var compact = new string(value.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (compact.Length % 4 != 0) return false;
        try
        {
            var bytes = Convert.FromBase64String(compact);
            if (Convert.ToBase64String(bytes) != compact) return false;
            text = new UTF8Encoding(false, true).GetString(bytes);
            return true;
        }
        catch (Exception e) when (e is FormatException or DecoderFallbackException) { return false; }
    }

    public static string Run(DevAction action, string input)
    {
        if (Encoding.UTF8.GetByteCount(input) > MaxBytes) throw new TransformException("Use up to 64 KiB of text.");
        var trimmed = input.Trim();
        switch (action)
        {
            case DevAction.Detect:
                return Guess(trimmed) is { } guessed ? Run(guessed, input) : throw new TransformException("Choose a conversion above.");
            case DevAction.FormatJson:
            case DevAction.MinifyJson:
                return Json(input, action == DevAction.FormatJson);
            case DevAction.UnixToDate:
            {
                var digits = trimmed.TrimStart('-').Length;
                if (!long.TryParse(trimmed, out var stamp) || !(digits is >= 1 and <= 10 or 13))
                    throw new TransformException("Use Unix seconds or 13-digit milliseconds.");
                var date = digits == 13 ? DateTimeOffset.FromUnixTimeMilliseconds(stamp) : DateTimeOffset.FromUnixTimeSeconds(stamp);
                return date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) + "\n" +
                       date.ToLocalTime().ToString("d MMM yyyy, h:mm:ss tt zzz", CultureInfo.InvariantCulture);
            }
            case DevAction.DateToUnix:
            {
                if (ParseIso(trimmed) is not { } date) throw new TransformException("Use ISO 8601, e.g. 2026-05-01T12:00:00Z.");
                var ms = date.ToUnixTimeMilliseconds();
                return ms % 1000 == 0 ? (ms / 1000).ToString(CultureInfo.InvariantCulture) : $"{ms} ms";
            }
            case DevAction.Base64Encode:
                return Convert.ToBase64String(Encoding.UTF8.GetBytes(input));
            case DevAction.Base64Decode:
                return TryBase64Text(trimmed, out var text) ? text : throw new TransformException("Expected Base64 containing UTF-8 text.");
            case DevAction.UrlEncode:
                return Uri.EscapeDataString(input);
            case DevAction.UrlDecode:
                try { return Uri.UnescapeDataString(input); }
                catch (UriFormatException) { throw new TransformException("Invalid URL encoding."); }
            case DevAction.Sha256:
                return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
            case DevAction.Sha512:
                return Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
            default:
                throw new TransformException("Choose Generate to create UUIDs.");
        }
    }

    /// <summary>
    /// Re-indents JSON token by token so numbers, escapes, key order and duplicate keys are
    /// kept exactly. The parser is only used to validate.
    /// </summary>
    private static string Json(string input, bool pretty)
    {
        try
        {
            using var _ = JsonDocument.Parse(input, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException) { throw new TransformException("Invalid JSON. Check commas, quotes and brackets."); }

        var output = new StringBuilder(input.Length);
        bool quoted = false, escaped = false;
        var depth = 0;
        char? last = null;
        void NewLine()
        {
            if (!pretty) return;
            output.Append('\n').Append(' ', 2 * depth);
        }
        foreach (var c in input)
        {
            if (output.Length > 256 * 1024) throw new TransformException("Formatted JSON exceeds 256 KiB.");
            if (quoted)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') quoted = false;
                output.Append(c);
                continue;
            }
            if (c is ' ' or '\t' or '\n' or '\r') continue;
            if (c is '}' or ']')
            {
                depth--;
                if (last is not ('{' or '[')) NewLine();
            }
            else if (last is '{' or '[' or ',') NewLine();
            if (c is '{' or '[') depth++;
            if (c == '"') quoted = true;
            output.Append(c);
            if (pretty && c == ':') output.Append(' ');
            last = c;
        }
        return output.ToString();
    }
}
