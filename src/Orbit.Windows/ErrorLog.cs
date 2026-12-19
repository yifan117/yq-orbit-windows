using System.IO;
using Orbit.Core.Settings;

namespace Orbit.Windows;

/// <summary>Keeps the latest unexpected errors beside the settings file. Nothing is sent anywhere.</summary>
internal static class ErrorLog
{
    private const long MaxBytes = 256 * 1024;

    private static string FilePath => Path.Combine(Path.GetDirectoryName(OrbitSettings.DefaultPath)!, "errors.log");

    public static void Write(Exception error)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes) File.Delete(FilePath);
            File.AppendAllText(FilePath, $"{DateTimeOffset.Now:O}\n{error}\n\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
