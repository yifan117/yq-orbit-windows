using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Views;

public sealed class SettingsView : IslandView
{
    private readonly IslandWindow _island;
    private readonly StackPanel _colours = new() { Orientation = Orientation.Horizontal };
    private readonly OrbitSwitch _startup;
    private readonly OrbitSwitch _clipboard;
    private readonly TextBlock _glassNote = Ui.Text("", "Caption");
    private readonly UpdateSection _updates;
    private readonly UpdateReview _review;
    private readonly StackPanel _settings = new();
    private readonly TextBlock _shortcuts = Ui.Text("", "Caption");

    public SettingsView(IslandWindow island)
    {
        _island = island;
        foreach (var (name, colour) in App.Highlights)
        {
            var dot = new Ellipse { Width = 20, Height = 20, Fill = new SolidColorBrush(colour) };
            var button = new Button { Content = dot, Style = Ui.Style("Quiet"), ToolTip = name, DataContext = name, MinHeight = 30 };
            AutomationProperties.SetName(button, name + " highlight");
            button.Click += (_, _) =>
            {
                Host.Settings.Highlight = name;
                App.ApplyHighlight(name);
                Host.Save();
                Refresh();
            };
            _colours.Children.Add(button);
        }

        _updates = new UpdateSection(ShowReview);
        _review = new UpdateReview(CloseReview);
        var root = _settings;
        root.Children.Add(Ui.Row(Ui.Text("Highlight colour"), _colours));
        root.Children.Add(Switch("Liquid glass", Host.Settings.LiquidGlass, on =>
        {
            Host.Settings.LiquidGlass = on;
            _island.UpdateGlass();
            Refresh();
        }));
        root.Children.Add(_glassNote);
        root.Children.Add(Switch("Open Orbit on hover", Host.Settings.OpenOnHover, on => Host.Settings.OpenOnHover = on));
        root.Children.Add(_startup = Switch("Open Orbit when I sign in to Windows", StartupRegistration.IsEnabled(), StartupRegistration.Set));
        root.Children.Add(_clipboard = Switch("Remember copied text", Host.Settings.ClipboardHistory, Host.SetClipboardHistory));
        root.Children.Add(Switch("24-hour world clocks", Host.Settings.TwentyFourHour, on => Host.Settings.TwentyFourHour = on));
        root.Children.Add(Ui.Row(Ui.Text("Tabs and tools"), Ui.Button("Edit tools and tabs", island.EditTools, "Link")));
        root.Children.Add(_updates);
        _shortcuts.Margin = new Thickness(0, 8, 0, 8);
        root.Children.Add(_shortcuts);

        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        root.Children.Add(Ui.Row(Ui.Text($"Orbit for Windows {version}", "Caption"),
            Ui.Button("Show guide", island.StartGuide, "Link"),
            Ui.Button("Website", () => Shell.Open("https://getorbitmac.com/"), "Link"),
            Ui.Button("Quit Orbit", () => ((App)Application.Current).Quit(), "Link")));
        Content = root;
    }

    public bool InReview => ReferenceEquals(Content, _review);

    /// <summary>Replaces the settings with the release notes until Back or Esc.</summary>
    public void ShowReview()
    {
        if (Host.Updates.Available is null) return;
        Content = _review;
        Refresh();
        Dispatcher.InvokeAsync(_review.FocusBack, System.Windows.Threading.DispatcherPriority.Input);
    }

    public void CloseReview()
    {
        Content = _settings;
        _updates.Refresh();
        Dispatcher.InvokeAsync(_updates.FocusCheck, System.Windows.Threading.DispatcherPriority.Input);
    }

    private static OrbitSwitch Switch(string label, bool on, Action<bool> change)
    {
        var box = new OrbitSwitch(label, value => { change(value); Host.Save(); });
        box.Show(on);
        return box;
    }

    public override void Shown()
    {
        _startup.Show(StartupRegistration.IsEnabled()); // Can change in Task Manager or Windows Settings.
        _clipboard.Show(Host.Settings.ClipboardHistory);
        _shortcuts.Text = _island.ShortcutsAvailable
            ? "Ctrl+Alt+O opens or closes Orbit. Ctrl+Alt+K searches Tools."
            : "Another app is using Ctrl+Alt+O or Ctrl+Alt+K, so that shortcut won’t open Orbit.";
        Refresh();
    }

    public override void Refresh()
    {
        _glassNote.Text = _island.GlassNote;
        _glassNote.Visibility = _glassNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (InReview && Host.Updates.Available is null) CloseReview(); // A later check found it was withdrawn.
        if (InReview) _review.Refresh(); else _updates.Refresh();
        foreach (Button button in _colours.Children)
        {
            var dot = (Ellipse)button.Content;
            dot.Stroke = (string)button.DataContext == Host.Settings.Highlight ? Brushes.White : null;
            dot.StrokeThickness = 2;
        }
    }
}
