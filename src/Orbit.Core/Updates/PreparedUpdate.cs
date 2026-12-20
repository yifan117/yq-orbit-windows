using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Orbit.Core.Updates;

/// <summary>An installer that matched its signed manifest when it was downloaded, alone in its own new folder.</summary>
public sealed class PreparedUpdate
{
    private readonly UpdateManifest _manifest;

    internal PreparedUpdate(SemVersion version, UpdateManifest manifest, string path) => (Version, _manifest, FilePath) = (version, manifest, path);

    public SemVersion Version { get; }
    public string FilePath { get; }

    /// <summary>
    /// Checks the file again and calls <paramref name="start"/> with its real path while still holding it open. Windows
    /// won't let anything change or replace a file that is open this way, or rename the folders above it. Links are
    /// resolved from the open file, so pointing one elsewhere doesn't change what starts.
    /// </summary>
    public void Launch(Action<string> start)
    {
        try
        {
            using var file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            // A library placed beside the installer could be loaded by it.
            var path = RealPath(file.SafeFileHandle) ?? FilePath;
            var alone = Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!).Length == 1
                && Path.GetFileName(path) == UpdateManifest.InstallerName;
            if (!alone || file.Length != _manifest.Size || Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant() != _manifest.Sha256)
                throw new UpdateException("The update changed after it was downloaded, so it wasn’t installed.");
            start(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException("Orbit couldn’t open the update it downloaded. Download it again.", e);
        }
    }

    /// <summary>Where Windows says an open file is, with every link followed. Null on other systems, which only run the tests.</summary>
    private static string? RealPath(SafeFileHandle file)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var buffer = new char[1024];
        var length = GetFinalPathNameByHandle(file, buffer, buffer.Length, 0);
        // Reads \\?\C:\folder\file. Anything else, such as a network share, isn't where Orbit put it.
        if (length is < 7 or >= 1024 || !new string(buffer, 0, 4).Equals(@"\\?\", StringComparison.Ordinal) || buffer[5] != ':')
            throw new UpdateException("Orbit’s update folder has been redirected, so nothing was installed.");
        return new string(buffer, 4, length - 4);
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, int length, int flags);

    public void Delete() => UpdateFolder.Delete(Path.GetDirectoryName(FilePath)!);
}

/// <summary>The private folder for downloads. Each one gets a new random folder inside it.</summary>
internal static class UpdateFolder
{
    public static string CreateNew(string root)
    {
        Directory.CreateDirectory(root);
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
            throw new UpdateException("Orbit’s update folder has been redirected, so nothing was downloaded.");
        return Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
    }

    /// <summary>Removes earlier downloads. One that is still running stays until next time.</summary>
    public static void Clean(string root)
    {
        try
        {
            if (!Directory.Exists(root) || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var folder in Directory.GetDirectories(root))
                if (Guid.TryParseExact(Path.GetFileName(folder), "N", out _)) Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Deletes only the file Orbit put there, and the folder if that leaves it empty.</summary>
    public static void Delete(string folder)
    {
        try
        {
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return;
            File.Delete(Path.Combine(folder, UpdateManifest.InstallerName));
            Directory.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
