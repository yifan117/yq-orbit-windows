using System.Globalization;
using System.Text;

namespace Orbit.Core.Files;

/// <summary>What an image file really holds, whatever its name says.</summary>
public enum ImageKind { Unknown, Jpeg, Png, Gif, Bmp, Tiff, WebP, Heif }

/// <summary>The formats Orbit can save.</summary>
public enum SaveFormat { Jpeg, Png, Tiff, Heic, Pdf }

/// <param name="Complete">The file reaches its proper end, so it wasn't cut short.</param>
/// <param name="TooMany">It has so many frames or parts that a decoder could run out of memory listing them.</param>
public readonly record struct ImageLayout(bool Complete, bool TooMany);

/// <summary>Rules for converting images that don't need Windows.</summary>
public static class ImageFiles
{
    /// <summary>Longest side of a saved image, as on the Mac.</summary>
    public const int MaxSide = 8192;
    /// <summary>Decoding holds the whole picture in memory at four bytes a pixel.</summary>
    public const ulong MaxPixels = 120_000_000;
    public const long MaxBytes = 512L * 1024 * 1024;
    public const int HeadLength = 32;
    /// <summary>Windows' decoders use about a kilobyte for each frame, however small it is in the file.</summary>
    public const int MaxParts = 30_000;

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

    /// <summary>
    /// Walks a file's outline without decoding it. Windows' decoders fill in what's missing from a cut-off JPEG, PNG or
    /// GIF without saying so. They refuse the other formats, which count as complete here.
    /// </summary>
    public static ImageLayout Inspect(Stream file, ImageKind kind, CancellationToken cancel, int maxParts = MaxParts)
    {
        var outline = new Outline(file, maxParts, cancel);
        try
        {
            return new(kind switch
            {
                ImageKind.Jpeg => outline.Jpeg(), ImageKind.Png => outline.Png(), ImageKind.Gif => outline.Gif(),
                ImageKind.WebP => outline.WebP(), ImageKind.Tiff => outline.Tiff(), _ => true,
            }, false);
        }
        catch (EndOfStreamException) { return new(kind == ImageKind.Tiff, false); }
        catch (OverflowException) { return new(false, true); }
    }

    private sealed class Outline(Stream file, int maxParts, CancellationToken cancel)
    {
        private readonly byte[] _block = new byte[64 * 1024];
        private int _at, _length, _parts;

        /// <summary>A JPEG ends with its own mark after the picture data. Thumbnails have one too, inside a part that's skipped.</summary>
        public bool Jpeg()
        {
            Skip(2);
            for (var picture = false; ;)
            {
                if (Next() != 0xFF) continue;
                int mark;
                do mark = Next(); while (mark == 0xFF);
                if (mark is 0 or 1 or (>= 0xD0 and <= 0xD8)) continue; // Picture data, or a mark with nothing after it.
                if (mark == 0xD9) return picture;
                Part();
                picture |= mark == 0xDA;
                Skip(Math.Max(0, Big(2) - 2));
            }
        }

        public bool Png()
        {
            Skip(8);
            while (true)
            {
                var (length, type) = (Big(4), Big(4));
                if (type == 0x49454E44) return true; // IEND
                if (type != 0x49444154) Part(); // IDAT is the picture itself, often in many pieces.
                Skip(length + 4);
            }
        }

        public bool Gif()
        {
            Skip(10);
            Colours(Next(), 2);
            for (var picture = false; ;)
            {
                switch (Next())
                {
                    case 0x3B: return picture;
                    case 0x21:
                        Part();
                        Skip(1);
                        break;
                    case 0x2C:
                        Part();
                        picture = true;
                        Skip(8);
                        Colours(Next(), 0);
                        Skip(1);
                        break;
                    case 0: continue; // Stray padding.
                    default: return false;
                }
                while (Next() is > 0 and var size) Skip(size);
            }

            void Colours(int flags, int then)
            {
                if ((flags & 0x80) != 0) then += 3 << (flags & 7) + 1;
                Skip(then);
            }
        }

        public bool WebP()
        {
            Skip(4);
            var end = 8 + Little(4);
            if (end > file.Length) return false;
            Skip(4);
            for (var at = 12L; at + 8 <= end;)
            {
                Part();
                Skip(4);
                var length = Little(4);
                Skip(length += length & 1);
                at += 8 + length;
            }
            return true;
        }

        public bool Tiff()
        {
            var little = Next() == 'I';
            Skip(3);
            while (Read(4) is > 0 and var page)
            {
                Part(); // Pages that lead back to each other run out here.
                Go(page);
                Skip(12 * Read(2));
            }
            return true;
            long Read(int bytes) => little ? Little(bytes) : Big(bytes);
        }

        private void Part()
        {
            if (++_parts > maxParts) throw new OverflowException();
        }

        private int Next()
        {
            if (_at == _length)
            {
                cancel.ThrowIfCancellationRequested();
                _length = file.Read(_block);
                _at = 0;
                if (_length == 0) throw new EndOfStreamException();
            }
            return _block[_at++];
        }

        private long Big(int bytes)
        {
            var value = 0L;
            while (bytes-- > 0) value = value << 8 | (uint)Next();
            return value;
        }

        private long Little(int bytes)
        {
            var value = 0L;
            for (var i = 0; i < bytes; i++) value |= (long)Next() << 8 * i;
            return value;
        }

        private void Skip(long bytes)
        {
            if (bytes <= _length - _at) _at += (int)bytes;
            else Go(file.Position - (_length - _at) + bytes);
        }

        private void Go(long position)
        {
            cancel.ThrowIfCancellationRequested();
            if (position > file.Length) throw new EndOfStreamException();
            file.Position = position;
            _at = _length = 0;
        }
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

    /// <summary>Whether every BGRA pixel is solid. Windows says some see-through GIFs and PNGs are solid when they aren't.</summary>
    public static bool IsSolid(ReadOnlySpan<byte> pixels)
    {
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 255) return false;
        return true;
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
