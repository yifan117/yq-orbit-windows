namespace Orbit.Core.Tools;

/// <summary>Text the user copies often, found by a short name. Saved as plain text in Orbit's settings.</summary>
public sealed record Snippet(string Shortcut, string Text)
{
    /// <summary>The first line with text, short enough to show in a row.</summary>
    public string Preview
    {
        get
        {
            var text = Text.AsSpan().TrimStart();
            var end = text.IndexOfAny('\r', '\n');
            if (end >= 0) text = text[..end];
            return text.Length > 120 ? string.Concat(text[..120], "…") : text.ToString();
        }
    }
}

public sealed class SnippetList
{
    public const int MaxItems = 100, MaxShortcut = 36, MaxText = 8000;
    private readonly List<Snippet> _items = [];

    public SnippetList(IEnumerable<Snippet?>? saved = null)
    {
        foreach (var snippet in saved ?? [])
            if (_items.Count < MaxItems && snippet is not null && Check(snippet.Shortcut, snippet.Text) is null && Find(snippet.Shortcut) is null)
                _items.Add(snippet with { Shortcut = snippet.Shortcut.Trim() });
    }

    public event Action? Changed;

    public IReadOnlyList<Snippet> Items => _items;

    /// <summary>Shortcuts ignore capitals, so "Sig" and "sig" are the same one.</summary>
    public Snippet? Find(string shortcut) =>
        _items.Find(s => s.Shortcut.Equals(shortcut.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Why this can't be saved, or null when it can.</summary>
    public static string? Check(string? shortcut, string? text)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) return "Add a shortcut.";
        if (shortcut.Trim().Length > MaxShortcut) return $"Keep the shortcut to {MaxShortcut} characters.";
        if (shortcut.Trim().Any(char.IsControl)) return "Keep the shortcut on one line.";
        if (string.IsNullOrWhiteSpace(text)) return "Add the text to copy.";
        return text.Length > MaxText ? $"Keep the text to {MaxText:N0} characters." : null;
    }

    /// <summary>Adds a snippet, or replaces the one with the same shortcut.</summary>
    /// <param name="editing">The shortcut being edited, which this replaces even if it's renamed.</param>
    /// <returns>Why it wasn't saved, or null.</returns>
    public string? Set(string shortcut, string text, string? editing = null)
    {
        if (Check(shortcut, text) is { } problem) return problem;
        var snippet = new Snippet(shortcut.Trim(), text);
        var old = editing is null ? null : Find(editing);
        var same = Find(shortcut);
        var at = _items.IndexOf(old ?? same!);
        if (at < 0 && _items.Count >= MaxItems) return $"Orbit keeps up to {MaxItems} snippets. Remove one first.";
        if (at < 0) _items.Add(snippet);
        else
        {
            _items[at] = snippet;
            if (old is not null && same is not null && !ReferenceEquals(old, same)) _items.Remove(same);
        }
        Changed?.Invoke();
        return null;
    }

    public bool Remove(string shortcut)
    {
        if (Find(shortcut) is not { } snippet) return false;
        _items.Remove(snippet);
        Changed?.Invoke();
        return true;
    }
}
