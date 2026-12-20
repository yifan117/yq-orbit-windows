using System.Runtime.InteropServices;

namespace Orbit.Windows.Platform;

internal static partial class NativeMethods
{
    public const int WM_HOTKEY = 0x0312;
    public const int WM_CLIPBOARDUPDATE = 0x031D;
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_APPWINDOW = 0x00040000;
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_NOREPEAT = 0x4000;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterHotKey(IntPtr hWnd, int id);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AddClipboardFormatListener(IntPtr hwnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RemoveClipboardFormatListener(IntPtr hwnd);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static partial IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static partial IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);

    /// <summary>True while a full-screen app, Direct3D game or presentation has the display.</summary>
    public static bool FullScreenAppRunning() =>
        SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;

    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct Point(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Core.ScreenArea Monitor;
        public Core.ScreenArea Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point point);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromPoint(Point point, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int width, int height, uint flags);

    /// <summary>Whether this session is being used over Remote Desktop now. It changes when someone connects or returns to the PC.</summary>
    public static bool IsRemoteSession => GetSystemMetrics(0x1000) != 0;

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    public static Point Cursor() => GetCursorPos(out var point) ? point : default;

    /// <summary>Where the pointer was when the message being handled was sent.</summary>
    public static Point MessagePoint()
    {
        var at = GetMessagePos();
        return new Point((short)(at & 0xFFFF), (short)(at >> 16));
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetMessagePos();

    /// <summary>The usable area of the display at a point, or the nearest one if that display is gone.</summary>
    public static Core.ScreenArea AreaAt(Point point)
    {
        const uint nearest = 2;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromPoint(point, nearest), ref info);
        return info.Work;
    }

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(IntPtr window);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetShellWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
    private static partial int GetWindowTextLength(IntPtr window);

    /// <summary>True for the taskbar and other untitled windows of Windows' own shell. Folder windows have a title.</summary>
    public static bool IsShellSurface(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var process);
        GetWindowThreadProcessId(GetShellWindow(), out var shell);
        return process == shell && GetWindowTextLength(window) == 0;
    }

    public delegate void WinEventProc(IntPtr hook, uint kind, IntPtr window, int item, int child, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventProc changed, uint process, uint thread, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnhookWinEvent(IntPtr hook);

    /// <summary>Calls back on this thread when another app's window comes to the front. Keep the callback alive until it's unhooked.</summary>
    public static IntPtr WatchForeground(WinEventProc changed)
    {
        const uint foreground = 3, outOfContext = 0, skipOwnProcess = 2;
        return SetWinEventHook(foreground, foreground, IntPtr.Zero, changed, 0, 0, outOfContext | skipOwnProcess);
    }

    public static void MoveWindow(IntPtr window, int x, int y)
    {
        const uint noSize = 0x1, noZOrder = 0x4, noActivate = 0x10;
        SetWindowPos(window, IntPtr.Zero, x, y, 0, 0, noSize | noZOrder | noActivate);
    }

    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const int WM_WINDOWPOSCHANGED = 0x0047;
    public const uint SWP_NOSIZE = 0x1;
    public const uint SWP_NOMOVE = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPos
    {
        public IntPtr Window, After;
        public int Left, Top, Width, Height;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Core.ScreenArea rect);

    public static Core.ScreenArea Bounds(IntPtr window) => GetWindowRect(window, out var rect) ? rect : default;

    // Power requests show up by name in `powercfg /requests`, unlike SetThreadExecutionState.
    public const uint POWER_REQUEST_CONTEXT_VERSION = 0;
    public const uint POWER_REQUEST_CONTEXT_SIMPLE_STRING = 0x1;

    public enum PowerRequestType
    {
        DisplayRequired = 0,
        SystemRequired = 1,
        AwayModeRequired = 2,
        ExecutionRequired = 3,
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string SimpleReasonString;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PowerSetRequest(IntPtr handle, PowerRequestType type);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PowerClearRequest(IntPtr handle, PowerRequestType type);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr handle);

    public static readonly IntPtr InvalidHandle = new(-1);
}
