using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Orbit.Core.Tools;

namespace Orbit.Windows.Platform;

/// <summary>
/// Checks what opening a pinned path would really run. Windows' own readers open each shortcut, so Orbit sees the
/// same target Windows will use. A target on another computer is refused before anything looks for it. Needs an STA thread.
/// </summary>
internal static class LaunchCheck
{
    /// <param name="Problem">Why it can't be pinned or opened, or null.</param>
    /// <param name="Missing">The app has gone.</param>
    /// <param name="Icon">Its icon can be read without contacting another computer.</param>
    public readonly record struct Result(string? Problem, bool Missing = false, bool Icon = false);

    private const string StoreApps = "::{4234D49B-0245-4DF3-B780-3893943456E1}\\";
    private const uint RawPath = 4, ParsingName = 0x80028000;

    public static Result Check(string saved)
    {
        var name = LauncherList.DisplayName(saved);
        if (LauncherList.Check(saved, out var path) is { } problem) return new(problem);
        switch (Follow(path, out var final))
        {
            case PathState.Missing: return new($"Couldn’t find {name}. It may have been moved or uninstalled.", Missing: true);
            case PathState.Network: return new(Elsewhere(name));
            case PathState.Unknown: return new(Unclear(name));
        }
        var type = Path.GetExtension(path);
        if (Directory.Exists(final) || !type.Equals(Path.GetExtension(final), StringComparison.OrdinalIgnoreCase)) return new(NotAnApp(name));
        try
        {
            return type.ToLowerInvariant() switch
            {
                ".exe" => new(null, Icon: true),
                ".lnk" => Shortcut(name, final),
                ".url" => new(LaunchTarget.IsWebOrAppLink(Address(final)) ? null : $"{name} doesn’t open a website or an app, so Orbit won’t open it."),
                _ => new(LaunchTarget.IsWebInstalled(Head(final)) ? null : $"{name} wasn’t installed from a website, so Orbit won’t open it."),
            };
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidCastException) { return new(Unclear(name)); }
    }

    private static string Elsewhere(string name) => $"{name} leads to another computer. Orbit only opens apps on this PC.";
    private static string NotAnApp(string name) => $"{name} leads to a script, document or folder. Orbit only opens apps.";
    private static string Unclear(string name) => $"Orbit couldn’t check what {name} opens, so it won’t open it.";

    internal static PathState Follow(string path, out string final)
    {
        var state = LaunchTarget.Follow(path, out final, Drive);
        if (state != PathState.Local) return state;
        // Windows has the last word on where the path ends, now that opening it can't contact another computer.
        const uint shareAll = 7, openExisting = 3, allowFolders = 0x02000000;
        using var file = CreateFile(final, 0, shareAll, IntPtr.Zero, openExisting, allowFolders, IntPtr.Zero);
        if (file.IsInvalid) return state;
        if (RealPath(file) is not { } real) return state; // Some virtual disks can't say. The links were still followed.
        if (LaunchTarget.IsNetwork(real)) return PathState.Network;
        final = real;
        return state;
    }

    /// <summary>Where an open file or folder really is, or null when it has no drive letter or network path.</summary>
    internal static string? RealPath(SafeFileHandle file)
    {
        var text = new char[2048];
        var length = GetFinalPathNameByHandle(file, text, text.Length, 0);
        if (length >= text.Length) length = GetFinalPathNameByHandle(file, text = new char[length + 1], text.Length, 0);
        if (length <= 0 || length >= text.Length) return null;
        var real = new string(text, 0, length);
        return real.Length > 6 && real[5] == ':' ? real[4..] : LaunchTarget.IsNetwork(real) ? real : null;
    }

    /// <summary>The path a drive letter stands for when SUBST made it, "\\" when it's on another computer, or null.</summary>
    private static string? Drive(string drive)
    {
        if (!LauncherList.IsOnThisPC(drive)) return @"\\";
        var text = new char[2048];
        var device = QueryDosDevice(drive, text, text.Length) > 0 ? new string(text, 0, Array.IndexOf(text, '\0')) : "";
        return device.StartsWith(@"\??\", StringComparison.Ordinal) ? device : null;
    }

    private static Result Shortcut(string name, string file)
    {
        var shortcut = new ShellLink();
        try
        {
            ((IPersistFile)shortcut).Load(file, 0);
            var link = (IShellLink)shortcut;
            var saved = Text((t, n) => link.GetPath(t, n, IntPtr.Zero, RawPath));
            if (IsElsewhere(saved) || IsElsewhere(Text(link.GetWorkingDirectory))) return new(Elsewhere(name));
            var icon = !IsElsewhere(Text((t, n) => link.GetIconLocation(t, n, out _)));

            // Windows Installer shortcuts name a component, and their path is often just an icon.
            if (Installed(file) is { } installed) return App(name, installed, icon);

            // A shortcut can hold its target twice. Windows may use either one, so both have to pass.
            if (link.GetIDList(out var id) != 0) id = IntPtr.Zero;
            try
            {
                var listed = new StringBuilder(2048);
                var hasList = id != IntPtr.Zero && SHGetPathFromIDListEx(id, listed, listed.Capacity, 0) && listed.Length > 0;
                if (hasList && App(name, listed.ToString(), icon) is { Problem: not null } bad) return bad;
                if (saved.Length > 0) return App(name, saved, icon);
                if (hasList) return new(null, Icon: icon);
                if (id == IntPtr.Zero || SHGetNameFromIDList(id, ParsingName, out var shell) != 0) return new(Unclear(name));
                return shell.StartsWith(StoreApps, StringComparison.OrdinalIgnoreCase) ? new(null, Icon: icon) : new(NotAnApp(name));
            }
            finally { Marshal.FreeCoTaskMem(id); }
        }
        finally { Marshal.FinalReleaseComObject(shortcut); }
    }

    /// <summary>Checks the program a shortcut names.</summary>
    private static Result App(string name, string target, bool icon)
    {
        var missing = new Result($"Couldn’t find the app that {name} opens. It may have been moved or uninstalled.", Missing: true);
        if (target.Length == 0) return missing;
        target = Environment.ExpandEnvironmentVariables(target);
        if (LaunchTarget.IsNetwork(target)) return new(Elsewhere(name));
        if (LauncherList.Check(target, out var path) is not null || !IsProgram(path)) return new(NotAnApp(name));
        return Follow(path, out var final) switch
        {
            PathState.Missing => missing, // Windows would search for a replacement, which could be anything.
            PathState.Network => new(Elsewhere(name)),
            PathState.Unknown => new(Unclear(name)),
            _ => Directory.Exists(final) || !IsProgram(final) ? new(NotAnApp(name)) : new(null, Icon: icon),
        };
    }

    private static bool IsProgram(string path) => Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase);

    private static bool IsElsewhere(string path) =>
        path.Length > 0 && Follow(Environment.ExpandEnvironmentVariables(path), out _) == PathState.Network;

    private static string Text(Func<StringBuilder, int, int> read)
    {
        var text = new StringBuilder(2048);
        Marshal.ThrowExceptionForHR(read(text, text.Capacity));
        return text.ToString();
    }

    /// <summary>The program a Windows Installer shortcut opens, "" if it isn't installed, or null for other shortcuts.</summary>
    private static string? Installed(string file)
    {
        var (product, feature, component) = (new char[39], new char[39], new char[39]);
        if (MsiGetShortcutTarget(file, product, feature, component) != 0) return null;
        const int local = 3;
        var text = new char[2048];
        var length = text.Length;
        return MsiGetComponentPath(product, component, text, ref length) == local ? new string(text, 0, length) : "";
    }

    private static string? Address(string file)
    {
        var shortcut = new InternetShortcut();
        try
        {
            ((IPersistFile)shortcut).Load(file, 0);
            Marshal.ThrowExceptionForHR(((IUniformResourceLocator)shortcut).GetURL(out var address));
            return address;
        }
        finally { Marshal.FinalReleaseComObject(shortcut); }
    }

    private static string Head(string file)
    {
        using var reader = new StreamReader(file, Encoding.Unicode);
        var text = new char[4096];
        return new string(text, 0, reader.ReadBlock(text));
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink;
    [ComImport, Guid("FBF23B40-E3F0-101B-8488-00AA003E56F8")] private class InternetShortcut;

    /// <summary>Windows fixes the order, so methods Orbit doesn't use still need their place.</summary>
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int length, IntPtr data, uint flags);
        [PreserveSig] int GetIDList(out IntPtr id);
        void SetIDList(IntPtr id);
        void GetDescription(IntPtr text, int length);
        void SetDescription(IntPtr text);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int length);
        void SetWorkingDirectory(IntPtr text);
        void GetArguments(IntPtr text, int length);
        void SetArguments(IntPtr text);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int length, out int index);
    }

    [ComImport, Guid("CABB0DA0-DA57-11CF-9974-0020AFD79762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUniformResourceLocator
    {
        void SetURL(IntPtr address, uint flags);
        [PreserveSig] int GetURL([MarshalAs(UnmanagedType.LPWStr)] out string? address);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListEx(IntPtr id, StringBuilder text, int length, int options);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetNameFromIDList(IntPtr id, uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);

    [DllImport("msi.dll", EntryPoint = "MsiGetShortcutTargetW", CharSet = CharSet.Unicode)]
    private static extern int MsiGetShortcutTarget(string file, [Out] char[] product, [Out] char[] feature, [Out] char[] component);

    [DllImport("msi.dll", EntryPoint = "MsiGetComponentPathW", CharSet = CharSet.Unicode)]
    private static extern int MsiGetComponentPath(char[] product, char[] component, [Out] char[] path, ref int length);

    [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int QueryDosDevice(string drive, [Out] char[] text, int length);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint create, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] text, int length, uint flags);
}
