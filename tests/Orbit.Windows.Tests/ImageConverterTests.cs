using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orbit.Core.Files;
using Orbit.Core.Tests;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Tests;

/// <summary>Converts real files made here, read back with WPF's separate imaging code.</summary>
public sealed class ImageConverterTests : IDisposable
{
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    private string At(string name) => Path.Combine(_folder.Path, name);
    private static async Task<string> Problem(string path, SaveFormat to = SaveFormat.Jpeg, TimeSpan? limit = null) =>
        (await Assert.ThrowsAsync<FileProblem>(() => ImageConverter.ConvertAsync(path, to, null, default, limit))).Message;

    private string Save(string name, BitmapEncoder encoder, BitmapSource image, BitmapMetadata? metadata = null, int frames = 1)
    {
        for (var i = 0; i < frames; i++) encoder.Frames.Add(BitmapFrame.Create(image, null, metadata, null));
        using var file = File.Create(At(name));
        encoder.Save(file);
        return At(name);
    }

    /// <summary>The left half is red and the right half blue, at the given opacity.</summary>
    private static BitmapSource Picture(int width = 40, int height = 20, byte alpha = 255)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            pixels[i * 4 + (i % width < width / 2 ? 2 : 0)] = 255;
            pixels[i * 4 + 3] = alpha;
        }
        return BitmapSource.Create(width, height, 96, 96, alpha == 255 ? PixelFormats.Bgr32 : PixelFormats.Bgra32, null, pixels, width * 4);
    }

    private static BitmapFrame Read(string path)
    {
        using var file = File.OpenRead(path);
        return BitmapDecoder.Create(file, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
    }

    private static Color Pixel(BitmapSource image, double x, double y)
    {
        var pixel = new byte[4];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0)
            .CopyPixels(new Int32Rect((int)(x * image.PixelWidth), (int)(y * image.PixelHeight), 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    private static void Near(Color expected, Color actual) => Assert.True(
        Math.Abs(expected.R - actual.R) < 12 && Math.Abs(expected.G - actual.G) < 12 && Math.Abs(expected.B - actual.B) < 12 && Math.Abs(expected.A - actual.A) < 4,
        $"Expected {expected}, got {actual}");

    [Theory]
    [InlineData(SaveFormat.Jpeg)]
    [InlineData(SaveFormat.Png)]
    [InlineData(SaveFormat.Tiff)]
    public async Task EveryFormatConvertsAndKeepsThePicture(SaveFormat to)
    {
        var picture = Picture();
        string[] sources =
        [
            Save("j.jpg", new JpegBitmapEncoder { QualityLevel = 100 }, picture), Save("p.png", new PngBitmapEncoder(), picture),
            Save("g.gif", new GifBitmapEncoder(), picture), Save("b.bmp", new BmpBitmapEncoder(), picture), Save("t.tif", new TiffBitmapEncoder(), picture),
        ];
        foreach (var source in sources)
        {
            var before = File.ReadAllBytes(source);
            var result = await ImageConverter.ConvertAsync(source, to, null, default);
            var image = Read(result.Path);
            Assert.Equal((40, 20), (image.PixelWidth, image.PixelHeight));
            Near(Colors.Red, Pixel(image, 0.2, 0.5));
            Near(Colors.Blue, Pixel(image, 0.8, 0.5));
            Assert.Equal(before, File.ReadAllBytes(source));
            Assert.False(result.Shrunk || result.FirstOnly);
        }
        Assert.Empty(Directory.GetFiles(_folder.Path, "*.tmp"));
    }

    [Fact]
    public async Task NamesAreNewAndResultsCanGoElsewhere()
    {
        var source = Save("a.jpg", new JpegBitmapEncoder(), Picture());
        Assert.Equal(At("a (2).jpg"), (await ImageConverter.ConvertAsync(source, SaveFormat.Jpeg, null, default)).Path);
        Directory.CreateDirectory(At("out"));
        Assert.Equal(At(@"out\a.png"), (await ImageConverter.ConvertAsync(source, SaveFormat.Png, At("out"), default)).Path);
    }

    private static BitmapMetadata Private(ushort turned)
    {
        var details = new BitmapMetadata("jpg");
        details.SetQuery("/app1/ifd/{ushort=271}", "SecretCamera");
        details.SetQuery("/app1/ifd/{ushort=315}", "SecretAuthor");
        details.SetQuery("/app1/ifd/gps/{ushort=29}", "SecretPlace");
        details.SetQuery("/app1/ifd/{ushort=274}", turned);
        return details;
    }

    [Theory]
    [InlineData(SaveFormat.Jpeg)]
    [InlineData(SaveFormat.Png)]
    [InlineData(SaveFormat.Tiff)]
    [InlineData(SaveFormat.Pdf)]
    public async Task CameraAndLocationDetailsAreLeftOut(SaveFormat to)
    {
        var source = Save("a.jpg", new JpegBitmapEncoder(), Picture(), Private(turned: 6));
        var before = Encoding.Latin1.GetString(File.ReadAllBytes(source));
        foreach (var secret in new[] { "SecretCamera", "SecretAuthor", "SecretPlace" }) Assert.Contains(secret, before);
        var result = await ImageConverter.ConvertAsync(source, to, null, default);
        var saved = File.ReadAllBytes(result.Path);
        Assert.DoesNotContain("Secret", Encoding.Latin1.GetString(saved));
        Assert.DoesNotContain("Secret", Encoding.Unicode.GetString(saved));
        if (to == SaveFormat.Pdf) return;
        // The camera was on its side. The copy is upright in its pixels, not by a tag.
        var image = Read(result.Path);
        Assert.Equal((20, 40), (image.PixelWidth, image.PixelHeight));
        Near(Colors.Red, Pixel(image, 0.5, 0.2));
        Near(Colors.Blue, Pixel(image, 0.5, 0.8));
    }

    [Fact]
    public async Task SeeThroughImagesGoOnWhiteOnlyWhenTheyMust()
    {
        var source = Save("a.png", new PngBitmapEncoder(), Picture(alpha: 128));
        Near(Color.FromRgb(255, 127, 127), Pixel(Read((await ImageConverter.ConvertAsync(source, SaveFormat.Jpeg, null, default)).Path), 0.2, 0.5));
        Near(Color.FromArgb(128, 255, 0, 0), Pixel(Read((await ImageConverter.ConvertAsync(source, SaveFormat.Png, null, default)).Path), 0.2, 0.5));
        Near(Color.FromArgb(128, 255, 0, 0), Pixel(Read((await ImageConverter.ConvertAsync(source, SaveFormat.Tiff, null, default)).Path), 0.2, 0.5));
    }

    [Fact]
    public async Task LargeImagesAreMadeSmallerAndExtraPagesAreMentioned()
    {
        var wide = await ImageConverter.ConvertAsync(Save("wide.jpg", new JpegBitmapEncoder(), Picture(10_000, 100), Private(turned: 8)), SaveFormat.Png, null, default);
        Assert.True(wide.Shrunk);
        var image = Read(wide.Path);
        Assert.Equal((82, 8192), (image.PixelWidth, image.PixelHeight));
        Near(Colors.Blue, Pixel(image, 0.5, 0.2));
        Assert.True((await ImageConverter.ConvertAsync(Save("pages.tif", new TiffBitmapEncoder(), Picture(), frames: 3), SaveFormat.Png, null, default)).FirstOnly);
    }

    [Fact]
    public async Task PdfOpensInWindowsOwnReader()
    {
        var result = await ImageConverter.ConvertAsync(Save("a.png", new PngBitmapEncoder(), Picture(400, 200)), SaveFormat.Pdf, null, default);
        var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(result.Path);
        var pdf = await global::Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
        Assert.Equal(1u, pdf.PageCount);
        using var page = pdf.GetPage(0);
        Assert.Equal(2, page.Size.Width / page.Size.Height, 2);
        using var drawn = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(drawn);
        var image = BitmapFrame.Create(drawn.AsStream(), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Near(Colors.Red, Pixel(image, 0.2, 0.5));
        Near(Colors.Blue, Pixel(image, 0.8, 0.5));
    }

    /// <summary>Not every PC has the HEVC codec, so this checks the round trip only where one is installed.</summary>
    [Fact]
    public async Task HeicWorksOrSaysWhatIsMissing()
    {
        var source = Save("a.png", new PngBitmapEncoder(), Picture(400, 200));
        ConvertedImage heic;
        try { heic = await ImageConverter.ConvertAsync(source, SaveFormat.Heic, null, default); }
        catch (FileProblem e)
        {
            Assert.Contains("HEVC Video Extensions", e.Message);
            Assert.Equal(["a.png"], Directory.GetFiles(_folder.Path).Select(Path.GetFileName));
            return;
        }
        var back = Read((await ImageConverter.ConvertAsync(heic.Path, SaveFormat.Png, null, default)).Path);
        Assert.Equal((400, 200), (back.PixelWidth, back.PixelHeight));
        Assert.True(Pixel(back, 0.2, 0.5) is { R: > 230, B: < 40 } && Pixel(back, 0.8, 0.5) is { B: > 230, R: < 40 });
    }

    private static byte[] Png(uint width, uint height, byte[] data)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // Eight bits of grey.
        Chunk("IHDR", header);
        Chunk("IDAT", data);
        Chunk("IEND", []);
        return output.ToArray();

        void Chunk(string type, byte[] body)
        {
            byte[] bytes = [.. Encoding.ASCII.GetBytes(type), .. body];
            var number = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, body.Length);
            output.Write(number);
            output.Write(bytes);
            var crc = 0xFFFFFFFFu;
            foreach (var b in bytes)
            {
                crc ^= b;
                for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
            }
            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            output.Write(number);
        }
    }

    private static byte[] Deflated(int zeros)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize)) zlib.Write(new byte[zeros]);
        return output.ToArray();
    }

    [Fact]
    public async Task HostileImagesAreRefusedAndLeaveNothing()
    {
        var jpeg = File.ReadAllBytes(Save("good.jpg", new JpegBitmapEncoder(), Picture(400, 200)));
        var bad = new Dictionary<string, byte[]>
        {
            ["empty.png"] = [],
            ["text.png"] = Encoding.UTF8.GetBytes("<svg onload='x'/>"),
            ["program.jpg"] = [0x4D, 0x5A, 0x90, 0],
            ["head.jpg"] = jpeg[..4],
            ["head.heic"] = [0, 0, 0, 24, .. "ftypheic"u8, 0, 0, 0, 0, 0, 0, 0, 0],
            ["head.webp"] = [.. "RIFF"u8, 0xFF, 0xFF, 0xFF, 0xFF, .. "WEBPVP8 "u8, 0xFF, 0xFF, 0xFF, 0xFF],
            ["head.tif"] = [.. "II*\0"u8, 0xFF, 0xFF, 0xFF, 0xFF],
            ["head.bmp"] = [.. "BM"u8, .. new byte[60]],
            ["none.png"] = Png(0, 0, []),
        };
        foreach (var (name, bytes) in bad) File.WriteAllBytes(At(name), bytes);
        File.WriteAllBytes(At("huge.png"), Png(200_000, 200_000, Deflated(1000)));
        File.WriteAllBytes(At("max.png"), Png(int.MaxValue, int.MaxValue, Deflated(1000)));
        var before = Directory.GetFiles(_folder.Path).Length;

        foreach (var name in bad.Keys)
        {
            var message = await Problem(At(name));
            Assert.True(message.Contains("damaged") || message.Contains("codec") || message.Contains("no picture"), $"{name}: {message}");
        }
        Assert.Contains("megapixels", await Problem(At("huge.png")));
        await Problem(At("max.png"));
        Assert.Equal(before, Directory.GetFiles(_folder.Path).Length);
        foreach (var file in Directory.GetFiles(_folder.Path)) File.Delete(file); // Nothing was left open.
    }

    [Fact]
    public async Task DamagedImagesNeverCrash()
    {
        var picture = Picture(120, 80);
        var random = new Random(7);
        foreach (var source in new[]
        {
            Save("a.jpg", new JpegBitmapEncoder(), picture), Save("a.png", new PngBitmapEncoder(), picture), Save("a.gif", new GifBitmapEncoder(), picture),
            Save("a.bmp", new BmpBitmapEncoder(), picture), Save("a.tif", new TiffBitmapEncoder(), picture),
        })
        {
            var good = File.ReadAllBytes(source);
            for (var round = 0; round < 40; round++)
            {
                var bytes = (byte[])good.Clone();
                for (var i = 0; i < 6; i++) bytes[random.Next(8, bytes.Length)] = (byte)random.Next(256);
                if (round % 4 == 0) bytes = bytes[..random.Next(8, bytes.Length)];
                var test = At("test" + Path.GetExtension(source));
                File.WriteAllBytes(test, bytes);
                try { File.Delete((await ImageConverter.ConvertAsync(test, SaveFormat.Png, null, default)).Path); }
                catch (FileProblem) { }
            }
        }
        Assert.Empty(Directory.GetFiles(_folder.Path, "*.tmp"));
    }

    [Fact]
    public async Task ConversionCanBeStoppedAndHasATimeLimit()
    {
        var source = Save("a.bmp", new BmpBitmapEncoder(), Picture(3000, 3000));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageConverter.ConvertAsync(source, SaveFormat.Png, null, new CancellationToken(true)));
        Assert.Contains("too long", await Problem(source, SaveFormat.Png, TimeSpan.Zero));
        // Wherever a stop lands, there is either a finished copy or nothing.
        for (var wait = 0; wait < 200; wait += 20)
        {
            using var stop = new CancellationTokenSource(wait);
            try { File.Delete((await ImageConverter.ConvertAsync(source, SaveFormat.Png, null, stop.Token)).Path); }
            catch (OperationCanceledException) { }
            Assert.Equal(["a.bmp"], Directory.GetFiles(_folder.Path).Select(Path.GetFileName));
        }
    }

    [Fact]
    public async Task LockedMissingAndLinkedFilesSayWhatIsWrong()
    {
        var source = Save("a.png", new PngBitmapEncoder(), Picture());
        using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Contains("open in another app", await Problem(source));
        Assert.Contains("Couldn’t find", await Problem(At("gone.png")));
        Assert.Contains("is a folder", await Problem(_folder.Path));
        File.CreateSymbolicLink(At("link.png"), source);
        Assert.Contains("is a link", await Problem(At("link.png")));
    }

    [Fact]
    public async Task TheRealPathCheckAcceptsOrdinaryFolders()
    {
        _folder.File(@"Trip\in\a.txt", "a");
        Directory.CreateSymbolicLink(At("way in"), At("Trip"));
        var zip = await new ZipBuilder(ImageConverter.Guard).CreateAsync([At("Trip"), At(@"way in\in\a.txt")], _folder.Path, null, default);
        Assert.Equal(2, zip.Files);
        using var file = File.OpenRead(At(@"way in\in\a.txt"));
        Assert.EndsWith(@"\Trip\in\a.txt", LaunchCheck.RealPath(file.SafeFileHandle));
    }
}
