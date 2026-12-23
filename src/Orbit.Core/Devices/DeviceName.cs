using System.Globalization;
using System.Text;

namespace Orbit.Core.Devices;

/// <summary>Devices choose their own names, so they're cleaned before being shown.</summary>
public static class DeviceName
{
    public const int MaxLength = 80;

    /// <summary>One line of ordinary text. Characters that are invisible or turn text around are left out.</summary>
    public static string Clean(string? name, string fallback)
    {
        var text = new StringBuilder();
        foreach (var rune in (name ?? "").EnumerateRunes())
        {
            var kind = Rune.GetUnicodeCategory(rune);
            if (kind is UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned) continue;
            var space = Rune.IsWhiteSpace(rune) || kind == UnicodeCategory.Control;
            if (space && (text.Length == 0 || text[^1] == ' ')) continue;
            if (text.Length + rune.Utf16SequenceLength > MaxLength) break;
            text.Append(space ? " " : rune.ToString());
        }
        var clean = text.ToString().Trim();
        return clean.Length == 0 ? fallback : clean;
    }
}
