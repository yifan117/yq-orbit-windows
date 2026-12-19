using System.Text;

namespace Orbit.Core.Usage;

/// <summary>
/// Streams complete lines of a JSONL file from a byte offset without holding message text.
/// Lines over <see cref="MaxLine"/> bytes are skipped and reported as partial.
/// </summary>
internal static class JsonLines
{
    public const int MaxLine = 2 * 1024 * 1024;

    /// <param name="onLine">Called for each complete line that contains <paramref name="marker"/>.</param>
    /// <returns>The offset just after the last complete line, and whether any line was skipped.</returns>
    public static (long Offset, bool Partial) Read(string path, long offset, string marker,
        Action<ReadOnlyMemory<byte>> onLine, CancellationToken cancel = default)
    {
        var needle = Encoding.UTF8.GetBytes(marker);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        if (offset < 0 || offset > stream.Length) offset = 0; // Truncated or replaced.
        stream.Seek(offset, SeekOrigin.Begin);

        var buffer = new byte[128 * 1024];
        using var line = new MemoryStream();
        var oversized = false;
        var partial = false;
        var complete = offset;
        var bufferStart = offset;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var start = 0;
            while (start < read)
            {
                var newline = Array.IndexOf(buffer, (byte)'\n', start, read - start);
                var end = newline < 0 ? read : newline;
                if (!oversized && line.Length + (end - start) > MaxLine) { oversized = true; partial = true; }
                if (!oversized) line.Write(buffer, start, end - start);
                if (newline < 0) break;

                complete = bufferStart + newline + 1;
                start = newline + 1;
                if (!oversized)
                {
                    var bytes = line.GetBuffer().AsMemory(0, (int)line.Length);
                    if (bytes.Span.IndexOf(needle) >= 0) onLine(bytes);
                }
                line.SetLength(0);
                oversized = false;
            }
            bufferStart += read;
        }
        return (complete, partial);
    }
}
