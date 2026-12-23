using System.Text;

namespace Orbit.Core.Screen;

/// <summary>Puts the words Windows recognises back together as text.</summary>
public static class RecognisedText
{
    public const int MaxLength = 100_000;

    /// <summary>Windows returns each Chinese or Japanese character as its own word, but they're written without spaces.</summary>
    public static string Join(IEnumerable<IEnumerable<string>> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            if (text.Length > 0) text.Append(Environment.NewLine);
            var last = "";
            foreach (var word in line)
            {
                if (word.Length == 0) continue;
                if (last.Length > 0 && !(IsUnspaced(last.EnumerateRunes().Last()) && IsUnspaced(word.EnumerateRunes().First()))) text.Append(' ');
                text.Append(last = word);
            }
            if (text.Length <= MaxLength) continue;
            text.Length = char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
            break;
        }
        return text.ToString().Trim();
    }

    private static bool IsUnspaced(Rune rune) => rune.Value is >= 0x3000 and <= 0x30FF or >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF
        or >= 0xF900 and <= 0xFAFF or >= 0xFF00 and <= 0xFFEF or >= 0x20000 and <= 0x3FFFF;

    /// <summary>Such as "Copied 3 lines."</summary>
    public static string Count(string text) => text.Split('\n').Length is var n && n == 1 ? "1 line" : $"{n:N0} lines";
}
