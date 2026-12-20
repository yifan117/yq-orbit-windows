namespace Orbit.Core.Tools;

public enum SearchKind { Tool, App, Page, Snippet }

/// <param name="Keywords">Extra words that describe what it's for, or a snippet's text.</param>
public sealed record SearchItem(SearchKind Kind, string Id, string Name, string Keywords);

/// <summary>Ranks tools, pinned apps, pages and snippets for the search box in Tools.</summary>
public static class ToolSearch
{
    public const int MaxQuery = 100;

    private static readonly char[] Spaces = [' ', '\t', '\r', '\n', '\u00A0'];

    /// <summary>
    /// The best matches first. An exact snippet shortcut wins. After that a match in the name beats a match
    /// in the search words, and equal matches keep the order they came in. Every word typed has to match.
    /// </summary>
    public static List<SearchItem> Find(string query, IEnumerable<SearchItem> items)
    {
        if (query.Length > MaxQuery) query = query[..MaxQuery];
        var words = query.Split(Spaces, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        var phrase = string.Join(' ', words);
        return items.Select(item => (Item: item, Score: Score(item, phrase, words)))
            .Where(m => m.Score is not null)
            .OrderBy(m => m.Score).ThenBy(m => m.Item.Kind) // A stable sort.
            .Select(m => m.Item).ToList();
    }

    private static int? Score(SearchItem item, string phrase, string[] words)
    {
        if (item.Kind == SearchKind.Snippet && Same(item.Name, phrase)) return 0;
        if (Same(item.Name, phrase)) return 1;
        if (item.Name.StartsWith(phrase, StringComparison.OrdinalIgnoreCase)) return 2;
        var worst = 0;
        foreach (var word in words)
        {
            var score = Place(item.Name, word) is { } inName ? 3 + inName : Place(item.Keywords, word) is { } inWords ? 5 + inWords : -1;
            if (score < 0) return null;
            worst = Math.Max(worst, score);
        }
        // Text inside a snippet is the weakest evidence, so it never gets ahead of a tool.
        return item.Kind == SearchKind.Snippet && worst >= 5 ? 7 : worst;
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <returns>0 at the start of a word, 1 inside one, or null.</returns>
    private static int? Place(string text, string word)
    {
        var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        for (var i = at; i >= 0; i = i + 1 < text.Length ? text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase) : -1)
            if (i == 0 || !char.IsLetterOrDigit(text[i - 1])) return 0;
        return 1;
    }
}
