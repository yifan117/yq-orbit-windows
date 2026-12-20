using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using Orbit.Core.Motion;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace Orbit.Windows.Platform;

/// <summary>
/// The blur behind the glass look. WPF can't blur what is behind a see-through window, so this is a second window kept just
/// under the island. Windows draws the blur itself (a host backdrop brush): Orbit never receives or reads screen content.
/// The window has no other content and ignores the pointer.
/// </summary>
internal sealed partial class GlassBackdrop : IDisposable
{
    private static IntPtr _queue; // The compositor needs one for as long as this thread runs.

    private readonly IntPtr _window;
    private readonly Compositor _compositor;
    private readonly DesktopWindowTarget _target;
    private readonly SpriteVisual _blur;
    private readonly CompositionRoundedRectangleGeometry _outline;

    /// <exception cref="Exception">Windows couldn't create the blur. Nothing is left open.</exception>
    public GlassBackdrop()
    {
        if (_queue == IntPtr.Zero)
        {
            var options = new QueueOptions { Size = Marshal.SizeOf<QueueOptions>(), ThreadType = 2 }; // The current thread.
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out _queue));
        }
        const int popup = unchecked((int)0x80000000);
        const int topmost = 0x8, transparent = 0x20, toolWindow = 0x80, layered = 0x80000, noRedirection = 0x200000, noActivate = 0x8000000;
        // Not a WPF window: WPF removes the layered style, and without it the window would take clicks meant for what's behind.
        _window = CreateWindowEx(topmost | transparent | toolWindow | layered | noRedirection | noActivate, "Static", "Orbit glass",
            popup, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_window == IntPtr.Zero) throw new Win32Exception();
        try
        {
            SetLayeredWindowAttributes(_window, 0, 255, 2);
            const int useHostBackdrop = 17;
            var on = 1;
            Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(_window, useHostBackdrop, ref on, sizeof(int)));
            _compositor = new Compositor();
            _compositor.As<ICompositorDesktopInterop>().CreateDesktopWindowTarget(_window, false, out var target);
            try { _target = DesktopWindowTarget.FromAbi(target); }
            finally { Marshal.Release(target); }
            _outline = _compositor.CreateRoundedRectangleGeometry();
            _blur = _compositor.CreateSpriteVisual();
            _blur.RelativeSizeAdjustment = Vector2.One;
            _blur.Brush = _compositor.CreateHostBackdropBrush();
            _blur.Clip = _compositor.CreateGeometricClip(_outline);
            _target.Root = _blur;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Puts the blur directly under the island, at the same place and size.</summary>
    public void Follow(IntPtr island, int left, int top, int width, int height, bool visible)
    {
        const uint noActivate = 0x10, show = 0x40, hide = 0x80, noOwnerOrder = 0x200;
        NativeMethods.SetWindowPos(_window, island, left, top, width, height, noActivate | noOwnerOrder | (visible ? show : hide));
    }

    public void SetShape(IslandShape shape, double scale)
    {
        // This geometry has one radius for all corners. Docked, the top ones go above the window, where they can't be seen.
        var radius = (float)(shape.BottomRadius * scale);
        var above = (float)Math.Max(0, (shape.BottomRadius - shape.TopRadius) * scale);
        _outline.CornerRadius = new Vector2(radius);
        _outline.Offset = new Vector2((float)(shape.Left * scale), (float)(shape.Top * scale) - above);
        _outline.Size = new Vector2((float)(shape.Width * scale), (float)(shape.Height * scale) + above);
    }

    public void Dispose()
    {
        try
        {
            _target?.Dispose();
            _compositor?.Dispose();
        }
        finally { DestroyWindow(_window); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueueOptions { public int Size, ThreadType, ApartmentType; }

    [DllImport("CoreMessaging.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDispatcherQueueController(QueueOptions options, out IntPtr controller);

    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateWindowEx(int extendedStyle, string type, string title, int style, int left, int top, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colourKey, byte alpha, uint flags);

    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop
    {
        void CreateDesktopWindowTarget(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool topmost, out IntPtr target);
        void EnsureOnThread(uint thread);
    }
}
