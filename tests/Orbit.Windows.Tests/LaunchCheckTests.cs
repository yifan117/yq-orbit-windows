using Orbit.Core.Tests;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Tests;

/// <summary>Checks real links and shortcuts. Nothing is opened, and the only other computer named is this one.</summary>
public sealed class LaunchCheckTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _app;
    private readonly string _script;

    public LaunchCheckTests() => (_app, _script) = (_folder.File("app.exe", "x"), _folder.File("s.bat", "@echo off"));

    public void Dispose() => _folder.Dispose();

    private string At(string name) => Path.Combine(_folder.Path, name);
    private string Share => $@"\\localhost\{_folder.Path[0]}${_folder.Path[2..]}";

    private string Shortcut(string name, string target, string startIn = "", string icon = "")
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var link = shell.CreateShortcut(At(name));
        link.TargetPath = target;
        if (startIn.Length > 0) link.WorkingDirectory = startIn;
        if (icon.Length > 0) link.IconLocation = icon;
        link.Save();
        return At(name);
    }

    private string Web(string name, string address) => _folder.File(name, $"[InternetShortcut]\r\nURL={address}\r\n");

    /// <summary>Windows' shortcut readers need the same kind of thread the app gives them.</summary>
    private static void OnLauncherThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { test(); } catch (Exception e) { failure = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new AggregateException(failure);
    }

    private static void Refused(string path)
    {
        var result = LaunchCheck.Check(path);
        Assert.True(result.Problem is not null && !result.Icon, path + " was allowed");
    }

    [Fact]
    public void AppsAndOrdinaryShortcutsAreAllowed() => OnLauncherThread(() =>
    {
        string[] allowed =
        [
            _app, Shortcut("App.lnk", _app), Shortcut("Variable.lnk", @"%windir%\notepad.exe"),
            Web("Site.url", "https://example.com/"), Web("Game.url", "steam://rungameid/10"),
        ];
        foreach (var path in allowed) Assert.Null(LaunchCheck.Check(path).Problem);
        // Reading a web shortcut's icon could contact wherever its file says.
        Assert.False(LaunchCheck.Check(At("Site.url")).Icon);
    });

    [Fact]
    public void ShortcutsToScriptsAndOtherComputersAreRefused() => OnLauncherThread(() =>
    {
        Refused(Shortcut("Script.lnk", _script));
        Refused(Shortcut("Folder.lnk", _folder.Path));
        Refused(Shortcut("FarApp.lnk", Share + @"\app.exe"));
        Refused(Shortcut("FarFolder.lnk", _app, startIn: Share));
        Refused(Web("Script.url", new Uri(_script).AbsoluteUri));
        Refused(Web("Path.url", _script));
        Refused(Web("Prefixed.url", "url:" + new Uri(_script).AbsoluteUri));
        // The app is fine, but its icon isn't read from another computer.
        Assert.Equal(new LaunchCheck.Result(null), LaunchCheck.Check(Shortcut("FarIcon.lnk", _app, icon: Share + @"\i.ico,0")));
    });

    [Fact]
    public void LinksCannotHideAScriptOrAnotherComputer() => OnLauncherThread(() =>
    {
        File.CreateSymbolicLink(At("Swapped.exe"), _script);
        File.CreateSymbolicLink(At("Good.exe"), _app);
        Directory.CreateSymbolicLink(At("far"), Share);
        try
        {
            Refused(At("Swapped.exe"));
            Refused(At(@"far\app.exe"));
            Refused(Shortcut("Through.lnk", At("Swapped.exe")));
            Assert.Null(LaunchCheck.Check(At("Good.exe")).Problem);
        }
        finally { Directory.Delete(At("far")); }
    });

    [Fact]
    public void MissingTargetsAreExplained() => OnLauncherThread(() =>
    {
        var link = Shortcut("Old.lnk", _app);
        File.Delete(_app);
        Assert.True(LaunchCheck.Check(link).Missing);
        Assert.True(LaunchCheck.Check(_app).Missing);
    });
}
