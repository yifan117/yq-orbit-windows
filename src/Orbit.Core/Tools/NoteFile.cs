using System.Text;

namespace Orbit.Core.Tools;

/// <summary>
/// One plain-text note, kept in its own file so writing it never touches the settings. It is not encrypted.
/// A file Orbit can't fully read, or that something else changed, is moved aside before Orbit writes over it.
/// Files moved aside are never replaced. When there's no room for another, nothing is saved over until there is.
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
    private (string Text, DateTime Written, long Length)? _waiting; // What the unfinished save is known to hold.

    /// <param name="wait">Waits this many milliseconds between attempts. Tests replace it.</param>
    public NoteFile(string path, Action<int>? wait = null)
    {
        _path = path;
        _wait = wait ?? Thread.Sleep;
        Load();
    }

    private string Temp => _path + ".tmp";

    /// <summary>Where text is first written. It's never read, because it may be cut short.</summary>
    private string New => _path + ".new";

    public string Text { get; private set; } = "";

    /// <summary>The file is there but couldn't be opened. The note can't be changed until <see cref="Load"/> works.</summary>
    public bool Unread { get; private set; }

    /// <summary>The file held something Orbit couldn't show in full, so the next save keeps a copy of it.</summary>
    public bool Incomplete { get; private set; }

    /// <summary>The name of the last file moved aside, or null.</summary>
    public string? Kept { get; private set; }

    /// <summary>
    /// Another version needs keeping, but there are already <see cref="MaxKept"/>. Until one is moved or deleted, the note
    /// stays as it is and new text waits in the unfinished save, or <see cref="Unread"/> is set.
    /// </summary>
    public bool NoRoom { get; private set; }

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
                if (attempt < QuickAttempts && !NoRoom) { _wait(30 * attempt); continue; }
                Unread = true;
                return;
            }
        }
    }

    private void Read()
    {
        NoRoom = false;
        _waiting = null;
        var stamp = Stamp(_path);
        var note = stamp is null ? (Text: "", Whole: true, All: true) : Read(_path);
        // Orbit's last save may have been written but never moved into place, because the file was in use or the PC stopped.
        // Every save that works takes this file away, so it's text the note never got, even if the note was written later.
        var unfinished = Stamp(Temp) is { } left ? ReadTemp(left) : null;
        if (unfinished is not null && note.Text.StartsWith(unfinished, StringComparison.Ordinal)) unfinished = null; // Cut short, or the same.
        _stamp = stamp;
        _saved = note.Text;
        _setAside = stamp is not null && (!note.Whole || unfinished is not null);
        Incomplete = !note.Whole;
        Text = unfinished ?? note.Text;
    }

    /// <summary>
    /// The text of an unfinished save. One that stopped partway can end inside a character or in null characters, and neither
    /// holds any text. Anything else that can't be shown in full isn't from a save, so it's moved aside.
    /// </summary>
    private string? ReadTemp((DateTime Written, long Length) stamp)
    {
        var (text, whole, all) = Read(Temp);
        if (whole)
        {
            _waiting = (text, stamp.Written, stamp.Length);
            return text;
        }
        var cut = text.EndsWith('\uFFFD') ? text[..^1] : text;
        if (all && !cut.Contains('\uFFFD')) return cut;
        SetAside(Temp);
        return null;
    }

    /// <summary>Reads no more than the limit, whatever the size of the file. All is false if there was more.</summary>
    private static (string Text, bool Whole, bool All) Read(string path)
    {
        try { return Read(path, Strict); }
        catch (DecoderFallbackException) { return Read(path, Lenient) with { Whole = false }; }
    }

    private static (string Text, bool Whole, bool All) Read(string path, Encoding encoding)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file, encoding, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[MaxLength + 1];
        var read = new string(buffer, 0, reader.ReadBlock(buffer));
        var text = Fit(read);
        return (text, text.Length == read.Length, read.Length <= MaxLength);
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
                if (!last || NoRoom || attempt >= PatientAttempts) return false;
                _wait(25 * attempt);
            }
        }
    }

    private void Write(string text)
    {
        NoRoom = false;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        // A blocked save is tried every second, and this may be the only copy of the text, so leave it alone if it's right.
        if (_waiting is null || _waiting != Waiting(text)) WriteTemp(text);
        if (File.Exists(_path) && (_setAside || ChangedElsewhere())) SetAside(_path);
        File.Move(Temp, _path, overwrite: true);
        _waiting = null;
        _saved = text;
        _setAside = false;
        Incomplete = false;
        _stamp = Stamp(_path);
    }

    private (string Text, DateTime Written, long Length)? Waiting(string text) => Stamp(Temp) is { } stamp ? (text, stamp.Written, stamp.Length) : null;

    /// <summary>Replaces the unfinished save in one step, so the earlier one lasts until this one is whole.</summary>
    private void WriteTemp(string text)
    {
        var file = new FileStream(New, FileMode.Create, FileAccess.Write, FileShare.None);
        try
        {
            using var _ = file;
            file.Write(Lenient.GetBytes(text));
            file.Flush(flushToDisk: true); // Otherwise a power cut can leave the right size but no text.
        }
        catch (IOException)
        {
            // Don't leave half a note behind when the disk is full.
            try { File.Delete(New); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        File.Move(New, Temp, overwrite: true);
        _waiting = Waiting(text);
    }

    private bool ChangedElsewhere()
    {
        if (Stamp(_path) == _stamp) return false;
        var (text, whole, _) = Read(_path);
        return !whole || text != _saved;
    }

    /// <summary>Moves a file aside, never over another one.</summary>
    private void SetAside(string path)
    {
        var (folder, name) = (Path.GetDirectoryName(_path)!, Path.GetFileNameWithoutExtension(_path));
        var copy = Enumerable.Range(1, MaxKept).Select(n => Path.Combine(folder, n == 1 ? $"{name}.kept.txt" : $"{name}.kept-{n}.txt"))
            .FirstOrDefault(c => !Path.Exists(c));
        if (copy is null)
        {
            NoRoom = true;
            throw new IOException($"There are already {MaxKept} kept notes.");
        }
        File.Move(path, copy);
        Kept = Path.GetFileName(copy);
    }

    private static (DateTime Written, long Length)? Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
    }
}
