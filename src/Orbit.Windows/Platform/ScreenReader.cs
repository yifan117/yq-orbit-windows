using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orbit.Core;
using Orbit.Core.Files;
using Orbit.Core.Screen;

namespace Orbit.Windows.Platform;

/// <summary>Something stopped Orbit reading the screen, in words the user can act on.</summary>
internal sealed class ScreenProblem(string message) : Exception(message);

/// <summary>A display and what was on it. The picture is only ever kept in memory.</summary>
internal sealed record DisplayPicture(ScreenArea Bounds, BitmapSource Picture);

/// <summary>
/// Copies what the displays show. Windows leaves out, or blanks, windows whose app blocks screenshots, and Orbit never
/// asks another app to draw itself.
/// </summary>
internal static class ScreenReader
{
    public static List<ScreenArea> Displays()
    {
        var found = new List<ScreenArea>();
        MonitorProc add = (IntPtr _, IntPtr _, ref ScreenArea bounds, IntPtr _) =>
        {
            if (bounds.Width > 0 && bounds.Height > 0) found.Add(bounds);
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, add, IntPtr.Zero);
        return found;
    }

    /// <exception cref="ScreenProblem" />
    public static BitmapSource Read(ScreenArea area)
    {
        CheckSize(area);
        var screen = GetDC(IntPtr.Zero);
        var (context, bitmap, before) = (IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        try
        {
            context = CreateCompatibleDC(screen);
            var header = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = area.Width, Height = -area.Height, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(context, ref header, 0, out var pixels, IntPtr.Zero, 0);
            if (screen == IntPtr.Zero || context == IntPtr.Zero || bitmap == IntPtr.Zero) throw Refused();
            before = SelectObject(context, bitmap);
            const uint copy = 0x00CC0020;
            if (!BitBlt(context, 0, 0, area.Width, area.Height, screen, area.Left, area.Top, copy)) throw Refused();
            GdiFlush();
            var picture = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null, pixels, area.Width * area.Height * 4, area.Width * 4);
            picture.Freeze();
            return picture;
        }
        catch (OutOfMemoryException) { throw new ScreenProblem("There isn’t enough memory to capture the screen."); }
        finally
        {
            if (before != IntPtr.Zero) SelectObject(context, before);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (context != IntPtr.Zero) DeleteDC(context);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
        }

        static ScreenProblem Refused() => new("Windows wouldn’t let Orbit see the screen. Try again.");
    }

    /// <summary>Cuts an area out of the display pictures. Gaps between displays come out black.</summary>
    /// <exception cref="ScreenProblem" />
    public static BitmapSource Crop(ScreenArea area, IReadOnlyList<DisplayPicture> displays)
    {
        CheckSize(area);
        try
        {
            var stride = area.Width * 4;
            var pixels = new byte[stride * area.Height];
            foreach (var part in ScreenCrop.Parts(area, displays.Select(d => d.Bounds).ToList()))
            {
                var source = new Int32Rect(part.Source.Left, part.Source.Top, part.Source.Width, part.Source.Height);
                displays[part.Display].Picture.CopyPixels(source, pixels, stride, part.Top * stride + part.Left * 4);
            }
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            var picture = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
            picture.Freeze();
            return picture;
        }
        catch (OutOfMemoryException) { throw new ScreenProblem("There isn’t enough memory to capture that much of the screen."); }
    }

    public static Rgb Pixel(int x, int y, IReadOnlyList<DisplayPicture> displays)
    {
        if (displays.FirstOrDefault(d => d.Bounds.Contains(x, y)) is not { } display) return default;
        var pixel = new byte[4];
        display.Picture.CopyPixels(new Int32Rect(x - display.Bounds.Left, y - display.Bounds.Top, 1, 1), pixel, 4, 0);
        return new(pixel[2], pixel[1], pixel[0]);
    }

    private static void CheckSize(ScreenArea area)
    {
        if ((ulong)area.Width * (ulong)area.Height > ImageFiles.MaxPixels) throw new ScreenProblem("That’s too much of the screen to capture at once.");
    }

    /// <summary>Other apps' windows that can be seen now, from front to back. Orbit reads where they are, not their titles.</summary>
    public static List<ScreenWindow> Windows()
    {
        var found = new List<ScreenWindow>();
        var shell = GetShellWindow();
        var name = new char[16];
        WindowProc add = (window, _) =>
        {
            if (window == shell || !IsWindowVisible(window) || IsIconic(window)) return true;
            GetWindowThreadProcessId(window, out var process);
            if (process == Environment.ProcessId) return true;
            const int exStyle = -20, transparent = 0x20;
            if ((NativeMethods.GetWindowLongPtr(window, exStyle).ToInt64() & transparent) != 0) return true; // Clicks go through it.
            if (new string(name, 0, GetClassName(window, name, name.Length)) is "WorkerW" or "Progman") return true; // The desktop itself.
            const int frame = 9, cloaked = 14;
            if (DwmGetWindowAttribute(window, cloaked, out int hidden, sizeof(int)) == 0 && hidden != 0) return true; // On another virtual desktop.
            // This frame leaves out the shadow, which the ordinary one includes.
            if (DwmGetWindowAttribute(window, frame, out ScreenArea bounds, Marshal.SizeOf<ScreenArea>()) != 0) bounds = NativeMethods.Bounds(window);
            if (bounds.Width >= ScreenPick.MinSide && bounds.Height >= ScreenPick.MinSide)
                found.Add(new(bounds, GetWindowDisplayAffinity(window, out var affinity) && affinity != 0));
            return true;
        };
        EnumWindows(add, IntPtr.Zero);
        return found;
    }

    /// <summary>Waits until Windows has drawn the latest change to the desktop.</summary>
    public static void WaitForDrawing() => _ = DwmFlush();

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, PixelsPerMetreX, PixelsPerMetreY, ColoursUsed, ColoursImportant;
    }

    private delegate bool MonitorProc(IntPtr monitor, IntPtr context, ref ScreenArea bounds, IntPtr data);
    private delegate bool WindowProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr context, IntPtr clip, MonitorProc add, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowProc add, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, [Out] char[] name, int length);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out ScreenArea value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr context);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr context);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr context, ref BitmapHeader header, uint usage, out IntPtr pixels, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr context, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int fromX, int fromY, uint operation);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern int DeleteDC(IntPtr context);
    [DllImport("gdi32.dll")] private static extern int DeleteObject(IntPtr item);
}
