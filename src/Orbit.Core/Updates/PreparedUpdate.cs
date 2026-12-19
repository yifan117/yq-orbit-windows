using System.Security.Cryptography;

namespace Orbit.Core.Updates;

/// <summary>An installer that matched its signed manifest when it was downloaded, alone in its own new folder.</summary>
public sealed class PreparedUpdate
{
    private readonly UpdateManifest _manifest;

    internal PreparedUpdate(SemVersion version, UpdateManifest manifest, string path) => (Version, _manifest, FilePath) = (version, manifest, path);

    public SemVersion Version { get; }
    public string FilePath { get; }

    /// <summary>
    /// Checks the file again and calls <paramref name="start"/> while still holding it open. Windows won't let anything
    /// change, replace or move a file that is open this way, so what starts is exactly what was checked.
    /// </summary>
    public void Launch(Action<string> start)
    {
        try
        {
            using var file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            // A library placed beside the installer could be loaded by it.
            var alone = Directory.GetFileSystemEntries(Path.GetDirectoryName(FilePath)!).Length == 1
                && !File.GetAttributes(FilePath).HasFlag(FileAttributes.ReparsePoint);
            if (!alone || file.Length != _manifest.Size || Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant() != _manifest.Sha256)
                throw new UpdateException("The update changed after it was downloaded, so it wasn’t installed.");
            start(FilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException("Orbit couldn’t open the update it downloaded. Download it again.", e);
        }
    }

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
