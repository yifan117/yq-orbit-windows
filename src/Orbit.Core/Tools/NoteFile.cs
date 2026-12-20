using System.Text;

namespace Orbit.Core.Tools;

/// <summary>
/// One plain-text note, kept in its own file so writing it never touches the settings. It is not encrypted.
/// A file Orbit can't fully read, or that something else changed, is moved aside before Orbit writes over it.
/// </summary>
public sealed class NoteFile
{
    public const int MaxLength = 50_000;
    public const int MaxKept = 5;
    private const int QuickAttempts = 3, PatientAttempts = 8;

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);
    private static readonly UTF8Encoding Lenient = new(false);

    private readonly string _path;
    private readonly Action<int> _wait;
    private string _saved = "";
    private (DateTime Written, long Length)? _stamp;
    private bool _setAside;

    /// <param name="wait">Waits this many milliseconds between attempts. Tests replace it.</param>
    public NoteFile(string path, Action<int>? wait = null)
    {
        _path = path;
        _wait = wait ?? Thread.Sleep;
        Load();
    }

    private string Temp => _path + ".tmp";

    public string Text { get; private set; } = "";

    /// <summary>The file is there but couldn't be opened. The note can't be changed until <see cref="Load"/> works.</summary>
    public bool Unread { get; private set; }

    /// <summary>The file held something Orbit couldn't show in full, so the next save keeps a copy of it.</summary>
    public bool Incomplete { get; private set; }

    /// <summary>The name of the last file moved aside, or null.</summary>
    public string? Kept { get; private set; }

    public bool Unsaved => !Unread && !string.Equals(Text, _saved, StringComparison.Ordinal);

    /// <summary>Reads the file. Text that hasn't been saved yet is never replaced.</summary>
    public void Load()
    {
        if (Unsaved) return;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Read();
                Unread = false;
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Backup, sync and antivirus programs can hold the file for a moment.
                if (attempt < QuickAttempts) { _wait(30 * attempt); continue; }
                Unread = true;
                return;
            }
        }
    }

    private void Read()
    {
        var stamp = Stamp(_path);
        var note = stamp is null ? (Text: "", Whole: true) : Read(_path);
        // Orbit's last save may have been written but never moved into place, because the file was in use or the PC stopped.
        var newer = Stamp(Temp) is { } temp && (stamp is null || temp.Written > stamp.Value.Written) ? ReadTemp() : null;
        if (newer is not null && note.Text.StartsWith(newer, StringComparison.Ordinal)) newer = null; // Cut short, or the same.
        _stamp = stamp;
        _saved = note.Text;
        _setAside = stamp is not null && (!note.Whole || newer is not null);
        Incomplete = !note.Whole;
        Text = newer ?? note.Text;
    }

    private string? ReadTemp()
    {
        try { return Read(Temp) is { Whole: true, Text: var text } ? text : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Reads no more than the limit, whatever the size of the file.</summary>
    private static (string Text, bool Whole) Read(string path)
    {
        try { return Read(path, Strict); }
        catch (DecoderFallbackException) { return (Read(path, Lenient).Text, false); }
    }

    private static (string Text, bool Whole) Read(string path, Encoding encoding)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file, encoding, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[MaxLength + 1];
        var read = new string(buffer, 0, reader.ReadBlock(buffer));
        var text = Fit(read);
        return (text, text.Length == read.Length);
    }

    /// <summary>Drops null characters, which a file can be full of after a power cut, and anything past the limit.</summary>
    private static string Fit(string text)
    {
        if (text.Contains('\0')) text = text.Replace("\0", "");
        if (text.Length <= MaxLength) return text;
        return text[..(char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength)];
    }

    public void Set(string text)
    {
        if (!Unread) Text = Fit(text);
    }

    /// <summary>Writes the note beside the old one, then swaps them, so the file is always whole.</summary>
    /// <param name="last">There won't be another chance, so keep trying a little longer.</param>
    /// <returns>False if it couldn't be saved. The text is still here to try again.</returns>
    public bool Save(bool last = false)
    {
        if (!Unsaved) return true;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Write(Text);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!last || attempt >= PatientAttempts) return false;
                _wait(25 * attempt);
            }
        }
    }

    private void Write(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        try
        {
            using var file = new FileStream(Temp, FileMode.Create, FileAccess.Write, FileShare.None);
            file.Write(Lenient.GetBytes(text));
            file.Flush(flushToDisk: true); // Otherwise a power cut can leave the right size but no text.
        }
        catch (IOException)
        {
            // Don't leave half a note behind when the disk is full.
            try { File.Delete(Temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        if (File.Exists(_path) && (_setAside || ChangedElsewhere())) SetAside();
        File.Move(Temp, _path, overwrite: true);
        _saved = text;
        _setAside = false;
        Incomplete = false;
        _stamp = Stamp(_path);
    }

    private bool ChangedElsewhere()
    {
        if (Stamp(_path) == _stamp) return false;
        var (text, whole) = Read(_path);
        return !whole || text != _saved;
    }

    /// <summary>Moves the file aside. Earlier ones stay, since the first is the likeliest to hold everything.</summary>
    private void SetAside()
    {
        var (folder, name) = (Path.GetDirectoryName(_path)!, Path.GetFileNameWithoutExtension(_path));
        var copies = Enumerable.Range(1, MaxKept).Select(n => Path.Combine(folder, n == 1 ? $"{name}.kept.txt" : $"{name}.kept-{n}.txt")).ToList();
        var copy = copies.Find(c => !Path.Exists(c)) ?? copies[^1];
        if (File.Exists(copy)) File.SetAttributes(copy, FileAttributes.Normal);
        File.Move(_path, copy, overwrite: true);
        Kept = Path.GetFileName(copy);
    }

    private static (DateTime Written, long Length)? Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
    }
}
