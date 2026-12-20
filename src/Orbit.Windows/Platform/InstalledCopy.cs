using System.IO;
using Microsoft.Win32;

namespace Orbit.Windows.Platform;

/// <summary>Tells a copy put in place by Orbit's installer from one unzipped anywhere else. Only the first can update itself.</summary>
internal static class InstalledCopy
{
    /// <summary>True when Orbit is running from the folder the installer recorded. A copied folder doesn't count.</summary>
    public static bool IsInstalled { get; } = Read();

    private static bool Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\YQ Software Solutions\Orbit");
            return key?.GetValue("InstallDir") is string folder && Path.IsPathFullyQualified(folder)
                && Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Equals(Path.GetDirectoryName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return false; }
    }
}
