using System.Windows;
using System.Windows.Media;
using Orbit.Windows.Platform;
using WinForms = System.Windows.Forms;

namespace Orbit.Windows;

public partial class App : Application
{
    private const string InstanceName = "YQSoftwareSolutions.Orbit.Windows";
    private Mutex? _instance;
    private EventWaitHandle? _wake;
    private EventWaitHandle? _quit;
    private WinForms.NotifyIcon? _tray;
    private IslandWindow? _island;

    /// <summary>Setup or uninstall asked Orbit to quit, so it mustn't start another setup on its way out.</summary>
    public bool QuittingForSetup { get; private set; }

    public static OrbitHost Host { get; internal set; } = null!;

    public static readonly IReadOnlyDictionary<string, Color> Highlights = new Dictionary<string, Color>
    {
        ["Peach"] = Color.FromRgb(0xFF, 0xB5, 0x7D),
        ["Lilac"] = Color.FromRgb(0xC9, 0xB3, 0xFF),
        ["Mint"] = Color.FromRgb(0x7A, 0xEB, 0xC2),
        ["Blue"] = Color.FromRgb(0x82, 0xC7, 0xFF),
    };

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

#if DEBUG
        if (e.Args is ["--snapshots", var folder])
        {
            await Snapshots.RunAsync(this, folder);
            Shutdown();
            return;
        }
#endif

        // One Orbit per user session. A second launch asks the first to open instead.
        _instance = new Mutex(true, InstanceName, out var first);
        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Open");
        if (!first)
        {
            _wake.Set();
            Shutdown();
            return;
        }

        // Setup uses this to close Orbit before it replaces or removes the program. See installer/orbit.iss.
        _quit = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Quit");

        Host = new OrbitHost(Dispatcher);
        ApplyHighlight(Host.Settings.Highlight);
        Host.Notify += (title, body) => _tray?.ShowBalloonTip(4000, title, body, WinForms.ToolTipIcon.None);

        _island = new IslandWindow();
        _island.Show();
        CreateTray();
        if (Host.Settings.Unread)
            _tray?.ShowBalloonTip(8000, "Orbit couldn’t open your settings", "They’re safe, but another program may be using the file. Changes won’t be saved until you quit Orbit and open it again.", WinForms.ToolTipIcon.Warning);

        var background = e.Args.Contains("--background");
        if (!background) _island.Expand(Host.Settings.ShowGuide ? null : IslandTab.Music);

        ThreadPool.RegisterWaitForSingleObject(_wake, (_, _) => Dispatcher.InvokeAsync(() => _island?.Expand(null)), null, -1, false);
        ThreadPool.RegisterWaitForSingleObject(_quit, (_, _) => Dispatcher.InvokeAsync(() => { QuittingForSetup = true; Quit(); }), null, -1, true);
        DispatcherUnhandledException += (_, args) =>
        {
            // Keep the island running; a failed refresh shouldn't take the app down.
            ErrorLog.Write(args.Exception);
            args.Handled = true;
        };

        SessionEnding += (_, _) => Host.Updates.SessionEnding();
        await Host.StartAsync();
    }

    public static void ApplyHighlight(string name)
    {
        var colour = Highlights.TryGetValue(name, out var c) ? c : Highlights["Peach"];
        var accent = new SolidColorBrush(colour);
        accent.Freeze();
        var soft = new SolidColorBrush(Color.FromArgb(0x2E, colour.R, colour.G, colour.B));
        soft.Freeze();
        Current.Resources["Accent"] = accent;
        Current.Resources["AccentSoft"] = soft;
    }

    private void CreateTray()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open Orbit", null, (_, _) => _island?.Expand(null));
        var awake = new WinForms.ToolStripMenuItem("Keep awake");
        awake.Click += (_, _) =>
        {
            if (Host.Awake.Session is null) Host.Awake.Start(Core.Awake.DurationChoice.Indefinite, Host.Settings.KeepDisplayOn);
            else Host.Awake.Stop();
        };
        var focus = new WinForms.ToolStripMenuItem("Start focus");
        focus.Click += (_, _) => Host.Timer.Toggle();
        menu.Items.Add(awake);
        menu.Items.Add(focus);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        var update = menu.Items.Add("Review update", null, (_, _) => _island?.ReviewUpdate());
        var dock = menu.Items.Add("Return to the top", null, (_, _) => _island?.ReturnToTop());
        menu.Items.Add("Settings", null, (_, _) => _island?.Expand(IslandTab.Settings));
        menu.Items.Add("Quit Orbit", null, (_, _) => Quit());
        menu.Opening += (_, _) =>
        {
            update.Visible = Host.Updates.HasNews;
            dock.Visible = _island?.IsDocked == false;
            awake.Checked = Host.Awake.Session is not null;
            focus.Text = Host.Timer.Running ? "Pause timer" : Host.Timer.Paused ? "Resume timer" : "Start focus";
        };

        var iconStream = GetResourceStream(new Uri("pack://application:,,,/Assets/Orbit.ico"))?.Stream;
        _tray = new WinForms.NotifyIcon
        {
            Text = "Orbit",
            Icon = iconStream is null ? System.Drawing.SystemIcons.Application : new System.Drawing.Icon(iconStream),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left) _island?.Toggle();
        };
    }

    public void Quit()
    {
        _island?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        if (Host is not null) Host.Dispose();
        _wake?.Dispose();
        _quit?.Dispose();
        _instance?.Dispose();
        if (QuittingForSetup) Host?.Updates.SessionEnding(); // Drops a waiting update, which would undo an uninstall.
        Host?.Updates.InstallIfWaiting();
        base.OnExit(e);
    }
}
