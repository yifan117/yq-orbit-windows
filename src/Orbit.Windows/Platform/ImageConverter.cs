using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Orbit.Core.Files;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Orbit.Windows.Platform;

/// <param name="Shrunk">The original was larger than Orbit saves.</param>
/// <param name="FirstOnly">The original held more than one page or frame.</param>
/// <param name="Incomplete">The original was cut short, so part of the picture may be missing.</param>
internal sealed record ConvertedImage(string Path, bool Shrunk, bool FirstOnly, bool Incomplete);

/// <summary>
/// Saves a copy of an image in another format with Windows' own codecs. Only the pixels are carried over, turned the
/// right way up and in standard colours, so the copy has no camera, location or author details.
/// </summary>
internal static class ImageConverter
{
    /// <summary>Damaged files can keep a decoder busy for a long time.</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromMinutes(2);
    private const double JpegQuality = 0.92;

    /// <summary>HEIC needs a codec that not every PC has.</summary>
    public static readonly Lazy<bool> CanSaveHeic = new(() =>
    {
        try { return BitmapEncoder.GetEncoderInformationEnumerator().Any(c => c.CodecId == BitmapEncoder.HeifEncoderId); }
        catch (Exception e) when (IsCodecError(e)) { return false; }
    });

    public static FileGuard Guard { get; } = new(p => (LaunchCheck.Follow(p, out var final), final), new SafeCalls());

    /// <param name="folder">Where to save it, or null for beside the original.</param>
    /// <exception cref="FileProblem" />
    public static async Task<ConvertedImage> ConvertAsync(string picked, SaveFormat format, string? folder, CancellationToken cancel, TimeSpan? limit = null)
    {
        var item = Guard.Check(picked);
        if (item.IsFolder) throw new FileProblem($"{item.Name} is a folder.");
        var output = Guard.Output(folder ?? Path.GetDirectoryName(item.Path)!);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(limit ?? TimeLimit);
        try
        {
            await using var file = Guard.Open(item.Real, Path.GetDirectoryName(item.Real)!);
            var (bitmap, shrunk, firstOnly, incomplete) = await DecodeAsync(file, item.Name, format, time.Token).ConfigureAwait(false);
            using (bitmap)
            {
                var saved = await Guard.SaveAsync(output, Path.GetFileNameWithoutExtension(item.Name) + (incomplete ? " (incomplete)" : ""), ImageFiles.Extension(format),
                    target => SaveAsync(target, bitmap, format, time.Token), time.Token).ConfigureAwait(false);
                return new(saved, shrunk, firstOnly, incomplete);
            }
        }
        catch (Exception e) when (time.IsCancellationRequested && e is not FileProblem)
        {
            cancel.ThrowIfCancellationRequested();
            throw new FileProblem($"{item.Name} took too long to convert, so Orbit stopped.", e);
        }
        catch (OutOfMemoryException e) { throw new FileProblem($"There isn’t enough memory to convert {item.Name}.", e); }
    }

    private static async Task<(SoftwareBitmap Bitmap, bool Shrunk, bool FirstOnly, bool Incomplete)> DecodeAsync(FileStream file, string name, SaveFormat format, CancellationToken cancel)
    {
        var problem = $"{name} is damaged, or isn’t an image Windows can read.";
        ImageKind kind;
        ImageLayout layout;
        try
        {
            if (file.Length > ImageFiles.MaxBytes) throw new FileProblem($"{name} is over {ImageFiles.MaxBytes / (1024 * 1024)} MB, which is too big to convert.");
            var head = new byte[ImageFiles.HeadLength];
            kind = ImageFiles.Detect(head.AsSpan(0, file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)));
            file.Position = 0;
            layout = ImageFiles.Inspect(file, kind, cancel);
            if (layout.TooMany) throw new FileProblem($"{name} has over {ImageFiles.MaxParts:N0} frames or parts, which is too many to convert.");
            file.Position = 0;
        }
        catch (IOException e) { throw new FileProblem($"Couldn’t read {name}.", e); }

        // Naming the decoder keeps out any other codec installed on this PC.
        var codec = kind switch
        {
            ImageKind.Jpeg => BitmapDecoder.JpegDecoderId,
            ImageKind.Png => BitmapDecoder.PngDecoderId,
            ImageKind.Gif => BitmapDecoder.GifDecoderId,
            ImageKind.Bmp => BitmapDecoder.BmpDecoderId,
            ImageKind.Tiff => BitmapDecoder.TiffDecoderId,
            ImageKind.WebP => BitmapDecoder.WebpDecoderId,
            ImageKind.Heif => BitmapDecoder.HeifDecoderId,
            _ => throw new FileProblem(problem),
        };
        try
        {
            using var stream = new CancellableStream(file, cancel).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(codec, stream).AsTask(cancel).ConfigureAwait(false);
            var (width, height) = (decoder.PixelWidth, decoder.PixelHeight);
            if (ImageFiles.CheckSize(name, width, height) is { } size) throw new FileProblem(size);
            var fit = ImageFiles.Fit(width, height);
            var transform = new BitmapTransform { InterpolationMode = BitmapInterpolationMode.Fant };
            if (fit != (width, height)) (transform.ScaledWidth, transform.ScaledHeight) = fit;

            var onWhite = format is SaveFormat.Jpeg or SaveFormat.Heic or SaveFormat.Pdf;
            var alpha = kind == ImageKind.Jpeg ? BitmapAlphaMode.Ignore : onWhite ? BitmapAlphaMode.Premultiplied : BitmapAlphaMode.Straight;
            var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, alpha, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(cancel).ConfigureAwait(false);
            if (alpha != BitmapAlphaMode.Ignore) bitmap = Settle(bitmap, onWhite);
            return (bitmap, fit != (width, height), decoder.FrameCount > 1, !layout.Complete);
        }
        catch (Exception e) when (IsCodecError(e) && !cancel.IsCancellationRequested)
        {
            throw new FileProblem(kind is ImageKind.Heif or ImageKind.WebP && (uint)e.HResult is MissingCodec or MissingMediaCodec
                ? $"Windows needs an extra codec for {name}. Open the file in Photos to see what it needs." : problem, e);
        }
    }

    /// <summary>Goes by the pixels, because the decoder's own word on whether an image is see-through can be wrong.</summary>
    private static SoftwareBitmap Settle(SoftwareBitmap bitmap, bool onWhite)
    {
        var pixels = new byte[4 * bitmap.PixelWidth * bitmap.PixelHeight];
        bitmap.CopyToBuffer(pixels.AsBuffer());
        var solid = ImageFiles.IsSolid(pixels);
        if (!solid && !onWhite) return bitmap;
        using (bitmap)
        {
            if (!solid) ImageFiles.OntoWhite(pixels);
            var flat = new SoftwareBitmap(BitmapPixelFormat.Bgra8, bitmap.PixelWidth, bitmap.PixelHeight, BitmapAlphaMode.Ignore);
            flat.CopyFromBuffer(pixels.AsBuffer());
            return flat;
        }
    }

    private static async Task SaveAsync(FileStream file, SoftwareBitmap bitmap, SaveFormat format, CancellationToken cancel)
    {
        try
        {
            if (format == SaveFormat.Pdf)
            {
                using var jpeg = new MemoryStream();
                await EncodeAsync(jpeg, BitmapEncoder.JpegEncoderId, bitmap, cancel).ConfigureAwait(false);
                ImageFiles.WritePdf(file, jpeg.GetBuffer().AsSpan(0, (int)jpeg.Length), (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight);
                return;
            }
            await EncodeAsync(file, format switch
            {
                SaveFormat.Jpeg => BitmapEncoder.JpegEncoderId,
                SaveFormat.Png => BitmapEncoder.PngEncoderId,
                SaveFormat.Tiff => BitmapEncoder.TiffEncoderId,
                _ => BitmapEncoder.HeifEncoderId,
            }, bitmap, cancel).ConfigureAwait(false);
        }
        catch (Exception e) when (IsCodecError(e) && !FileFull(e) && !cancel.IsCancellationRequested)
        {
            throw new FileProblem(format == SaveFormat.Heic
                ? "Windows couldn’t save HEIC on this PC. It needs HEVC Video Extensions from Microsoft Store."
                : "Windows couldn’t save the image in that format.", e);
        }

        static bool FileFull(Exception e) => (e.HResult & 0xFFFF) is 39 or 112;
    }

    internal static async Task EncodeAsync(Stream target, Guid codec, SoftwareBitmap bitmap, CancellationToken cancel)
    {
        using var stream = new CancellableStream(target, cancel).AsRandomAccessStream();
        BitmapPropertySet options = codec == BitmapEncoder.JpegEncoderId || codec == BitmapEncoder.HeifEncoderId
            ? new() { ["ImageQuality"] = new BitmapTypedValue(JpegQuality, global::Windows.Foundation.PropertyType.Single) } : new();
        var encoder = await BitmapEncoder.CreateAsync(codec, stream, options).AsTask(cancel).ConfigureAwait(false);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync().AsTask(cancel).ConfigureAwait(false);
    }

    private const uint MissingCodec = 0x88982F50, MissingMediaCodec = 0xC00D5212;

    /// <summary>WinRT reports codec failures as several kinds of exception. Bugs in Orbit's own code aren't among them.</summary>
    private static bool IsCodecError(Exception e) =>
        e is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException
            or NotSupportedException or NotImplementedException or InvalidCastException or OverflowException or ArithmeticException
        || e.GetType() == typeof(Exception);

    /// <summary>Stops a codec at its next read or write. Codecs can't be interrupted any other way.</summary>
    private sealed class CancellableStream(Stream inner, CancellationToken cancel) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);

        public override int Read(byte[] buffer, int offset, int count)
        {
            cancel.ThrowIfCancellationRequested();
            return inner.Read(buffer, offset, count);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            cancel.ThrowIfCancellationRequested();
            inner.Write(buffer, offset, count);
        }
        // The wrapped file belongs to the caller, so this has nothing to dispose.
    }
}
