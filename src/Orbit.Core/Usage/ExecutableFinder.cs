namespace Orbit.Core.Usage;

/// <summary>Finds a command-line program in known install folders, then on PATH.</summary>
public static class ExecutableFinder
{
    /// <param name="preferred">Full paths to try first, in order.</param>
    /// <param name="path">A PATH value. Defaults to this process's PATH.</param>
    public static string? Find(string fileName, IEnumerable<string> preferred, string? path = null)
    {
        foreach (var candidate in preferred)
            if (File.Exists(candidate)) return candidate;

        path ??= Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var raw in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var folder = raw.Trim('"');
            // A relative entry would resolve against whatever folder Orbit was started from.
            if (!Path.IsPathFullyQualified(folder)) continue;
            var candidate = Path.Combine(folder, fileName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
