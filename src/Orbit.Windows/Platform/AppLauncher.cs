using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orbit.Core.Tools;

namespace Orbit.Windows.Platform;

/// <summary>
/// Opens pinned apps and reads their icons. Both happen away from the window's thread, because a drive that has to
/// spin up or a Windows security prompt would otherwise freeze Orbit.
/// </summary>
internal static class AppLauncher
{
    private const int Cancelled = 1223;
    private static readonly ConcurrentDictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Opens exactly the saved path, as double-clicking it in File Explorer would. Nothing is added to it.</summary>
    /// <returns>Why it didn't open, or null.</returns>
    public static Task<string?> OpenAsync(string saved) => OnOwnThread(() =>
    {
        var name = LauncherList.DisplayName(saved);
        // Checked again here, because the file, its links or the drive may have changed since it was pinned.
        if (LaunchCheck.Check(saved).Problem is { } problem) return problem;
        var path = Path.GetFullPath(saved);
        try
        {
            // Start in the app's own folder, not Orbit's. A shortcut can still name its own.
            var start = new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)! };
            Process.Start(start)?.Dispose();
            return null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == Cancelled) { return $"{name} wasn’t opened."; }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { return $"Windows couldn’t open {name}."; }
    });

    /// <summary>The paths that can be pinned, and the first reason another can't.</summary>
    public static Task<(List<string> Allowed, string? Problem)> CheckAsync(IReadOnlyList<string> paths) => OnOwnThread(() =>
    {
        var problems = paths.Select(p => LaunchCheck.Check(p).Problem).ToList();
        return (paths.Where((_, i) => problems[i] is null).ToList(), problems.Find(p => p is not null));
    });

    /// <summary>The icon, if it has been read already.</summary>
    public static ImageSource? CachedIcon(string path) => Icons.GetValueOrDefault(path);

    /// <summary>The apps that are still there, with their icons read and ready.</summary>
    public static Task<HashSet<string>> FindAsync(IReadOnlyList<string> paths) => OnOwnThread(() =>
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var result = LaunchCheck.Check(path);
            if (result.Missing) continue;
            found.Add(path);
            if (result.Icon && !Icons.ContainsKey(path)) Icons[path] = ReadIcon(path);
        }
        return found;
    });

    private static ImageSource? ReadIcon(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is ArgumentException or IOException or ExternalException) { return null; }
    }

    /// <summary>Windows' shell functions need a single-threaded apartment, which pool threads don't have.</summary>
    private static Task<T> OnOwnThread<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true, Name = "Orbit launcher" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
