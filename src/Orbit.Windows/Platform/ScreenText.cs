using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media.Imaging;
using Orbit.Core.Screen;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Orbit.Windows.Platform;

/// <summary>Reads text in a picture with the recognition that comes with Windows. It runs on this PC and sends nothing.</summary>
internal static class ScreenText
{
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(30);
    /// <summary>Windows misses text that touches the edge of a picture, so each gets a plain border.</summary>
    private const int Border = 24;
    /// <summary>Enlarging helps with small text, but slows down pictures bigger than this.</summary>
    private const int EnlargeUpTo = 1600;

    /// <summary>For the user's own languages, or any that Windows can read.</summary>
    /// <returns>Null when Windows has none installed.</returns>
    public static OcrEngine? Engine()
    {
        try
        {
            return OcrEngine.TryCreateFromUserProfileLanguages()
                ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(e => e is not null);
        }
        catch (COMException) { return null; }
    }

    /// <summary>Call this on the UI thread. The slow part runs elsewhere.</summary>
    /// <exception cref="ScreenProblem" />
    public static async Task<string> ReadAsync(BitmapSource picture, OcrEngine engine)
    {
        var most = (int)Math.Min(OcrEngine.MaxImageDimension, 10_000u) - 2 * Border;
        var longest = Math.Max(picture.PixelWidth, picture.PixelHeight);
        var scale = longest > most ? (double)most / longest : longest <= EnlargeUpTo && 2 * longest <= most ? 2 : 1;
        if (scale != 1)
        {
            picture = new TransformedBitmap(picture, new System.Windows.Media.ScaleTransform(scale, scale));
            picture.Freeze();
        }
        using var limit = new CancellationTokenSource(TimeLimit);
        try
        {
            return await Task.Run(async () =>
            {
                using var bitmap = Bordered(picture);
                var result = await engine.RecognizeAsync(bitmap).AsTask(limit.Token).ConfigureAwait(false);
                return RecognisedText.Join(result.Lines.Select(line => line.Words.Select(word => word.Text)));
            }).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { throw new ScreenProblem("Reading the text took too long. Try a smaller area."); }
        catch (Exception e) when (e is COMException or ArgumentException or OutOfMemoryException) { throw new ScreenProblem("Windows couldn’t read that area. Try a smaller one."); }
    }

    /// <summary>Surrounds the picture with the colour of its top left corner.</summary>
    private static SoftwareBitmap Bordered(BitmapSource picture)
    {
        var (width, height) = (picture.PixelWidth + 2 * Border, picture.PixelHeight + 2 * Border);
        var pixels = new byte[4 * width * height];
        picture.CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), pixels, 4, 0);
        var all = MemoryMarshal.Cast<byte, uint>(pixels);
        all.Fill(all[0]);
        picture.CopyPixels(pixels, 4 * width, 4 * (Border * width + Border));
        return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
    }
}
