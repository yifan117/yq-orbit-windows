using System.Globalization;
using System.Text;

namespace Orbit.Core.Files;

/// <summary>What an image file really holds, whatever its name says.</summary>
public enum ImageKind { Unknown, Jpeg, Png, Gif, Bmp, Tiff, WebP, Heif }

/// <summary>The formats Orbit can save.</summary>
public enum SaveFormat { Jpeg, Png, Tiff, Heic, Pdf }

/// <summary>Rules for converting images that don't need Windows.</summary>
public static class ImageFiles
{
    /// <summary>Longest side of a saved image, as on the Mac.</summary>
    public const int MaxSide = 8192;
    /// <summary>Decoding holds the whole picture in memory at four bytes a pixel.</summary>
    public const ulong MaxPixels = 120_000_000;
    public const long MaxBytes = 512L * 1024 * 1024;
    public const int HeadLength = 32;

    private static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".heif", ".avif" };

    /// <summary>Whether a file is worth offering to convert, by name alone.</summary>
    public static bool LooksLikeImage(string path) => Types.Contains(Path.GetExtension(path));

    public static string Extension(SaveFormat format) => format switch
    {
        SaveFormat.Jpeg => ".jpg", SaveFormat.Png => ".png", SaveFormat.Tiff => ".tiff", SaveFormat.Heic => ".heic", _ => ".pdf",
    };

    /// <summary>Reads the format from the file's first bytes, so a renamed file can't reach an unexpected decoder.</summary>
    public static ImageKind Detect(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return ImageKind.Jpeg;
        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])) return ImageKind.Png;
        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8)) return ImageKind.Gif;
        if (head.StartsWith("II*\0"u8) || head.StartsWith("MM\0*"u8)) return ImageKind.Tiff;
        if (head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..].StartsWith("WEBP"u8)) return ImageKind.WebP;
        if (head.Length >= 12 && head[4..].StartsWith("ftyp"u8))
        {
            var brand = head.Slice(8, 4);
            foreach (var known in (string[])["heic", "heix", "heim", "heis", "hevc", "hevx", "mif1", "msf1", "avif", "avis"])
                if (brand.SequenceEqual(Encoding.ASCII.GetBytes(known))) return ImageKind.Heif;
        }
        return head.StartsWith("BM"u8) ? ImageKind.Bmp : ImageKind.Unknown;
    }

    /// <returns>Why a picture this size can't be converted, or null.</returns>
    public static string? CheckSize(string name, uint width, uint height) =>
        width == 0 || height == 0 ? $"{name} has no picture in it."
        : (ulong)width * height > MaxPixels ? $"{name} is {(ulong)width * height / 1_000_000:N0} megapixels. Orbit converts up to {MaxPixels / 1_000_000}."
        : null;

    /// <summary>The size to save, no longer than <see cref="MaxSide"/> and never enlarged.</summary>
    public static (uint Width, uint Height) Fit(uint width, uint height)
    {
        var longest = Math.Max(width, height);
        if (longest <= MaxSide) return (width, height);
        return (Shrink(width), Shrink(height));
        uint Shrink(uint side) => Math.Max(1, (uint)Math.Round(side * (double)MaxSide / longest));
    }

    /// <summary>Puts premultiplied BGRA pixels on white, for formats that can't be see-through.</summary>
    public static void OntoWhite(Span<byte> pixels)
    {
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var gap = 255 - pixels[i + 3];
            if (gap == 0) continue;
            pixels[i] = (byte)Math.Min(255, pixels[i] + gap);
            pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] + gap);
            pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] + gap);
            pixels[i + 3] = 255;
        }
    }

    /// <summary>Writes a one-page PDF around a colour JPEG, one point to a pixel as on the Mac. It holds no title, author or date.</summary>
    public static void WritePdf(Stream output, ReadOnlySpan<byte> jpeg, uint width, uint height)
    {
        var offsets = new List<long>();
        var at = 0L;
        var size = string.Create(CultureInfo.InvariantCulture, $"{width} {height}");
        var draw = string.Create(CultureInfo.InvariantCulture, $"q {width} 0 0 {height} 0 0 cm /Im0 Do Q");
        Text("%PDF-1.4\n%âãÏÓ\n");
        Item("<< /Type /Catalog /Pages 2 0 R >>");
        Item("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Item($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {size}] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>");
        Item(string.Create(CultureInfo.InvariantCulture, $"<< /Length {draw.Length} >>\nstream\n{draw}\nendstream"));
        Start();
        Text(string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n"));
        output.Write(jpeg);
        at += jpeg.Length;
        Text("\nendstream\nendobj\n");
        var table = at;
        Text($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Text(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Text(string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n"));

        void Start()
        {
            offsets.Add(at);
            Text(string.Create(CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n"));
        }
        void Item(string body)
        {
            Start();
            Text(body + "\nendobj\n");
        }
        void Text(string text)
        {
            var bytes = Encoding.Latin1.GetBytes(text);
            output.Write(bytes);
            at += bytes.Length;
        }
    }
}
