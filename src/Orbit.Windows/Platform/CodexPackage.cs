using System.IO;
using Windows.Management.Deployment;

namespace Orbit.Windows.Platform;

/// <summary>Finds the Codex program inside the Codex desktop app installed from the Microsoft Store.</summary>
internal static class CodexPackage
{
    private const string Family = "OpenAI.Codex_2p2nqsd0c76g0";

    public static List<string> Executables()
    {
        var found = new List<string>();
        try
        {
            // An empty user ID means the current user, which needs no extra permission.
            foreach (var package in new PackageManager().FindPackagesForUser("", Family))
                found.Add(Path.Combine(package.InstalledLocation.Path, "app", "resources", "codex.exe"));
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or IOException) { }
        return found;
    }
}
