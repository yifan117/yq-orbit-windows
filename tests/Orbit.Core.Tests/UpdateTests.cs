using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orbit.Core.Updates;

namespace Orbit.Core.Tests;

public class UpdateTests
{
    private static SemVersion V(string text) => SemVersion.TryParse(text, out var v) ? v : throw new ArgumentException(text);
    private static readonly Version Windows10 = new(10, 0, 19045);

    [Fact]
    public void VersionsSortBySemVer()
    {
        // The order given in the SemVer 2.0 specification, plus Orbit's own pattern and numbers too big for an int.
        string[] ordered =
        [
            "0.1.0-beta.1", "0.1.0-beta.2", "0.1.0-beta.10", "0.1.0-beta.10.1", "0.1.0", "0.1.1-beta.1", "0.2.0", "0.10.0",
            "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0",
            "1.0.99999999999999999999", "2.0.0",
        ];
        for (var i = 0; i < ordered.Length; i++)
            for (var j = 0; j < ordered.Length; j++)
                Assert.Equal(i.CompareTo(j), V(ordered[i]).CompareTo(V(ordered[j])));
        Assert.Equal(V("1.0.0+build.1"), V("1.0.0"));
    }

    [Theory]
    [InlineData(null), InlineData(""), InlineData("1"), InlineData("1.0"), InlineData("1.0.0.0"), InlineData("v1.0.0"), InlineData("01.0.0")]
    [InlineData("1.0.0-"), InlineData("1.0.0-01"), InlineData("1.0.0-a..b"), InlineData("1.0.0+"), InlineData(" 1.0.0"), InlineData("1.0.0\n")]
    [InlineData("1.0.0-é"), InlineData("1.0.0-../../x"), InlineData("１.0.0"), InlineData("-1.0.0")]
    public void OddVersionsAreRefused(string? text) => Assert.False(SemVersion.TryParse(text, out _));

    [Fact]
    public void VeryLongVersionsAreRefused() => Assert.False(SemVersion.TryParse("1.0.0-" + new string('a', 100), out _));

    private static string Release(string tag, bool prerelease = false, bool draft = false) =>
        JsonSerializer.Serialize(new { tag_name = tag, prerelease, draft, body = "Notes for " + tag });

    private static AvailableUpdate? Newest(string current, params string[] releases) =>
        ReleaseFeed.Newest(Encoding.UTF8.GetBytes($"[{string.Join(',', releases)}]"), V(current));

    [Fact]
    public void BetaUsersAreOfferedBetasAndOthersAreNot()
    {
        string[] releases = [Release("v0.1.0-beta.9", true), Release("v0.1.0-beta.10", true), Release("v0.1.0-beta.2", true)];
        Assert.Equal("0.1.0-beta.10", Newest("0.1.0-beta.1", releases)?.Version.ToString());
        Assert.Null(Newest("0.1.0-beta.10", releases));
        Assert.Equal("0.1.0", Newest("0.1.0-beta.10", [.. releases, Release("v0.1.0")])?.Version.ToString());
        // Either GitHub's flag or the version marks a prerelease.
        Assert.Equal("0.2.0", Newest("0.1.0", Release("v0.2.0"), Release("v0.3.0", true), Release("v0.3.0-beta.1"))?.Version.ToString());
    }

    [Fact]
    public void DraftsAndOddReleasesAreIgnored()
    {
        Assert.Null(Newest("0.1.0-beta.1", Release("v0.2.0", draft: true), Release("0.2.0"), Release("v0.2"), Release("v0.2.0+x"),
            "null", "5", "{}", """{"tag_name":7,"draft":false,"prerelease":false}""", """{"tag_name":"v9.0.0"}"""));
        Assert.Equal("", Newest("0.1.0", """{"tag_name":"v0.2.0","draft":false,"prerelease":false,"body":null,"assets":"x"}""")!.Notes);
    }

    [Theory]
    [InlineData("{}"), InlineData(""), InlineData("[{]"), InlineData("<html>"), InlineData("""[{"tag_name":"\ud800","draft":false,"prerelease":false}]""")]
    public void BadRepliesAreReportedNotTrusted(string json) =>
        Assert.ThrowsAny<JsonException>(() => ReleaseFeed.Newest(Encoding.UTF8.GetBytes(json), V("0.1.0")));

    [Fact]
    public void ThePageAddressComesFromTheVersionOnly() =>
        Assert.Equal("https://github.com/yifan117/yq-orbit-windows/releases/tag/v0.2.0",
            Newest("0.1.0", """{"tag_name":"v0.2.0","draft":false,"prerelease":false,"html_url":"https://example.com/evil"}""")!.PageUrl);

    [Fact]
    public void NotesBecomePlainText()
    {
        Assert.Equal("Beta 2\n\nFaster music\n\n• See the page\n• Uses code",
            ReleaseNotes.PlainText("# Beta 2\r\n\r\n\r\n**Faster** music\n\n- See [the page](https://example.com/x)\n* Uses `code`\n"));
        Assert.Equal("ab\nc d", ReleaseNotes.PlainText("a\u202E\u200B\0b\nc\td"));
        Assert.Equal("", ReleaseNotes.PlainText(null));
        var huge = ReleaseNotes.PlainText(string.Concat(Enumerable.Repeat("[😀", 200_000)));
        Assert.InRange(huge.Length, 1, ReleaseNotes.MaxLength);
        Assert.EndsWith("…", huge);
        Assert.Equal(huge, new UTF8Encoding(false, true).GetString(new UTF8Encoding(false, true).GetBytes(huge)));
    }

    [Theory]
    [InlineData("https://github.com/x", true)]
    [InlineData("http://github.com/x", false)]
    [InlineData("https://github.com:444/x", false)]
    [InlineData("https://user@github.com/x", false)]
    [InlineData("https://github.com.example.com/x", false)]
    [InlineData("https://gíthub.com/x", false)]
    [InlineData("https://127.0.0.1/x", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    public void OnlyExpectedAddressesAreUsed(string uri, bool allowed) => Assert.Equal(allowed, UpdateSource.IsAllowed(new Uri(uri), ["github.com"]));

    private static (ECDsa Key, string Public) NewKey(ECCurve? curve = null)
    {
        var key = ECDsa.Create(curve ?? ECCurve.NamedCurves.nistP256);
        return (key, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    private static UpdateManifest Manifest(string version = "0.2.0") => UpdateManifest.For(V(version), 10, new string('a', 64), "10.0.19041");

    [Fact]
    public void ManifestsNeedOneOfTheBuiltInKeys()
    {
        var (key, pub) = NewKey();
        var (other, otherPub) = NewKey();
        var bytes = Manifest().ToBytes();
        Assert.Equal(Manifest(), UpdateManifest.Verify(bytes, UpdateManifest.Sign(bytes, key), [otherPub, pub]));
        var signature = UpdateManifest.Sign(bytes, key);
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(bytes, signature, [otherPub]));
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(bytes, signature, []));
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(bytes, signature, ["", "AAAA", "not base64"]));
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify([.. bytes, (byte)' '], signature, [pub]));
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(bytes, [], [pub]));
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(bytes, new byte[5000], [pub]));
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(bytes, Encoding.ASCII.GetBytes(Convert.ToBase64String(new byte[64])), [pub]));
        // A signature over the bare file, made for some other purpose, doesn't count.
        var bare = Encoding.ASCII.GetBytes(Convert.ToBase64String(key.SignData(bytes, HashAlgorithmName.SHA256)));
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(bytes, bare, [pub]));
    }

    [Fact]
    public void OtherCurvesAreNotKeys()
    {
        Assert.Null(UpdateManifest.ReadKey(NewKey(ECCurve.NamedCurves.nistP384).Public));
        Assert.NotNull(UpdateManifest.ReadKey(NewKey().Public));
        Assert.All(UpdateKeys.Production, key => Assert.NotNull(UpdateManifest.ReadKey(key)));
    }

    [Fact]
    public void SignedManifestsMustStillMakeSense()
    {
        var (key, pub) = NewKey();
        void Refused(byte[] bytes) => Assert.Throws<UpdateException>(() => UpdateManifest.Verify(bytes, UpdateManifest.Sign(bytes, key), [pub]));
        Refused((Manifest() with { Format = 2 }).ToBytes());
        Refused((Manifest() with { Product = "orbit-mac" }).ToBytes());
        Refused((Manifest() with { File = @"..\evil.exe" }).ToBytes());
        Refused((Manifest() with { Size = 0 }).ToBytes());
        Refused((Manifest() with { Size = UpdateManifest.MaxInstallerBytes + 1 }).ToBytes());
        Refused((Manifest() with { Sha256 = "abc" }).ToBytes());
        Refused((Manifest() with { Sha256 = null! }).ToBytes());
        Refused((Manifest() with { MinimumWindows = "10" }).ToBytes());
        Refused((Manifest() with { MinimumWindows = "10.0.99999999999" }).ToBytes());
        Refused(Encoding.UTF8.GetBytes("null"));
        Refused(Encoding.UTF8.GetBytes("""{"format":1,"extra":true}"""));
    }

    [Fact]
    public void DowngradesReplaysAndOldWindowsAreRefused()
    {
        var manifest = Manifest("0.2.0");
        Assert.Equal(V("0.2.0"), manifest.CheckAllowed(V("0.2.0"), V("0.1.0"), V("0.2.0"), Windows10));
        void Refused(string offered, string current, string? seen = null, Version? windows = null) =>
            Assert.Throws<UpdateException>(() => manifest.CheckAllowed(V(offered), V(current), seen is null ? null : V(seen), windows ?? Windows10));
        Refused("0.3.0", "0.1.0"); // An old manifest attached to a newer release.
        Refused("0.2.0", "0.2.0");
        Refused("0.2.0", "0.3.0-beta.1");
        Refused("0.2.0", "0.1.0", seen: "0.2.1");
        Refused("0.2.0", "0.1.0", windows: new Version(10, 0, 18363));
        Assert.Throws<UpdateException>(() => (manifest with { Version = "0.2.0+x" }).CheckAllowed(V("0.2.0"), V("0.1.0"), null, Windows10));
    }
}
