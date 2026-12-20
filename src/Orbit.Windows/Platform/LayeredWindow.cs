using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Orbit.Windows.Platform;

/// <summary>
/// Moves, resizes and redraws a see-through window in one step. WPF resizes first and draws after, so for a frame the old
/// picture would show at the new corner.
/// </summary>
internal static class LayeredWindow
{
    public static bool Show(IntPtr window, Visual content, int left, int top, int width, int height, double scale)
    {
        if (width <= 0 || height <= 0) return false;
        var picture = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(content);

        var header = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
        var bitmap = CreateDIBSection(IntPtr.Zero, ref header, 0, out var pixels, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero) return false;
        var (context, before) = (IntPtr.Zero, IntPtr.Zero);
        try
        {
            context = CreateCompatibleDC(IntPtr.Zero);
            if (context == IntPtr.Zero) return false;
            before = SelectObject(context, bitmap);
            if (before == IntPtr.Zero) return false;
            picture.CopyPixels(new System.Windows.Int32Rect(0, 0, width, height), pixels, width * height * 4, width * 4);
            var (place, size, source) = (new NativeMethods.Point(left, top), new NativeMethods.Point(width, height), default(NativeMethods.Point));
            var blend = new Blend { Alpha = 255, Format = 1 }; // Premultiplied alpha, as WPF draws it.
            return UpdateLayeredWindow(window, IntPtr.Zero, ref place, ref size, context, ref source, 0, ref blend, 2);
        }
        finally
        {
            if (before != IntPtr.Zero) SelectObject(context, before);
            if (context != IntPtr.Zero) DeleteDC(context);
            DeleteObject(bitmap);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, PixelsPerMetreX, PixelsPerMetreY, ColoursUsed, ColoursImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blend { public byte Operation, Flags, Alpha, Format; }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr context, ref BitmapHeader header, uint usage, out IntPtr pixels, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr context);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr context, IntPtr item);
    [DllImport("gdi32.dll")] private static extern int DeleteDC(IntPtr context);
    [DllImport("gdi32.dll")] private static extern int DeleteObject(IntPtr item);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, ref NativeMethods.Point place, ref NativeMethods.Point size,
        IntPtr context, ref NativeMethods.Point source, uint colourKey, ref Blend blend, uint flags);
}
