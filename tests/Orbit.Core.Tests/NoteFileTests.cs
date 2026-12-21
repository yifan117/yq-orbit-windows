using System.Text;
using Orbit.Core.Tools;

namespace Orbit.Core.Tests;

public sealed class NoteFileTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly List<int> _waits = [];

    private string Note => Path.Combine(_temp.Path, "note.txt");
    private string Kept(int n = 1) => Path.Combine(_temp.Path, n == 1 ? "note.kept.txt" : $"note.kept-{n}.txt");
    private NoteFile Open() => new(Note, _waits.Add);
    private string[] Files() => Directory.GetFiles(_temp.Path).Select(f => Path.GetFileName(f)).Order().ToArray();

    public void Dispose() => _temp.Dispose();

    private static bool Write(NoteFile note, string text, bool last = false)
    {
        note.Set(text);
        return note.Save(last);
    }

    [Fact]
    public void KeepsTextBetweenRunsAndLeavesNothingElseBehind()
    {
        var note = Open();
        Assert.Equal("", note.Text);
        Assert.True(note.Save()); // Nothing typed, so there's nothing to write.
        Assert.Empty(Files());
        const string text = "Première ligne\r\n第二行 🚀\n\ttab ";
        note.Set(text);
        Assert.True(note.Unsaved);
        Assert.True(note.Save());
        Assert.False(note.Unsaved);
        Assert.Equal(["note.txt"], Files());
        Assert.Equal(text, File.ReadAllText(Note)); // Any other app can read it.
        Assert.Equal(text, Open().Text);
        Assert.True(Write(note, ""));
        Assert.Equal("", Open().Text);
        Assert.Equal(["note.txt"], Files());
    }

    [Fact]
    public void CreatesItsFolder()
    {
        var path = Path.Combine(_temp.Path, "new", "folder", "note.txt");
        Assert.True(Write(new NoteFile(path), "hello"));
        Assert.Equal("hello", new NoteFile(path).Text);
    }

    [Fact]
    public void StopsAtTheLimitWithoutSplittingACharacter()
    {
        var note = Open();
        note.Set(new string('a', NoteFile.MaxLength + 10));
        Assert.Equal(NoteFile.MaxLength, note.Text.Length);
        note.Set(new string('a', NoteFile.MaxLength - 1) + "🚀");
        Assert.Equal(NoteFile.MaxLength - 1, note.Text.Length);
        Assert.True(Write(note, string.Concat(Enumerable.Repeat("🚀", NoteFile.MaxLength / 2))));
        Assert.False(Open().Incomplete);
        Assert.Equal(note.Text, Open().Text);
    }

    public static readonly TheoryData<byte[], string> Damaged = new()
    {
        { [.. "Good start "u8, 0xFF, 0xFE, 0x80, .. " good end"u8], "Good start " },
        { new byte[4096], "" }, // What a power cut can leave.
        { Encoding.UTF8.GetBytes(new string('x', NoteFile.MaxLength + 1)), "xxxx" },
        { new byte[] { 0xC3 }, "" },
    };

    [Theory]
    [MemberData(nameof(Damaged))]
    public void ADamagedOrOversizedFileIsShownAndKept(byte[] bytes, string start)
    {
        File.WriteAllBytes(Note, bytes);
        var note = Open();
        Assert.True(note.Incomplete);
        Assert.StartsWith(start, note.Text);
        Assert.True(note.Text.Length <= NoteFile.MaxLength);
        Assert.True(note.Save()); // Looking changes nothing.
        Assert.Equal(["note.txt"], Files());

        Assert.True(Write(note, "new"));
        Assert.Equal(bytes, File.ReadAllBytes(Kept()));
        Assert.Equal("new", File.ReadAllText(Note));
        Assert.Equal("note.kept.txt", note.Kept);
        Assert.False(note.Incomplete);
        Assert.True(Write(note, "newer"));
        Assert.Equal(["note.kept.txt", "note.txt"], Files()); // Only once.
    }

    [Fact]
    public void ReadsOnlyWhatFitsOfAHugeFile()
    {
        using (var file = File.Create(Note)) file.SetLength(256 * 1024 * 1024);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(Open().Incomplete);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 2_000_000);
    }

    [Fact]
    public void KeepsAVersionAnotherAppWrote()
    {
        var note = Open();
        Assert.True(Write(note, "mine"));
        File.WriteAllText(Note, "from Notepad");
        Assert.True(Write(note, "mine again"));
        Assert.Equal("from Notepad", File.ReadAllText(Kept()));
        Assert.Equal("mine again", File.ReadAllText(Note));

        File.SetLastWriteTimeUtc(Note, DateTime.UtcNow.AddMinutes(5)); // Touched, but the same text.
        Assert.True(Write(note, "third"));
        File.Delete(Note);
        Assert.True(Write(note, "fourth"));
        Assert.Equal(["note.kept.txt", "note.txt"], Files());
    }

    [Fact]
    public void NeverReplacesAKeptCopy()
    {
        var note = Open();
        for (var i = 1; i <= NoteFile.MaxKept; i++)
        {
            File.WriteAllText(Note, $"other {i}");
            File.SetLastWriteTimeUtc(Note, DateTime.UtcNow.AddMinutes(i));
            Assert.True(Write(note, $"mine {i}"));
        }
        File.WriteAllText(Note, "other 6");
        _waits.Clear();
        Assert.False(Write(note, "mine 6", last: true));
        Assert.True(note.NoRoom);
        Assert.Empty(_waits); // Waiting wouldn't help.
        Assert.Equal(["other 1", "other 2", "other 3", "other 4", "other 5"], Enumerable.Range(1, 5).Select(n => File.ReadAllText(Kept(n))));
        Assert.Equal("other 6", File.ReadAllText(Note));

        note = Open(); // The typed text outlasts Orbit, even if the other program writes again.
        File.WriteAllText(Note, "other 7");
        File.SetLastWriteTimeUtc(Note, DateTime.UtcNow.AddMinutes(9));
        note = Open();
        Assert.Equal("mine 6", note.Text);
        Assert.False(Write(note, "mine 7"));
        Assert.Equal("mine 7", Open().Text);

        File.Delete(Kept(2));
        Assert.True(note.Save());
        Assert.False(note.NoRoom);
        Assert.Equal(["other 1", "other 7", "other 3", "other 4", "other 5"], Enumerable.Range(1, 5).Select(n => File.ReadAllText(Kept(n))));
        Assert.Equal("mine 7", File.ReadAllText(Note));
    }

    [Fact]
    public void ALockedFileIsNeverReplacedAndCanBeOpenedLater()
    {
        File.WriteAllText(Note, "precious");
        var note = default(NoteFile)!;
        using (new FileStream(Note, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            note = Open();
            Assert.True(note.Unread);
            Assert.NotEmpty(_waits);
            note.Set("typed anyway");
            Assert.False(note.Unsaved);
            Assert.True(note.Save(last: true));
        }
        Assert.Equal("precious", File.ReadAllText(Note));
        note.Load();
        Assert.False(note.Unread);
        Assert.Equal("precious", note.Text);
    }

    [Fact]
    public void WaitsOutAShortLockWhileOpening()
    {
        File.WriteAllText(Note, "here");
        var held = new FileStream(Note, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal("here", new NoteFile(Note, _ => held.Dispose()).Text);
    }

    [Fact]
    public void AFailedSaveKeepsTheTextAndTriesAgain()
    {
        var note = Open();
        Assert.True(Write(note, "one"));
        using (new FileStream(Note, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(Write(note, "two"));
            Assert.Empty(_waits); // Typing never waits.
            Assert.True(note.Unsaved);
            note.Load(); // Doesn't replace what was typed.
            Assert.Equal("two", note.Text);
            Assert.False(note.Save(last: true));
            Assert.NotEmpty(_waits);
        }
        Assert.Equal("one", File.ReadAllText(Note));
        Assert.True(note.Save());
        Assert.Equal("two", File.ReadAllText(Note));
        Assert.Equal(["note.txt"], Files());
    }

    [Fact]
    public void FindsTextFromASaveThatDidNotFinish()
    {
        var note = Open();
        Assert.True(Write(note, "one"));
        File.SetLastWriteTimeUtc(Note, DateTime.UtcNow.AddMinutes(-1));
        using (new FileStream(Note, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.False(Write(note, "two")); // Then Orbit quits.

        note = Open();
        Assert.Equal("two", note.Text);
        Assert.True(note.Unsaved);
        Assert.True(note.Save());
        Assert.Equal("one", File.ReadAllText(Kept()));
        Assert.Equal("two", Open().Text);

        File.Move(Note, Note + ".tmp"); // Stopped between moving the old note aside and moving the new one in.
        Assert.Equal("two", Open().Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("The whole n")]
    [InlineData("\0\0\0\0\0\0")]
    public void AnUnfinishedWriteNeverReplacesAWholeNote(string partial)
    {
        File.WriteAllText(Note, "The whole note");
        File.SetLastWriteTimeUtc(Note, DateTime.UtcNow.AddMinutes(-1));
        File.WriteAllText(Note + ".tmp", partial);
        var note = Open();
        Assert.Equal("The whole note", note.Text);
        Assert.False(note.Unsaved);
        Assert.True(Write(note, "next"));
        Assert.Equal(["note.txt"], Files());
    }

    [Fact]
    public void AnUnfinishedSaveIsFoundEvenIfTheNoteWasWrittenLater()
    {
        var note = Open();
        Assert.True(Write(note, "one"));
        using (new FileStream(Note, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.False(Write(note, "typed in Orbit", last: true));
        File.WriteAllText(Note, "saved by the other program");
        File.SetLastWriteTimeUtc(Note, DateTime.UtcNow.AddMinutes(1));

        note = Open();
        Assert.Equal("typed in Orbit", note.Text);
        Assert.True(Write(note, "typed in Orbit, and more"));
        Assert.Equal("saved by the other program", File.ReadAllText(Kept()));
        Assert.Equal(["note.kept.txt", "note.txt"], Files());
    }

    [Fact]
    public void AnUnfinishedSaveThatIsInUseIsNotOverwritten()
    {
        File.WriteAllText(Note, "one");
        File.WriteAllText(Note + ".tmp", "two");
        NoteFile note;
        using (new FileStream(Note + ".tmp", FileMode.Open, FileAccess.Read, FileShare.None))
        {
            note = Open();
            Assert.True(note.Unread);
            Assert.NotEmpty(_waits);
        }
        Assert.True(Write(note, "three")); // Nothing to save, because it can't be changed yet.
        Assert.Equal("two", File.ReadAllText(Note + ".tmp"));
        note.Load();
        Assert.Equal("two", note.Text);
        Assert.True(note.Save());
        Assert.Equal("one", File.ReadAllText(Kept()));
    }

    [Fact]
    public void ASaveAnotherProgramBlocksDoesNotDeleteTheLastOne()
    {
        var note = Open();
        File.WriteAllText(Note + ".tmp", "earlier");
        using (new FileStream(Note + ".tmp", FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) Assert.False(Write(note, "later"));
        Assert.Equal("earlier", File.ReadAllText(Note + ".tmp"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AnUnfinishedSaveCutInsideACharacterKeepsTheRest(int missing)
    {
        File.WriteAllText(Note, "old");
        var typed = string.Concat(Enumerable.Repeat("新", 20_000)); // More bytes than the limit has characters.
        File.WriteAllBytes(Note + ".tmp", Encoding.UTF8.GetBytes(typed)[..^missing]);
        var note = Open();
        Assert.Equal(typed[..^1], note.Text);
        Assert.True(note.Save());
        Assert.Equal("old", File.ReadAllText(Kept()));
        Assert.Equal(["note.kept.txt", "note.txt"], Files());
    }

    public static readonly TheoryData<byte[]> DamagedLeftovers = new()
    {
        new byte[] { (byte)'a', 0xFF, (byte)'b' },
        Encoding.UTF8.GetBytes(new string('x', NoteFile.MaxLength + 1)),
        Encoding.UTF8.GetBytes(new string('\0', NoteFile.MaxLength) + "text after it"),
    };

    [Theory]
    [MemberData(nameof(DamagedLeftovers))]
    public void ADamagedLeftoverIsMovedAsideWhole(byte[] bytes)
    {
        File.WriteAllText(Note, "note");
        File.WriteAllBytes(Note + ".tmp", bytes);
        var note = Open();
        Assert.Equal(("note", false, "note.kept.txt"), (note.Text, note.Unsaved, note.Kept));
        Assert.Equal(bytes, File.ReadAllBytes(Kept()));

        for (var n = 2; n <= NoteFile.MaxKept; n++) File.WriteAllText(Kept(n), "");
        File.WriteAllBytes(Note + ".tmp", bytes);
        note = Open();
        Assert.True(note.Unread && note.NoRoom);
        Assert.Equal(bytes, File.ReadAllBytes(Note + ".tmp"));
        File.Delete(Kept(3));
        note.Load();
        Assert.False(note.Unread || note.NoRoom);
        Assert.Equal("note", note.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Kept(3)));
    }

    /// <summary>A note whose saves are blocked, with "typed" waiting in the unfinished save, dated 2020.</summary>
    private NoteFile Blocked(bool reopened)
    {
        for (var n = 1; n <= NoteFile.MaxKept; n++) File.WriteAllText(Kept(n), $"kept {n}");
        var note = Open();
        File.WriteAllText(Note, "other");
        Assert.False(Write(note, "typed"));
        File.SetLastWriteTimeUtc(Note + ".tmp", Old);
        return reopened ? Open() : note;
    }

    private static readonly DateTime Old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ABlockedSaveLeavesTheWaitingTextAlone()
    {
        var note = Blocked(reopened: true);
        Assert.False(note.Save());
        Assert.False(note.Save(last: true));
        Assert.Equal(Old, File.GetLastWriteTimeUtc(Note + ".tmp"));
        File.Delete(Kept(1));
        Assert.True(note.Save());
        Assert.Equal("typed", File.ReadAllText(Note));
        Assert.Equal("other", File.ReadAllText(Kept()));
        Assert.False(File.Exists(Note + ".tmp"));
        Assert.True(Write(note, "next"));
        Assert.Equal("next", File.ReadAllText(Note));
    }

    [Fact]
    public void ARepeatedSaveInTheSameRunLeavesTheWaitingTextAlone()
    {
        var note = Blocked(reopened: false);
        Assert.False(note.Save()); // Its date was changed, so it's written again, once.
        var written = File.GetLastWriteTimeUtc(Note + ".tmp");
        Assert.NotEqual(Old, written);
        Thread.Sleep(30);
        Assert.False(note.Save());
        Assert.Equal(written, File.GetLastWriteTimeUtc(Note + ".tmp"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("altered")]
    [InlineData("TYPED")] // The same length.
    public void WaitingTextThatWasRemovedOrChangedIsWrittenAgain(string? changed)
    {
        var note = Blocked(reopened: true);
        if (changed is null) File.Delete(Note + ".tmp"); else File.WriteAllText(Note + ".tmp", changed);
        Assert.False(note.Save());
        Assert.Equal("typed", File.ReadAllText(Note + ".tmp"));
        File.Delete(Kept(1));
        Assert.True(note.Save());
        Assert.Equal("typed", File.ReadAllText(Note));
    }

    [Fact]
    public void AnEditThatCannotBeWrittenKeepsTheWaitingText()
    {
        var note = Blocked(reopened: true);
        using (new FileStream(Note + ".new", FileMode.Create, FileAccess.Write, FileShare.None)) Assert.False(Write(note, "typed more"));
        Assert.Equal("typed", File.ReadAllText(Note + ".tmp"));
        Assert.False(note.Save());
        Assert.Equal("typed more", File.ReadAllText(Note + ".tmp"));
        Assert.False(File.Exists(Note + ".new"));

        File.WriteAllText(Note + ".new", "typ"); // Orbit stopped partway through the next one.
        Assert.Equal("typed more", Open().Text);
    }

    [Fact]
    public void AReadOnlyNoteIsLeftAloneUntilItCanBeSaved()
    {
        File.WriteAllText(Note, "one");
        var note = Open();
        File.SetAttributes(Note, FileAttributes.ReadOnly);
        try
        {
            Assert.False(Write(note, "two", last: true));
            Assert.Equal("one", File.ReadAllText(Note));
            Assert.Equal("two", Open().Text);
        }
        finally { File.SetAttributes(Note, FileAttributes.Normal); }
        Assert.True(note.Save());
        Assert.Equal(["note.txt"], Files());
    }
}
