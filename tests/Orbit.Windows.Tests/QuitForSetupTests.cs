#if DEBUG
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Orbit.Core.Tests;
using Orbit.Core.Updates;

namespace Orbit.Windows.Tests;

/// <summary>
/// Runs the real app, so it needs ORBIT_LIVE_TESTS=1 and no other Orbit open. The update comes from a server on this PC
/// and is only random bytes, so nothing could be installed even if Orbit tried.
/// </summary>
public sealed class QuitForSetupTests
{
    private const string App = "YQSoftwareSolutions.Orbit.Windows";

    [Fact]
    public async Task AWaitingUpdateIsDroppedWhenSetupClosesOrbit()
    {
        if (Environment.GetEnvironmentVariable("ORBIT_LIVE_TESTS") != "1") return;
        Assert.False(Mutex.TryOpenExisting(App, out _), "Close Orbit first.");
        using var folder = new TempFolder();
        using var server = new UpdateServer();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var installer = RandomNumberGenerator.GetBytes(200_000);
        server.Publish("99.0.0-beta.1", installer, key);
        File.WriteAllText(Path.Combine(folder.Path, "settings.json"), """{ "CheckForUpdates": true, "InstallUpdatesOnQuit": true }""");
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Orbit.exe"), "--background")
        {
            Environment =
            {
                ["ORBIT_DATA_DIR"] = folder.Path,
                ["ORBIT_UPDATE_TEST"] = $"{server.Port}|{server.CertificateHash}|{Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())}|installed",
            },
        };
        var downloads = Path.Combine(folder.Path, "Updates");
        using var orbit = Process.Start(start)!;
        try
        {
            // Orbit first looks 30 seconds after it opens.
            var downloaded = () => Directory.Exists(downloads)
                && Directory.GetFiles(downloads, UpdateManifest.InstallerName, SearchOption.AllDirectories).Any(f => new FileInfo(f).Length == installer.Length);
            for (var i = 0; i < 900 && !downloaded(); i++) await Task.Delay(100);
            Assert.True(downloaded(), "The update wasn't downloaded.");
            await Task.Delay(2_000); // Orbit checks the file, then gets it ready for quitting.

            using (var quit = EventWaitHandle.OpenExisting(App + ".Quit")) quit.Set();
            Assert.True(orbit.WaitForExit(15_000), "Orbit didn't quit.");
        }
        finally { if (!orbit.HasExited) orbit.Kill(); }

        // Orbit holds a version just before it starts its installer.
        using var state = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder.Path, "updates.json")));
        Assert.Equal("99.0.0-beta.1", state.RootElement.GetProperty("AvailableVersion").GetString());
        Assert.Null(state.RootElement.GetProperty("HeldVersion").GetString());
        Assert.Empty(Directory.GetFileSystemEntries(downloads));
        Assert.False(File.Exists(Path.Combine(folder.Path, "errors.log")));
    }
}
#endif
