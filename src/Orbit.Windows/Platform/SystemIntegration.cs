using System.Diagnostics;
using System.IO;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Orbit.Windows.Platform;

/// <summary>Registers a global shortcut on a window and raises <see cref="Pressed"/>.</summary>
public sealed class HotKey : IDisposable
{
    private readonly HwndSource _source;
    private readonly int _id;
    public bool Registered { get; }
    public event Action? Pressed;

    public HotKey(HwndSource source, int id, uint modifiers, uint key)
    {
        _source = source;
        _id = id;
        Registered = NativeMethods.RegisterHotKey(source.Handle, id, modifiers | NativeMethods.MOD_NOREPEAT, key);
        source.AddHook(Hook);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == _id)
        {
            handled = true;
            Pressed?.Invoke();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (Registered) NativeMethods.UnregisterHotKey(_source.Handle, _id);
        _source.RemoveHook(Hook);
    }
}

/// <summary>Launch at sign-in through the current user's Run key. No admin rights needed.</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Orbit";

    private static string Command => $"\"{Environment.ProcessPath}\" --background";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Name) is string value && value.Equals(Command, StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(Name, Command);
        else if (key.GetValue(Name) is not null) key.DeleteValue(Name);
    }
}

public static class Shell
{
    public static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException) { }
    }

    public static void Reveal(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + path }, UseShellExecute = false }); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The icon Explorer shows for a file, cached by extension (or by path for apps).</summary>
    public static ImageSource? IconFor(string path)
    {
        var key = Directory.Exists(path) ? "<folder>" : Path.GetExtension(path) is ".exe" or ".lnk" or "" ? path : Path.GetExtension(path);
        if (IconCache.TryGetValue(key, out var cached)) return cached;
        ImageSource? image = null;
        try
        {
            if (File.Exists(path) && System.Drawing.Icon.ExtractAssociatedIcon(path) is { } icon)
            {
                using (icon)
                {
                    image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    image.Freeze();
                }
            }
        }
        catch (Exception e) when (e is ArgumentException or IOException or System.Runtime.InteropServices.COMException) { }
        IconCache[key] = image;
        return image;
    }
}
