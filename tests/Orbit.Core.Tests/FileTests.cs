using System.IO.Compression;
using System.Text;
using Orbit.Core.Files;
using Orbit.Core.Tools;

namespace Orbit.Core.Tests;

public sealed class FileTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FileGuard _guard = new();
    public void Dispose() => _folder.Dispose();

    private string At(string name) => Path.Combine(_folder.Path, name);
    private Task<ZipResult> Zip(params string[] picked) => new ZipBuilder(_guard).CreateAsync(picked, null, null, default);
    private static async Task<string> Problem(Func<Task> job) => (await Assert.ThrowsAsync<FileProblem>(job)).Message;
    private static string Refused(Action job) => Assert.Throws<FileProblem>(job).Message;

    /// <summary>A failed job must leave the folder as it found it.</summary>
    private void NothingNew(params string[] expected) =>
        Assert.Equal(expected.Order(), Directory.GetFileSystemEntries(_folder.Path).Select(Path.GetFileName).Order());

    private static Dictionary<string, string> Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.ToDictionary(e => e.FullName, e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); });
    }

    [Fact]
    public async Task ZipKeepsContentsAndOnlyTheChosenNames()
    {
        _folder.File(@"Trip\day one\notes.txt", "hello");
        _folder.File(@"Trip\ünï 😀.txt", "é");
        Directory.CreateDirectory(At(@"Trip\empty"));
        var file = _folder.File("a.txt", "one");
        var other = _folder.File(@"else\A.txt", "two");
        File.SetLastWriteTime(file, new DateTime(2020, 2, 3, 4, 5, 6));

        var result = await Zip(At("Trip"), file, other, file);
        Assert.Equal((At("Archive.zip"), 4, 0), (result.Path, result.Files, result.LinksSkipped));
        var read = Read(result.Path);
        Assert.Equal(["A (2).txt", "Trip/", "Trip/day one/", "Trip/day one/notes.txt", "Trip/empty/", "Trip/ünï 😀.txt", "a.txt"],
            read.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("hello", "é", "one", "two"), (read["Trip/day one/notes.txt"], read["Trip/ünï 😀.txt"], read["a.txt"], read["A (2).txt"]));
        using var zip = ZipFile.OpenRead(result.Path);
        Assert.Equal(new DateTime(2020, 2, 3, 4, 5, 6), zip.GetEntry("a.txt")!.LastWriteTime.DateTime);
        Assert.Empty(Directory.GetFiles(_folder.Path, "*.tmp"));
    }

    [Fact]
    public async Task ZipNeverOverwrites()
    {
        var file = _folder.File("a.txt", "one");
        _folder.File("a.zip", "mine");
        Directory.CreateDirectory(At("a (2).zip"));
        Assert.Equal(At("a (3).zip"), (await Zip(file)).Path);
        Assert.Equal("mine", File.ReadAllText(At("a.zip")));
        // A folder's name can hold dots, which aren't an extension.
        Directory.CreateDirectory(At("v1.2"));
        Assert.Equal(At("v1.2.zip"), (await Zip(At("v1.2"))).Path);
    }

    [Fact]
    public async Task ZipLeavesOutLinks()
    {
        var secret = _folder.File(@"private\secret.txt", "secret");
        _folder.File(@"Trip\a.txt", "a");
        File.CreateSymbolicLink(At(@"Trip\link.txt"), secret);
        Directory.CreateSymbolicLink(At(@"Trip\folder"), At("private"));
        Directory.CreateSymbolicLink(At(@"Trip\loop"), At("Trip"));
        File.CreateSymbolicLink(At(@"Trip\broken"), At("gone"));
        var result = await Zip(At("Trip"));
        Assert.Equal(4, result.LinksSkipped);
        Assert.Equal(["Trip/", "Trip/a.txt"], Read(result.Path).Keys.Order());

        Assert.Contains("is a link", await Problem(() => Zip(At(@"Trip\folder"))));
        Assert.Contains("is a link", await Problem(() => Zip(At(@"Trip\link.txt"))));
    }

    [Fact]
    public async Task ZipStopsWhenAFileCannotBeRead()
    {
        _folder.File(@"Trip\a.txt", "a");
        var busy = _folder.File(@"Trip\b.txt", "b");
        using (File.Open(busy, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            Assert.Equal("b.txt is open in another app. Close it there, then try again.", await Problem(() => Zip(At("Trip"))));
        NothingNew("Trip");
        Assert.Contains("Couldn’t find gone.txt", await Problem(() => Zip(At("gone.txt"))));
        Assert.Contains("Couldn’t find a.txt", await Problem(() => Zip(At(@"gone\a.txt"))));
        NothingNew("Trip");
    }

    [Fact]
    public async Task ZipHasLimitsAndCanBeCancelled()
    {
        for (var i = 0; i < 5; i++) _folder.File($@"Trip\{i}.txt", new string('x', 100));
        Assert.Contains("more than 5 files", await Problem(() => new ZipBuilder(_guard) { EntryLimit = 5 }.CreateAsync([At("Trip")], null, null, default)));
        Assert.Contains("GB", await Problem(() => new ZipBuilder(_guard) { ByteLimit = 499 }.CreateAsync([At("Trip")], null, null, default)));

        using var stop = new CancellationTokenSource();
        var progress = new Now(stop.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ZipBuilder(_guard).CreateAsync([At("Trip")], null, progress, stop.Token));
        NothingNew("Trip");
    }

    private sealed class Now(Action report) : IProgress<(int Done, int Total)>
    {
        public void Report((int Done, int Total) value) => report();
    }

    [Fact]
    public async Task ZipCannotPackItself()
    {
        _folder.File(@"Trip\in\a.txt", "a");
        Directory.CreateSymbolicLink(At("way in"), At(@"Trip\in"));
        foreach (var output in new[] { At("Trip"), At(@"trip\in"), At("way in") })
            Assert.Contains("inside a folder", await Problem(() => new ZipBuilder(_guard).CreateAsync([At("Trip")], output, null, default)));
    }

    [Fact]
    public async Task ZipHandlesOddNamesAndVeryDeepFolders()
    {
        var root = @"\\?\" + At("Trip");
        Directory.CreateDirectory(root);
        // Windows apps can't make these names the usual way, but other systems can.
        string[] odd = ["aux", "nul.txt", "dots..", "space "];
        foreach (var name in odd) File.WriteAllText($@"{root}\{name}", name);
        try
        {
            var read = Read((await Zip(At("Trip"))).Path);
            foreach (var name in odd) Assert.Equal(name, read["Trip/" + name]);
        }
        finally { foreach (var name in odd) File.Delete($@"{root}\{name}"); }

        Directory.CreateDirectory(root + string.Concat(Enumerable.Repeat(@"\d", ZipBuilder.MaxDepth + 1)));
        Assert.Contains("deep", await Problem(() => Zip(At("Trip"))));
    }

    [Fact]
    public async Task ZipStaysMarkedAsDownloaded()
    {
        var file = _folder.File("setup.txt", "x");
        Assert.False(DownloadMark.Has((await Zip(file)).Path));
        File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.com/private");
        var zip = (await Zip(file)).Path;
        Assert.True(DownloadMark.Has(zip));
        Assert.DoesNotContain("example", File.ReadAllText(zip + ":Zone.Identifier"));
    }

    [Theory]
    [InlineData(@"\\server\share\a.txt", "another computer")]
    [InlineData(@"\\?\UNC\server\share\a.txt", "another computer")]
    [InlineData(@"\\.\COM1", "ordinary files")]
    [InlineData(@"\\.\pipe\x", "ordinary files")]
    [InlineData(@"\\.\PhysicalDrive0", "ordinary files")]
    [InlineData(@"\\?\Volume{0}\a.txt", "ordinary files")]
    [InlineData(@"C:\a.txt:hidden", "ordinary files")]
    [InlineData(@"a.txt", "ordinary files")]
    [InlineData(@"C:a.txt", "ordinary files")]
    [InlineData(@"..\a.txt", "ordinary files")]
    [InlineData(@"C:\", "whole drive")]
    public void OnlyOrdinaryFilesAreAccepted(string path, string reason) => Assert.Contains(reason, Refused(() => _guard.Check(path)));

    [Fact]
    public void OtherComputersAreRefusedBeforeTheyAreContacted()
    {
        Directory.CreateSymbolicLink(At("far"), @"\\orbit-test.invalid\share");
        try
        {
            Assert.Contains("another computer", Refused(() => _guard.Check(At(@"far\a.txt"))));
            Assert.Contains("another computer", Refused(() => _guard.Output(At("far"))));
        }
        finally { Directory.Delete(At("far")); }
        var unsure = new FileGuard(_ => (PathState.Unknown, ""));
        Assert.Contains("couldn’t check", Refused(() => unsure.Check(At("a.txt"))));
    }

    [Fact]
    public async Task AFileSwappedAfterTheCheckIsRefused()
    {
        var file = _folder.File(@"Trip\a.txt", "a");
        var guard = new FileGuard(null, _ => At(@"private\a.txt"));
        Assert.Contains("changed while", await Problem(() => new ZipBuilder(guard).CreateAsync([At("Trip")], null, null, default)));
        NothingNew("Trip");
        using var free = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); // Nothing kept it open.
    }

    [Fact]
    public void OnlineOnlyFilesAreRecognised()
    {
        Assert.True(FileGuard.IsOnline((FileAttributes)0x400000, false));
        Assert.True(FileGuard.IsOnline(FileAttributes.Offline, false));
        Assert.True(FileGuard.IsOnline((FileAttributes)0x40000, true));
        Assert.False(FileGuard.IsOnline((FileAttributes)0x400000 | FileAttributes.Directory, true)); // Holds online files, but can be listed.
        Assert.False(FileGuard.IsOnline(FileAttributes.Archive | FileAttributes.ReadOnly, false));
    }

    [Theory]
    [InlineData(@"C:\a", @"C:\a", true)]
    [InlineData(@"c:\A\b", @"C:\a", true)]
    [InlineData(@"C:\ab", @"C:\a", false)]
    [InlineData(@"C:\", @"C:\a", false)]
    [InlineData(@"C:\a", @"C:\", true)]
    public void WithinMeansWholeNames(string path, string folder, bool expected) => Assert.Equal(expected, FileGuard.IsWithin(path, folder));

    [Theory]
    [InlineData("photo", "photo")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.backup", "_nul.backup")]
    [InlineData("com¹", "_com¹")]
    [InlineData("name. . ", "name")]
    [InlineData("...", "Untitled")]
    [InlineData("console", "console")]
    public void SavedNamesAreOrdinary(string name, string expected) => Assert.Equal(expected, NewFile.Stem(name));

    [Fact]
    public void LongNamesKeepWholeCharacters()
    {
        Assert.Equal(200, NewFile.Stem(new string('a', 260)).Length);
        Assert.Equal(new string('a', 199), NewFile.Stem(new string('a', 199) + "😀"));
    }

    [Fact]
    public async Task AFailedSaveLeavesNothing()
    {
        Assert.Equal("There isn’t enough free space to save it.", await Problem(() =>
            NewFile.SaveAsync(_folder.Path, "a", ".x", f => { f.WriteByte(1); throw new IOException("", unchecked((int)0x80070070)); }, default)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => NewFile.SaveAsync(_folder.Path, "a", ".x", _ => throw new InvalidOperationException(), default));
        NothingNew();
        var file = _folder.File("file", "");
        Assert.Contains("isn’t there", Refused(() => _guard.Output(file)));
    }

    [Fact]
    public void ZipDatesStayInRange()
    {
        Assert.Equal(1980, ZipBuilder.ZipTime(new DateTime(1601, 1, 1)).Year);
        Assert.Equal(2107, ZipBuilder.ZipTime(new DateTime(3000, 1, 1)).Year);
    }

    [Theory]
    [InlineData("89504E470D0A1A0A", ImageKind.Png)]
    [InlineData("FFD8FFE0", ImageKind.Jpeg)]
    [InlineData("474946383961", ImageKind.Gif)]
    [InlineData("424D0000", ImageKind.Bmp)]
    [InlineData("49492A00", ImageKind.Tiff)]
    [InlineData("4D4D002A", ImageKind.Tiff)]
    [InlineData("524946460000000057454250", ImageKind.WebP)]
    [InlineData("524946460000000057415645", ImageKind.Unknown)] // A sound file.
    [InlineData("000000186674797068656963", ImageKind.Heif)]
    [InlineData("00000018667479706D703432", ImageKind.Unknown)] // A video.
    [InlineData("4D5A9000", ImageKind.Unknown)]
    [InlineData("FFD8", ImageKind.Unknown)]
    [InlineData("", ImageKind.Unknown)]
    public void FormatComesFromTheContents(string hex, ImageKind expected) => Assert.Equal(expected, ImageFiles.Detect(Convert.FromHexString(hex)));

    [Fact]
    public void ImageSizesAreLimited()
    {
        Assert.Null(ImageFiles.CheckSize("a", 12_000, 10_000));
        Assert.Contains("megapixels", ImageFiles.CheckSize("a", 12_001, 10_000));
        Assert.NotNull(ImageFiles.CheckSize("a", uint.MaxValue, uint.MaxValue));
        Assert.Contains("no picture", ImageFiles.CheckSize("a", 0, 5));
        Assert.Equal((8192u, 4096u), ImageFiles.Fit(10_000, 5_000));
        Assert.Equal((1u, 8192u), ImageFiles.Fit(1, 100_000));
        Assert.Equal((640u, 480u), ImageFiles.Fit(640, 480));
    }

    [Fact]
    public void ClearPixelsBecomeWhite()
    {
        byte[] pixels = [0, 0, 0, 0, 10, 20, 30, 255, 64, 0, 0, 128];
        ImageFiles.OntoWhite(pixels);
        Assert.Equal<byte>([255, 255, 255, 255, 10, 20, 30, 255, 191, 127, 127, 255], pixels);
    }

    [Fact]
    public void PdfPointsToEveryObject()
    {
        using var output = new MemoryStream();
        ImageFiles.WritePdf(output, [1, 2, 3], 40, 30);
        var text = Encoding.Latin1.GetString(output.ToArray());
        var table = int.Parse(text[(text.IndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0]);
        Assert.StartsWith("xref\n0 6\n", text[table..]);
        var lines = text[table..].Split('\n');
        for (var i = 1; i <= 5; i++) Assert.StartsWith($"{i} 0 obj", text[int.Parse(lines[2 + i][..10])..]);
        Assert.DoesNotContain("/Info", text);
    }
}
