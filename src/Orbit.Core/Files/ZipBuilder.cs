using System.IO.Compression;

namespace Orbit.Core.Files;

/// <param name="LinksSkipped">Links inside the chosen folders, which aren't followed or stored.</param>
public sealed record ZipResult(string Path, int Files, int LinksSkipped);

/// <summary>
/// Puts chosen files and folders in a new ZIP. It is all or nothing: one unreadable file stops the job and says which,
/// so nobody deletes the originals believing everything was packed. Only names inside the chosen items are stored.
/// </summary>
public sealed class ZipBuilder(FileGuard guard)
{
    public const int MaxEntries = 50_000, MaxDepth = 100;
    public const long MaxBytes = 20L * 1024 * 1024 * 1024;
    private const int Block = 128 * 1024;

    // Tests lower these.
    internal int EntryLimit { get; init; } = MaxEntries;
    internal long ByteLimit { get; init; } = MaxBytes;

    private sealed record Entry(string Name, string Real, string Root, DateTime Modified, bool IsFolder);

    private static readonly EnumerationOptions Everything = new()
    {
        IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false, ReturnSpecialDirectories = false,
        MatchType = MatchType.Win32,
    };

    /// <param name="folder">Where to save it, or null for beside the first item.</param>
    /// <param name="progress">Files finished and files in all.</param>
    /// <exception cref="FileProblem" />
    public async Task<ZipResult> CreateAsync(IReadOnlyList<string> picked, string? folder, IProgress<(int Done, int Total)>? progress, CancellationToken cancel)
    {
        if (picked.Count == 0) throw new FileProblem("Choose something to zip first.");
        var items = picked.Select(guard.Check).DistinctBy(i => i.Real, StringComparer.OrdinalIgnoreCase).ToList();
        var output = guard.Output(folder ?? Path.GetDirectoryName(items[0].Path)!);
        if (items.Any(i => i.IsFolder && FileGuard.IsWithin(output, i.Real)))
            throw new FileProblem("The ZIP can’t be saved inside a folder it’s packing. Choose another folder to save in.");

        var (entries, links) = List(items, cancel);
        var files = entries.Count(e => !e.IsFolder);
        var stem = items is [var only] ? only.IsFolder ? only.Name : Path.GetFileNameWithoutExtension(only.Name) : "Archive";
        var downloaded = entries.Any(e =>
        {
            cancel.ThrowIfCancellationRequested();
            return !e.IsFolder && DownloadMark.Has(e.Real);
        });
        var path = await guard.SaveAsync(output, stem, ".zip", file =>
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
            var buffer = new byte[Block];
            var (done, bytes) = (0, 0L);
            foreach (var entry in entries)
            {
                cancel.ThrowIfCancellationRequested();
                var packed = zip.CreateEntry(entry.Name, CompressionLevel.Optimal);
                packed.LastWriteTime = ZipTime(entry.Modified);
                if (entry.IsFolder) continue;
                Copy(entry, packed, buffer, ref bytes, cancel);
                progress?.Report((++done, files));
            }
            return Task.CompletedTask;
        }, cancel, downloaded).ConfigureAwait(false);
        return new(path, files, links);
    }

    private void Copy(Entry entry, ZipArchiveEntry packed, byte[] buffer, ref long bytes, CancellationToken cancel)
    {
        using var source = guard.Open(entry.Real, entry.Root);
        using var target = packed.Open();
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            int read;
            try { read = source.Read(buffer, 0, buffer.Length); }
            catch (Exception e) when (FileGuard.IsFileError(e)) { throw FileGuard.Unread(e, Path.GetFileName(entry.Real)); }
            if (read == 0) return;
            if ((bytes += read) > ByteLimit) throw TooBig();
            target.Write(buffer, 0, read);
        }
    }

    private (List<Entry> Entries, int Links) List(List<SourceItem> items, CancellationToken cancel)
    {
        var entries = new List<Entry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (links, bytes) = (0, 0L);
        foreach (var item in items)
        {
            var name = Unique(item, names);
            if (!item.IsFolder)
            {
                var file = new FileInfo(FileGuard.Raw(item.Real));
                Add(new(name, item.Real, Path.GetDirectoryName(item.Real)!, file.LastWriteTime, false), file);
                continue;
            }
            // A stack, because deep folders would overflow a recursive walk.
            var folders = new Stack<(string Real, string Name, int Depth)>([(item.Real, name, 0)]);
            while (folders.TryPop(out var folder))
            {
                cancel.ThrowIfCancellationRequested();
                if (folder.Depth > MaxDepth) throw new FileProblem($"{item.Name} has folders more than {MaxDepth} deep, which Orbit won’t pack.");
                var info = new DirectoryInfo(FileGuard.Raw(folder.Real));
                Add(new(folder.Name + "/", folder.Real, item.Real, info.LastWriteTime, true), null);
                try
                {
                    foreach (var child in info.EnumerateFileSystemInfos("*", Everything))
                    {
                        cancel.ThrowIfCancellationRequested();
                        var real = Path.Combine(folder.Real, child.Name);
                        var isFolder = child.Attributes.HasFlag(FileAttributes.Directory);
                        if (FileGuard.IsLink(child.Attributes, real)) { links++; continue; }
                        if (FileGuard.IsOnline(child.Attributes, isFolder)) throw new FileProblem(FileGuard.OnlineOnly(child.Name));
                        var inside = folder.Name + "/" + child.Name;
                        if (isFolder) folders.Push((real, inside, folder.Depth + 1));
                        else Add(new(inside, real, item.Real, child.LastWriteTime, false), (FileInfo)child);
                    }
                }
                catch (Exception e) when (FileGuard.IsFileError(e)) { throw FileGuard.Unread(e, Path.GetFileName(folder.Real)); }
            }
        }
        return (entries, links);

        void Add(Entry entry, FileInfo? file)
        {
            if (entries.Count >= EntryLimit) throw new FileProblem($"That’s more than {EntryLimit:N0} files and folders. Zip them in smaller groups.");
            entries.Add(entry);
            try { bytes += file?.Length ?? 0; }
            catch (Exception e) when (FileGuard.IsFileError(e)) { throw FileGuard.Unread(e, file!.Name); }
            if (bytes > ByteLimit) throw TooBig();
        }
    }

    private FileProblem TooBig() => new($"That’s more than {ByteLimit / (1024 * 1024 * 1024)} GB. Zip it in smaller groups.");

    /// <summary>Two items from different folders can share a name.</summary>
    private static string Unique(SourceItem item, HashSet<string> names)
    {
        if (names.Add(item.Name)) return item.Name;
        var extension = item.IsFolder ? "" : Path.GetExtension(item.Name);
        var stem = item.Name[..^extension.Length];
        for (var n = 2; ; n++)
            if (names.Add($"{stem} ({n}){extension}")) return $"{stem} ({n}){extension}";
    }

    /// <summary>ZIP can only store dates from 1980 to 2107.</summary>
    internal static DateTimeOffset ZipTime(DateTime modified) => new(DateTime.SpecifyKind(
        modified.Year < 1980 ? new DateTime(1980, 1, 1) : modified.Year > 2107 ? new DateTime(2107, 12, 31) : modified, DateTimeKind.Unspecified), TimeSpan.Zero);
}
