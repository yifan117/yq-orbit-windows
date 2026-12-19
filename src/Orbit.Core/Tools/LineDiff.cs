namespace Orbit.Core.Tools;

public enum DiffKind { Same, Removed, Added }

public sealed record DiffRow(DiffKind Kind, int? Left, int? Right, string Text)
{
    public string Marker => Kind switch { DiffKind.Removed => "-", DiffKind.Added => "+", _ => " " };
}

/// <summary>Line comparison using a longest-common-subsequence table. Bounded to keep it instant.</summary>
public static class LineDiff
{
    public const int MaxLines = 500;
    public const int MaxBytes = 32 * 1024;

    public sealed record Result(IReadOnlyList<DiffRow> Rows)
    {
        public int Added => Rows.Count(r => r.Kind == DiffKind.Added);
        public int Removed => Rows.Count(r => r.Kind == DiffKind.Removed);
        public string Unified => string.Join("\n", Rows.Select(r => r.Marker + " " + r.Text));
    }

    private static string[] Lines(string text)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxBytes) throw new TransformException("Use up to 32 KiB per side.");
        var lines = text.Length == 0 ? [] : text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length > MaxLines) throw new TransformException($"Use up to {MaxLines} lines per side.");
        return lines;
    }

    public static Result Compare(string original, string revision)
    {
        var a = Lines(original);
        var b = Lines(revision);
        // Intern lines so the table compares integers, independent of line length.
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int Id(string s) => ids.TryGetValue(s, out var id) ? id : ids[s] = ids.Count;
        var x = a.Select(Id).ToArray();
        var y = b.Select(Id).ToArray();

        var table = new int[x.Length + 1, y.Length + 1];
        for (var i = x.Length - 1; i >= 0; i--)
            for (var j = y.Length - 1; j >= 0; j--)
                table[i, j] = x[i] == y[j] ? table[i + 1, j + 1] + 1 : Math.Max(table[i + 1, j], table[i, j + 1]);

        var rows = new List<DiffRow>();
        int p = 0, q = 0;
        var removed = new List<DiffRow>();
        var added = new List<DiffRow>();
        void Flush()
        {
            rows.AddRange(removed);
            rows.AddRange(added);
            removed.Clear();
            added.Clear();
        }
        while (p < x.Length || q < y.Length)
        {
            if (p < x.Length && q < y.Length && x[p] == y[q])
            {
                Flush();
                rows.Add(new DiffRow(DiffKind.Same, p + 1, q + 1, a[p]));
                p++; q++;
            }
            else if (q < y.Length && (p == x.Length || table[p, q + 1] >= table[p + 1, q]))
            {
                added.Add(new DiffRow(DiffKind.Added, null, q + 1, b[q]));
                q++;
            }
            else
            {
                removed.Add(new DiffRow(DiffKind.Removed, p + 1, null, a[p]));
                p++;
            }
        }
        Flush();
        return new Result(rows);
    }
}
