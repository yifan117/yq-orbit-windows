namespace Orbit.Core.Clipboard;

public sealed record ClipEntry(string Text, DateTimeOffset Copied, bool Pinned)
{
    public string Preview
    {
        get
        {
            var line = Text.ReplaceLineEndings(" ").Trim();
            return line.Length <= 80 ? line : line[..79] + "…";
        }
    }
}

/// <summary>
/// Text clipboard history kept in memory only. Copies that apps mark as sensitive
/// (for example password managers) are never recorded.
/// </summary>
public sealed class ClipboardHistory
{
    public const int MaxEntries = 50;
    public const int MaxChars = 64 * 1024;
    private readonly List<ClipEntry> _entries = [];

    public event Action? Changed;

    public bool Paused { get; set; }
    public IReadOnlyList<ClipEntry> Entries => _entries;

    /// <returns>False when the text was skipped.</returns>
    public bool Record(string? text, DateTimeOffset now, bool sensitive = false)
    {
        if (Paused || sensitive || string.IsNullOrWhiteSpace(text) || text.Length > MaxChars) return false;
        var existing = _entries.FindIndex(e => e.Text == text);
        var pinned = false;
        if (existing >= 0)
        {
            pinned = _entries[existing].Pinned;
            _entries.RemoveAt(existing);
        }
        _entries.Insert(0, new ClipEntry(text, now, pinned));
        // Drop the oldest unpinned entries beyond the limit.
        for (var i = _entries.Count - 1; _entries.Count > MaxEntries && i >= 0; i--)
            if (!_entries[i].Pinned) _entries.RemoveAt(i);
        Changed?.Invoke();
        return true;
    }

    public void TogglePin(ClipEntry entry)
    {
        var index = _entries.IndexOf(entry);
        if (index < 0) return;
        _entries[index] = entry with { Pinned = !entry.Pinned };
        Changed?.Invoke();
    }

    public void Remove(ClipEntry entry)
    {
        if (_entries.Remove(entry)) Changed?.Invoke();
    }

    /// <summary>Clears everything except pinned entries.</summary>
    public void Clear()
    {
        if (_entries.RemoveAll(e => !e.Pinned) > 0) Changed?.Invoke();
    }

    /// <summary>Forgets everything, including pinned entries.</summary>
    public void Reset()
    {
        if (_entries.Count == 0) return;
        _entries.Clear();
        Changed?.Invoke();
    }
}
