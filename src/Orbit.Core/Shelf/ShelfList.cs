namespace Orbit.Core.Shelf;

/// <summary>
/// Files held between apps. Stores paths only; nothing is copied or moved until the
/// user drags an item out. Missing files are pruned on refresh.
/// </summary>
public sealed class ShelfList
{
    public const int MaxItems = 24;
    private readonly List<string> _items = [];

    public event Action? Changed;

    public IReadOnlyList<string> Items => _items;

    /// <returns>How many new items were added.</returns>
    public int Add(IEnumerable<string> paths, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        var added = 0;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw)) continue;
            var path = Path.TrimEndingDirectorySeparator(raw);
            if (!exists(path) || _items.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            if (_items.Count >= MaxItems) break;
            _items.Add(path);
            added++;
        }
        if (added > 0) Changed?.Invoke();
        return added;
    }

    public bool Remove(string path)
    {
        var removed = _items.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) Changed?.Invoke();
        return removed;
    }

    public void Clear()
    {
        if (_items.Count == 0) return;
        _items.Clear();
        Changed?.Invoke();
    }

    public int Prune(Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        var removed = _items.RemoveAll(p => !exists(p));
        if (removed > 0) Changed?.Invoke();
        return removed;
    }

    public static string DisplayName(string path) =>
        Path.GetFileName(path) is { Length: > 0 } name ? name : path;
}
