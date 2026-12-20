using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Views;

/// <summary>The update rows in Settings: what is known, and how often to look.</summary>
internal sealed class UpdateSection : StackPanel
{
    private static UpdateService Updates => App.Host.Updates;

    private readonly TextBlock _status = UpdateText.Line();
    private readonly Button _check = Ui.Button("Check now", () => _ = Updates.CheckNowAsync(), "Link");
    private readonly Button _review;
    private readonly OrbitSwitch _daily = new("Check for updates daily", on => Updates.SetDailyChecks(on));
    private readonly OrbitSwitch _install = new("Install updates when Orbit quits", on => Updates.SetInstallOnQuit(on));

    public UpdateSection(Action review)
    {
        _review = Ui.Button("Review", review, "Link");
        AutomationProperties.SetName(_review, "Review update");
        _daily.ToolTip = "Asks GitHub once a day. Nothing about you is sent.";
        Children.Add(_daily);
        Children.Add(_install);
        Children.Add(Ui.Row(_status, _check, _review));
    }

    /// <summary>Keeps the keyboard in place after the notes close.</summary>
    public void FocusCheck() => (_review.IsVisible ? _review : _check).Focus();

    public void Refresh()
    {
        _daily.Show(App.Host.Settings.CheckForUpdates);
        _install.Show(App.Host.Settings.InstallUpdatesOnQuit);
        _install.Visibility = Updates.CanInstallUpdates ? Visibility.Visible : Visibility.Collapsed;
        _review.Visibility = Updates.Available is null ? Visibility.Collapsed : Visibility.Visible;
        _check.IsEnabled = Updates.Phase is UpdatePhase.Idle or UpdatePhase.Ready;
        UpdateText.Say(_status, Describe());
    }

    private static string Describe() => Updates switch
    {
        { Phase: UpdatePhase.Checking } => "Checking for updates…",
        { Phase: UpdatePhase.Downloading } => $"Downloading Orbit {Updates.Available?.Version}…",
        { Problem: { } problem } => problem,
        { Phase: UpdatePhase.Ready, WillInstallOnQuit: true } => $"Orbit {Updates.Available?.Version} installs when you quit.",
        { Available: { } update, IsSkipped: true } => $"You skipped Orbit {update.Version}. {LastChecked()}",
        { Available: { } update } => $"Orbit {update.Version} is available. {LastChecked()}",
        { LastChecked: null } => "Orbit hasn’t checked for updates yet.",
        _ => $"Orbit is up to date. {LastChecked()}",
    };

    private static string LastChecked()
    {
        if (Updates.LastChecked?.ToLocalTime() is not { } at) return "";
        var day = (DateTime.Today - at.Date).Days switch { 0 => "today", 1 => "yesterday", _ => at.ToString("d MMM yyyy", CultureInfo.CurrentCulture) };
        return $"Last checked {day} at {at.ToString("t", CultureInfo.CurrentCulture)}.";
    }
}

/// <summary>What is new in an update, as plain text, and what the user can do about it.</summary>
internal sealed class UpdateReview : DockPanel
{
    private static UpdateService Updates => App.Host.Updates;

    private readonly TextBlock _title = Ui.Text("", "Heading", 15);
    private readonly TextBox _notes = new()
    {
        Style = Ui.Style("Editor"), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont"), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };
    private readonly TextBlock _status = UpdateText.Line();
    private readonly ProgressBar _progress = new() { Style = Ui.Style("Meter"), Maximum = 1, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _main = new() { Style = Ui.Style("Primary") };
    private readonly Button _page = Ui.Button("Release page", OpenPage);
    private readonly Button _onQuit = Ui.Button("Install when I quit", () => Updates.InstallOnQuit(!Updates.WillInstallOnQuit));
    private readonly Button _cancel = Ui.Button("Cancel", () => Updates.CancelDownload());
    private readonly Button _skip = Ui.Button("", () => Updates.Skip(!Updates.IsSkipped));
    private readonly Button _back;

    public UpdateReview(Action back)
    {
        Height = 330;
        _back = Ui.IconButton(Glyphs.Back, "Back to Settings", back, 12);
        AutomationProperties.SetName(_notes, "Release notes");
        AutomationProperties.SetName(_progress, "Download progress");
        _main.Click += async (_, _) =>
        {
            if (!Updates.CanInstall) OpenPage();
            else if (Updates.Phase == UpdatePhase.Idle) await Updates.DownloadAsync();
            else if (await Updates.InstallNowAsync()) ((App)Application.Current).Quit();
        };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-7, 0, 0, 8) };
        header.Children.Add(_back);
        header.Children.Add(_title);
        SetDock(header, Dock.Top);
        Children.Add(header);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var button in new[] { _main, _onQuit, _cancel, _page, _skip })
        {
            button.Margin = new Thickness(0, 0, 6, 0);
            buttons.Children.Add(button);
        }
        var footer = new StackPanel();
        _status.Margin = new Thickness(0, 8, 0, 0);
        footer.Children.Add(_status);
        footer.Children.Add(_progress);
        footer.Children.Add(buttons);
        SetDock(footer, Dock.Bottom);
        Children.Add(footer);
        Children.Add(_notes);
    }

    public void FocusBack() => _back.Focus();

    private static void OpenPage()
    {
        if (Updates.Available is { } update) Shell.Open(update.PageUrl);
    }

    public void Refresh()
    {
        if (Updates.Available is not { } update) return;
        _title.Text = $"Orbit {update.Version}";
        var notes = update.Notes.Length > 0 ? update.Notes : "This release has no notes.";
        if (_notes.Text != notes) _notes.Text = notes;

        var phase = Updates.Phase;
        var waiting = phase is UpdatePhase.Idle or UpdatePhase.Checking;
        _main.Content = !Updates.CanInstall ? "Open release page" : phase == UpdatePhase.Ready ? "Install and reopen" : "Download";
        _main.Visibility = Show(waiting || phase == UpdatePhase.Ready);
        _main.IsEnabled = phase != UpdatePhase.Checking;
        _page.Visibility = Show(waiting && Updates.CanInstall);
        _onQuit.Visibility = Show(phase == UpdatePhase.Ready);
        Ui.Select(_onQuit, Updates.WillInstallOnQuit);
        AutomationProperties.SetItemStatus(_onQuit, Updates.WillInstallOnQuit ? "Selected" : "");
        _cancel.Visibility = _progress.Visibility = Show(phase == UpdatePhase.Downloading);
        _progress.Value = Updates.Progress;
        _skip.Content = Updates.IsSkipped ? "Stop skipping" : "Skip this version";
        _skip.IsEnabled = phase != UpdatePhase.Starting;
        UpdateText.Say(_status, Updates.Problem ?? phase switch
        {
            UpdatePhase.Downloading => "Downloading and checking the update…",
            UpdatePhase.Starting => "Starting the installer…",
            UpdatePhase.Ready when Updates.WillInstallOnQuit => "Checked and ready. It installs when you quit Orbit.",
            UpdatePhase.Ready => "Checked and ready. Your settings stay as they are.",
            _ when Updates.CanInstall => "",
            _ when Updates.IsInstalled => "Download this update from its release page.",
            _ => "Download the new version from its release page, then replace your current copy.",
        });
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}

internal static class UpdateText
{
    /// <summary>A line that screen readers announce when it changes.</summary>
    public static TextBlock Line()
    {
        var text = Ui.Text("", "Caption");
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        return text;
    }

    public static void Say(TextBlock line, string text)
    {
        if (line.Text == text) return;
        line.Text = text;
        line.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (line.IsVisible) UIElementAutomationPeer.CreatePeerForElement(line)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
