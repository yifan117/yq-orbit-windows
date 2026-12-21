namespace Orbit.Core.Tools;

public enum PathState { Local, Missing, Network, Unknown }

/// <summary>Works out where a pinned app really leads, because links and shortcuts can hide a script or another computer.</summary>
public static class LaunchTarget
{
    private const int MaxLinks = 40;

    /// <summary>These open files, folders or scripts instead of a website or an app's own link.</summary>
    private static readonly HashSet<string> FileSchemes = new(StringComparer.OrdinalIgnoreCase)
        { "file", "url", "shell", "search", "search-ms", "javascript", "vbscript", "data", "res", "mk", "its", "ms-its", "local" };

    /// <summary>
    /// Follows file and folder links anywhere in a path. Each link is read as text before it's used, so one that
    /// leads to another computer is found without contacting it.
    /// </summary>
    /// <param name="drive">For a drive such as "C:", null when it's on this PC, or the path it stands for.</param>
    /// <param name="look">Whether a file or folder exists, and where it leads if it's a link. Tests replace it.</param>
    public static PathState Follow(string path, out string final, Func<string, string?>? drive = null, Func<string, (bool Exists, string? Link)>? look = null)
    {
        drive ??= d => LauncherList.IsOnThisPC(d) ? null : @"\\";
        look ??= Look;
        final = path;
        for (var links = 0; links < MaxLinks; links++)
        {
            if (path.StartsWith(@"\??\", StringComparison.Ordinal)) path = @"\\?\" + path[4..];
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length > 6 && path[5] == ':') path = path[4..];
            if (IsNetwork(path)) return PathState.Network;
            if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/')) return PathState.Unknown;
            path = Path.GetFullPath(path);
            if (drive(path[..2]) is { } real)
            {
                if (real.Trim('\\').Length == 0) return PathState.Network;
                path = real.TrimEnd('\\') + path[2..];
                continue;
            }
            if (Next(path, look, out var exists) is { } next)
            {
                path = next;
                continue;
            }
            final = path;
            return exists ? PathState.Local : PathState.Missing;
        }
        return PathState.Unknown; // Links that go in a circle.
    }

    /// <summary>The path with its first link replaced, or null when it holds none.</summary>
    private static string? Next(string path, Func<string, (bool Exists, string? Link)> look, out bool exists)
    {
        exists = true;
        var current = path[..3];
        var parts = path[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var parent = current;
            current = Path.Combine(current, parts[i]);
            (exists, var link) = look(current);
            if (!exists) return null;
            if (link is not null) return Path.Combine([Path.Combine(parent, link), .. parts[(i + 1)..]]);
        }
        return null;
    }

    private static (bool Exists, string? Link) Look(string path)
    {
        try
        {
            // This reads the link itself. The folders above it have been checked already.
            var attributes = File.GetAttributes(path);
            if (!attributes.HasFlag(FileAttributes.ReparsePoint)) return (true, null);
            FileSystemInfo item = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path);
            // Cloud files and Store apps use the same mark without being links. A volume mounted in a folder is on this PC.
            var link = item.LinkTarget;
            return (true, link is null || IsVolume(link, path) ? null : link);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (false, null); }
    }

    /// <summary>
    /// A mounted volume reads as "Volume{id}\" with nothing in front. An ordinary link could hold the same text to hide
    /// where it leads, but only if something beside it has that name, and then it's followed like any other.
    /// </summary>
    private static bool IsVolume(string link, string path)
    {
        const string name = "Volume";
        var id = link.TrimEnd('\\');
        if (id.StartsWith(@"\\?\", StringComparison.Ordinal) || id.StartsWith(@"\??\", StringComparison.Ordinal)) id = id[4..];
        if (!id.StartsWith(name, StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(id[name.Length..], "B", out _)) return false;
        try { File.GetAttributes(Path.Combine(Path.GetDirectoryName(path)!, id)); return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e is FileNotFoundException or DirectoryNotFoundException; }
    }

    public static bool IsNetwork(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase);
        return path.Length >= 2 && path[0] is '\\' or '/' && path[1] is '\\' or '/' && !path.StartsWith(@"\\.\", StringComparison.Ordinal);
    }

    /// <summary>True for a web address, or an app's own link such as steam:. File addresses and paths aren't.</summary>
    public static bool IsWebOrAppLink(string? address)
    {
        if (string.IsNullOrEmpty(address) || address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return false;
        var colon = address.IndexOf(':');
        return colon > 1 && char.IsAsciiLetter(address[0])
            && address[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.')
            && !FileSchemes.Contains(address[..colon]);
    }

    /// <summary>A ClickOnce shortcut holds the address the app updates from, then its identity.</summary>
    public static bool IsWebInstalled(string? reference) =>
        Uri.TryCreate(reference?.Split('#')[0].Trim(), UriKind.Absolute, out var address) && address.Scheme is "http" or "https";
}
