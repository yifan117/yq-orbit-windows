using Microsoft.Win32.SafeHandles;
using Orbit.Core.Tools;

namespace Orbit.Core.Files;

/// <summary>Something stopped a file job, in words the user can act on.</summary>
public sealed class FileProblem(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A file or folder that passed <see cref="FileGuard.Check"/>.</summary>
/// <param name="Path">Where it was picked from.</param>
/// <param name="Real">The same item with every link in the folders above it resolved.</param>
public sealed record SourceItem(string Path, string Real, bool IsFolder)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>The few file operations that need Windows itself. These versions work anywhere, and the app passes stricter ones.</summary>
public class FileCalls
{
    /// <summary>Where an open file really is, or null when the system can't say.</summary>
    public virtual string? RealPath(SafeFileHandle file) => null;

    /// <summary>Makes a new file that nothing else can open yet.</summary>
    /// <param name="downloaded">Marks it as from the internet.</param>
    public virtual FileStream Create(string path, bool downloaded)
    {
        var file = new FileStream(FileGuard.Raw(path), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        if (downloaded) DownloadMark.Add(path);
        return file;
    }

    /// <summary>Gives a finished file its real name. It must fail if that name is taken.</summary>
    public virtual void Finish(FileStream file, string path, string target)
    {
        file.Dispose();
        File.Move(FileGuard.Raw(path), FileGuard.Raw(target), overwrite: false);
    }
}

/// <summary>
/// Keeps file jobs on this PC and inside what the user picked. Links are never followed out of a picked folder,
/// other computers and online-only files are refused before they're contacted, and each file is checked again once it's open.
/// </summary>
/// <param name="follow">Resolves the links in a path. The app passes Windows' own answer.</param>
public sealed class FileGuard(Func<string, (PathState State, string Final)>? follow = null, FileCalls? calls = null)
{
    private readonly FileCalls _calls = calls ?? new();

    // Opening one of these downloads it.
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnRead = (FileAttributes)0x400000;

    private readonly Func<string, (PathState State, string Final)> _follow = follow ?? (p => (LaunchTarget.Follow(p, out var final), final));

    /// <summary>Checks a picked file or folder without opening it.</summary>
    /// <exception cref="FileProblem" />
    public SourceItem Check(string picked)
    {
        var path = Plain(picked);
        var name = Path.GetFileName(path);
        if (name.Length == 0) throw new FileProblem("Choose a file or folder, not a whole drive.");
        var real = Path.Combine(Folder(Path.GetDirectoryName(path)!, name), name);
        FileAttributes attributes;
        bool link;
        try
        {
            attributes = File.GetAttributes(Raw(real));
            link = IsLink(attributes, real);
        }
        catch (Exception e) when (IsFileError(e)) { throw Unread(e, name); }
        var folder = attributes.HasFlag(FileAttributes.Directory);
        if (link) throw new FileProblem($"{name} is a link. Add the item it leads to instead.");
        if (IsOnline(attributes, folder)) throw new FileProblem(OnlineOnly(name));
        return new(path, real, folder);
    }

    /// <summary>Checks the folder a result will be saved in.</summary>
    /// <returns>The folder with its links resolved.</returns>
    /// <exception cref="FileProblem" />
    public string Output(string picked)
    {
        var path = Plain(picked);
        var real = Folder(path, Path.GetFileName(path));
        return Directory.Exists(Raw(real)) ? real : throw new FileProblem("The folder to save in isn’t there any more. Choose another one.");
    }

    /// <summary>Opens a file to read, refusing one that another app is changing or that was swapped for a link.</summary>
    /// <param name="root">The folder the file has to be in, with links resolved.</param>
    /// <exception cref="FileProblem" />
    public FileStream Open(string real, string root)
    {
        var name = Path.GetFileName(real);
        FileStream? file = null;
        try
        {
            if (IsOnline(File.GetAttributes(Raw(real)), folder: false)) throw new FileProblem(OnlineOnly(name));
            file = new FileStream(Raw(real), FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            if (_calls.RealPath(file.SafeFileHandle) is { } actual && !IsWithin(actual, root))
                throw new FileProblem($"{name} changed while Orbit was reading it, so nothing was saved.");
            return file;
        }
        catch (Exception e)
        {
            file?.Dispose();
            if (IsFileError(e)) throw Unread(e, name);
            throw;
        }
    }

    /// <summary>
    /// Saves a finished file under a new name. It never writes over anything. While it's being written it has a temporary
    /// name, and the app's version is deleted by Windows if Orbit stops for any reason, even a crash.
    /// </summary>
    /// <param name="folder">A folder from <see cref="Output"/>.</param>
    /// <returns>Where it was saved.</returns>
    /// <exception cref="FileProblem" />
    public async Task<string> SaveAsync(string folder, string stem, string extension, Func<FileStream, Task> write, CancellationToken cancel, bool downloaded = false)
    {
        var temp = Path.Combine(folder, $"Orbit unfinished {Guid.NewGuid():N}.tmp");
        FileStream? file = null;
        var saved = false;
        try
        {
            file = _calls.Create(temp, downloaded);
            // Windows won't move or replace a folder that holds an open file, so one check covers the rest of the job.
            if (_calls.RealPath(file.SafeFileHandle) is { } actual && !actual.Equals(temp, StringComparison.OrdinalIgnoreCase))
                throw new FileProblem("The folder to save in changed while Orbit was working, so nothing was saved.");
            await write(file).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            file.Flush(flushToDisk: true);
            cancel.ThrowIfCancellationRequested();
            var target = Finish(file, temp, folder, NewName.Stem(stem), extension);
            saved = true;
            return target;
        }
        catch (Exception e) when (IsFileError(e)) { throw Unsaved(e); }
        finally
        {
            try { file?.Dispose(); } catch (IOException) { } // A full disk can fail again here.
            if (file is not null && !saved) Delete(temp);
        }
    }

    private string Finish(FileStream file, string temp, string folder, string stem, string extension)
    {
        for (var n = 1; n <= NewName.MaxTries; n++)
        {
            var target = Path.Combine(folder, (n == 1 ? stem : $"{stem} ({n})") + extension);
            // Windows refuses a name that's taken, even if it appeared just now.
            try { _calls.Finish(file, temp, target); return target; }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 80 or 183) { }
        }
        throw new FileProblem($"There are already {NewName.MaxTries:N0} files with that name. Choose another folder.");
    }

    private static void Delete(string temp)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Antivirus programs can hold a new file for a moment.
            try { File.Delete(Raw(temp)); return; }
            catch (Exception e) when (IsFileError(e))
            {
                if (attempt == 5) return;
                Thread.Sleep(40 * attempt);
            }
        }
    }

    private string Folder(string folder, string name)
    {
        var (state, final) = _follow(folder);
        return state switch
        {
            PathState.Local => final,
            PathState.Missing => throw new FileProblem(Missing(name)),
            PathState.Network => throw new FileProblem($"{name} is on another computer. Copy it to this PC first."),
            _ => throw new FileProblem($"Orbit couldn’t check where {name} is stored, so it left it alone."),
        };
    }

    /// <summary>An ordinary path on a drive letter. Device names and pipes don't have one.</summary>
    private static string Plain(string picked)
    {
        if (picked.StartsWith(@"\\?\", StringComparison.Ordinal) && picked.Length > 6 && picked[5] == ':') picked = picked[4..];
        var name = Path.GetFileName(picked);
        if (LaunchTarget.IsNetwork(picked)) throw new FileProblem($"{name} is on another computer. Copy it to this PC first.");
        // Windows drops these, which could quietly pick the file beside it.
        if (picked.Split('\\', '/').Any(part => part is not ("." or "..") && part.EndsWith('.') || part.EndsWith(' ')))
            throw new FileProblem($"Orbit can’t use {name}, because a name in its path ends in a dot or space. Rename it first.");
        var path = Path.IsPathFullyQualified(picked) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(picked)) : "";
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path.IndexOf(':', 2) >= 0)
            throw new FileProblem("Orbit can only use ordinary files and folders on this PC.");
        return path;
    }

    /// <summary>A link to another place. Cloud files and Store apps carry the same mark without being one.</summary>
    internal static bool IsLink(FileAttributes attributes, string path)
    {
        if (!attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        FileSystemInfo item = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(Raw(path)) : new FileInfo(Raw(path));
        return item.LinkTarget is not null;
    }

    internal static bool IsOnline(FileAttributes attributes, bool folder) =>
        (attributes & (folder ? RecallOnOpen : RecallOnOpen | RecallOnRead | FileAttributes.Offline)) != 0;

    internal static string OnlineOnly(string name) =>
        $"{name} is only online. In File Explorer, choose Always keep on this device, then try again.";

    private static string Missing(string name) => $"Couldn’t find {name}. It may have been moved or deleted.";

    /// <summary>Stops Windows treating names such as "aux" or "notes." as something else.</summary>
    public static string Raw(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    public static bool IsWithin(string path, string folder)
    {
        folder = folder.TrimEnd('\\');
        return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '\\');
    }

    internal static bool IsFileError(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    internal static FileProblem Unread(Exception e, string name) => new((e.HResult & 0xFFFF) switch
    {
        2 or 3 => Missing(name),
        32 or 33 => $"{name} is open in another app. Close it there, then try again.",
        5 => $"Windows won’t let Orbit read {name}.",
        _ => $"Couldn’t read {name}.",
    }, e);

    internal static FileProblem Unsaved(Exception e) => new((e.HResult & 0xFFFF) switch
    {
        39 or 112 => "There isn’t enough free space to save it.",
        5 or 19 => "Windows won’t let Orbit save in that folder. Choose another one.",
        223 => "The result is too big for that drive. Choose a folder on another one.",
        _ => "Couldn’t save it in that folder.",
    }, e);
}

/// <summary>Names for files Orbit makes.</summary>
internal static class NewName
{
    internal const int MaxTries = 1000;
    private const int MaxStem = 200;

    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>A name that is short enough to number and that Windows won't mistake for a device.</summary>
    internal static string Stem(string name)
    {
        if (name.Length > MaxStem) name = name[..(char.IsHighSurrogate(name[MaxStem - 1]) ? MaxStem - 1 : MaxStem)];
        name = name.Trim(' ').TrimEnd('.', ' ');
        if (name.Length == 0) name = "Untitled";
        return Devices.Contains(name.Split('.')[0].TrimEnd(' ')) ? "_" + name : name;
    }
}

/// <summary>The mark browsers leave on downloads. Windows uses it to warn before opening them.</summary>
public static class DownloadMark
{
    public static bool Has(string path)
    {
        try
        {
            using var reader = new StreamReader(FileGuard.Raw(path) + ":Zone.Identifier");
            var text = new char[4096];
            var mark = new string(text, 0, reader.ReadBlock(text));
            return mark.Contains("ZoneId=3", StringComparison.OrdinalIgnoreCase) || mark.Contains("ZoneId=4", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (FileGuard.IsFileError(e) || e is ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>Drives that can't hold the mark, such as many USB sticks, go without, as they do for browsers.</summary>
    public static void Add(string path)
    {
        try
        {
            // The file itself is already open with the right to delete it, which this has to allow.
            using var mark = new FileStream(FileGuard.Raw(path) + ":Zone.Identifier", FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            mark.Write("[ZoneTransfer]\r\nZoneId=3\r\n"u8);
        }
        catch (Exception e) when (FileGuard.IsFileError(e) || e is ArgumentException or NotSupportedException) { }
    }
}
