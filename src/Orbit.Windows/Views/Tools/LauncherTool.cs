using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using Orbit.Core.Tools;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Views.Tools;

/// <summary>Apps and shortcuts the user pinned. Click one to open it.</summary>
internal sealed class LauncherTool : IslandView
{
    private readonly StackPanel _apps = new();
    private readonly TextBlock _status = ToolUi.Status();
    private HashSet<string>? _found;
    private int _look;

    public LauncherTool()
    {
        var add = Ui.Button("Add apps…", Add, "Link");
        add.ToolTip = "Choose apps or shortcuts, such as those in the Start menu";
        var top = Ui.Row(_status, add);
        top.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(top, Dock.Top);
        var root = new DockPanel();
        root.Children.Add(top);
        root.Children.Add(ToolUi.Scroll(_apps));
        Content = root;
        Host.Launcher.Changed += () => ToolUi.Redraw(_apps, Draw);
    }

    private static string Summary => Host.Launcher.Items.Count == 0
        ? "Pin the apps you use most, then open them here or from search."
        : "Click an app to open it.";

    public override void Shown()
    {
        ToolUi.Say(_status, Summary);
        ToolUi.Redraw(_apps, Draw);
        Look();
    }

    /// <summary>Checks which apps are still there, then fills in their icons.</summary>
    private async void Look()
    {
        var look = ++_look;
        var found = await AppLauncher.FindAsync([.. Host.Launcher.Items]);
        if (look != _look) return; // A newer look has started.
        _found = found;
        ToolUi.Redraw(_apps, Draw);
    }

    private void Draw()
    {
        _apps.Children.Clear();
        var paths = Host.Launcher.Items;
        for (var i = 0; i < paths.Count; i++) _apps.Children.Add(Row(paths[i], i > 0, i < paths.Count - 1));
    }

    private Border Row(string path, bool canRise, bool canFall)
    {
        var name = LauncherList.DisplayName(path);
        var missing = _found?.Contains(path) == false;
        var text = Ui.Text(missing ? name + " (not found)" : name);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        if (missing) text.Foreground = Ui.Brush("SecondaryInk");
        var label = new DockPanel();
        var icon = Icon(path, 20);
        icon.Margin = new Thickness(0, 0, 10, 0);
        label.Children.Add(icon);
        label.Children.Add(text);
        var open = new Button
        {
            Content = label, Style = Ui.Style("Quiet"), ToolTip = path, MinHeight = 30,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(open, "Open " + text.Text);
        open.Click += async (_, _) => await OpenAsync(path, _status, Window.GetWindow(this) as IslandWindow);
        return Ui.Card(Ui.Row(open,
            ToolUi.Enable(Ui.IconButton(Glyphs.MoveUp, $"Move {name} up", () => Host.Launcher.Move(path, -1), 11), canRise),
            ToolUi.Enable(Ui.IconButton(Glyphs.MoveDown, $"Move {name} down", () => Host.Launcher.Move(path, 1), 11), canFall),
            Ui.IconButton(Glyphs.Close, $"Remove {name} from Launcher", () =>
            {
                Host.Launcher.Remove(path);
                ToolUi.Say(_status, $"Removed {name}. The app itself is still on your PC.");
            }, 10)), new Thickness(2, 3, 6, 3));
    }

    internal static FrameworkElement Icon(string path, double size) => AppLauncher.CachedIcon(path) is { } image
        ? new Image { Source = image, Width = size, Height = size }
        : new Grid { Width = size, Children = { Ui.Icon(Glyphs.Launcher, size - 4, accent: true) } };

    /// <summary>Opens a pinned app and closes the panel, or says what went wrong and leaves it open.</summary>
    internal static async Task OpenAsync(string path, TextBlock status, IslandWindow? island)
    {
        ToolUi.Say(status, $"Opening {LauncherList.DisplayName(path)}…");
        var problem = await AppLauncher.OpenAsync(path);
        ToolUi.Say(status, problem ?? "");
        if (problem is null) island?.Collapse(returnFocus: false); // The app that just opened has the keyboard.
    }

    private async void Add()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        var dialog = new OpenFileDialog
        {
            Title = "Pin apps to Orbit’s launcher", Multiselect = true, InitialDirectory = programs,
            Filter = "Apps and shortcuts|" + string.Join(';', LauncherList.Types.Select(t => "*" + t)),
            DereferenceLinks = false, // Keep the shortcut itself, with any options it passes to the app.
        };
        foreach (var folder in new[] { programs, Environment.GetFolderPath(Environment.SpecialFolder.Programs) })
            if (folder.Length > 0) dialog.CustomPlaces.Add(new FileDialogCustomPlace(folder));
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var (allowed, refused) = await AppLauncher.CheckAsync(dialog.FileNames);
        var problem = Host.Launcher.Add(allowed) ?? refused;
        ToolUi.Say(_status, problem ?? Summary);
        Look();
    }
}
