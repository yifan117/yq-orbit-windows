using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Orbit.Core.Updates;

/// <summary>Turns release notes into plain text. Nothing in them is ever rendered, opened or run.</summary>
public static partial class ReleaseNotes
{
    public const int MaxLength = 8_000;

    public static string PlainText(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        // Cut first, so a huge page costs nothing to tidy.
        var text = markdown.Length > MaxLength * 2 ? markdown[..(MaxLength * 2)] : markdown;
        var clean = new StringBuilder(text.Length);
        foreach (var rune in text.ReplaceLineEndings("\n").EnumerateRunes())
        {
            if (rune.Value == '\n') clean.Append('\n');
            else if (rune.Value == '\t') clean.Append(' ');
            else if (!IsHidden(rune)) clean.Append(rune.ToString());
        }
        try
        {
            text = Links().Replace(clean.ToString(), "$1");
            text = Headings().Replace(text, "");
            text = Bullets().Replace(text, "$1• ");
            text = text.Replace("**", "").Replace("`", "");
            text = BlankLines().Replace(text, "\n\n").Trim();
        }
        catch (RegexMatchTimeoutException) { text = clean.ToString(); }
        if (text.Length <= MaxLength) return text;
        var end = MaxLength - 1;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end].TrimEnd() + "…";
    }

    /// <summary>Control and formatting characters could hide or reorder text.</summary>
    private static bool IsHidden(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
        or UnicodeCategory.PrivateUse or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    [GeneratedRegex(@"!?\[([^\[\]\n]{0,500})\]\([^()\s]{0,2000}\)", RegexOptions.None, 250)] private static partial Regex Links();
    [GeneratedRegex(@"^#{1,6} +", RegexOptions.Multiline, 250)] private static partial Regex Headings();
    [GeneratedRegex(@"^( {0,8})[-*] +", RegexOptions.Multiline, 250)] private static partial Regex Bullets();
    [GeneratedRegex(@"\n[ \n]*\n", RegexOptions.None, 250)] private static partial Regex BlankLines();
}
