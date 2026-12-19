using System.Globalization;

namespace Orbit.Core.Tools;

/// <summary>Apps the user pinned. Only full paths picked by the user are kept, and only those paths are ever opened.</summary>
public sealed class LauncherList
{
    public const int MaxItems = 40;

    /// <summary>Programs, and the shortcut types that the Start menu and desktop hold. Scripts and documents are left out.</summary>
    public static readonly IReadOnlyList<string> Types = [".exe", ".lnk", ".url", ".appref-ms"];

    private readonly List<string> _items = [];

    public LauncherList(IEnumerable<string?>? saved = null)
    {
        foreach (var raw in saved ?? [])
            if (_items.Count < MaxItems && Check(raw, out var path) is null && !Has(path)) _items.Add(path);
    }

    public event Action? Changed;

    public IReadOnlyList<string> Items => _items;

    /// <summary>
    /// Why a path can't be pinned, or null when it can. This looks at the text only, so it never touches a drive
    /// or a network. <see cref="IsOnThisPC"/> catches drive letters that lead to another computer.
    /// </summary>
    public static string? Check(string? raw, out string path)
    {
        path = "";
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 1024 || raw.Any(char.IsControl)) return "That isn’t a path Orbit can use.";
        // \\server\share would contact another computer. \\?\ and \\.\ skip Windows' own path checks.
        if (raw.StartsWith(@"\\", StringComparison.Ordinal) || raw.StartsWith("//", StringComparison.Ordinal)) return "Orbit only pins apps on this PC.";
        if (raw.Length < 4 || !char.IsAsciiLetter(raw[0]) || raw[1] != ':' || raw[2] is not ('\\' or '/')) return "Orbit needs the full path to the app.";
        // A second colon names a hidden stream inside a file. The rest can't be in a file name.
        if (raw.AsSpan(2).IndexOfAny(":*?\"<>|") >= 0) return "That isn’t a path Orbit can use.";
        path = Path.GetFullPath(raw);
        return Types.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) ? null : "Choose an app (.exe) or a shortcut.";
    }

    /// <summary>False for a drive letter mapped to a network share. This doesn't contact the share.</summary>
    public static bool IsOnThisPC(string path) => new DriveInfo(path[..1]).DriveType != DriveType.Network;

    /// <returns>The first reason something wasn't added, or null.</returns>
    public string? Add(IEnumerable<string> paths)
    {
        string? problem = null;
        var before = _items.Count;
        foreach (var raw in paths)
        {
            var reason = Check(raw, out var path);
            if (reason is null && !IsOnThisPC(path)) reason = "Orbit only pins apps on this PC.";
            if (reason is null && Has(path)) continue;
            if (reason is null && _items.Count >= MaxItems) reason = $"The launcher holds up to {MaxItems} apps. Remove one first.";
            if (reason is null) _items.Add(path); else problem ??= reason;
        }
        if (_items.Count > before) Changed?.Invoke();
        return problem;
    }

    public bool Remove(string path)
    {
        if (_items.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase)) == 0) return false;
        Changed?.Invoke();
        return true;
    }

    public bool Move(string path, int offset)
    {
        if (!OrderedIds.Move(_items, _items.IndexOf(path), offset)) return false;
        Changed?.Invoke();
        return true;
    }

    public bool Has(string path) => _items.Contains(path, StringComparer.OrdinalIgnoreCase);

    /// <summary>The file name without its type. Invisible characters that can disguise a name are left out.</summary>
    public static string DisplayName(string path)
    {
        var name = string.Concat(Path.GetFileNameWithoutExtension(path)
            .Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.Control))).Trim();
        return name.Length > 0 ? name : Path.GetFileName(path);
    }
}
