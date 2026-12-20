using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Orbit.Windows.Views;

/// <summary>Three short steps for someone new to Orbit. Every choice starts as it's already set, which is off.</summary>
public sealed class GuideView : IslandView
{
    public const int Steps = 3;

    private readonly IslandWindow _island;
    private readonly TextBlock _heading = Ui.Text("", "Heading", 20);
    private readonly ContentControl _body = new() { MinHeight = 236, Focusable = false, Margin = new Thickness(0, 10, 0, 12) };
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _back;
    private readonly Button _next;
    private int _step = 1;

    public GuideView(IslandWindow island, Action finished)
    {
        _island = island;
        _back = Ui.Button("Back", () => Go(_step - 1));
        _next = Ui.Button("Next", () => { if (_step < Steps) Go(_step + 1); else finished(); }, "Primary");
        _back.Margin = new Thickness(0, 0, 8, 0);
        _next.MinWidth = _back.MinWidth = 76;
        for (var i = 0; i < Steps; i++) _dots.Children.Add(new Ellipse { Width = 6, Height = 6, Margin = new Thickness(3, 0, 3, 0) });
        AutomationProperties.SetHeadingLevel(_heading, AutomationHeadingLevel.Level1);
        AutomationProperties.SetLiveSetting(_heading, AutomationLiveSetting.Polite);

        // Equal sides keep the dots centred whether or not Back is showing.
        var footer = new Grid();
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var skip = Ui.Button("Skip guide", finished, "Link");
        skip.HorizontalAlignment = HorizontalAlignment.Left;
        var move = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        move.Children.Add(_back);
        move.Children.Add(_next);
        Grid.SetColumn(_dots, 1);
        Grid.SetColumn(move, 2);
        footer.Children.Add(skip);
        footer.Children.Add(_dots);
        footer.Children.Add(move);

        var page = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        page.Children.Add(_heading);
        page.Children.Add(_body);
        page.Children.Add(footer);
        Content = page;
    }

    public override void Shown() => Go(_step);

    public void Go(int step)
    {
        _step = Math.Clamp(step, 1, Steps);
        (_heading.Text, _body.Content) = _step switch
        {
            1 => ("Welcome to Orbit", Place()),
            2 => ("Open it from anywhere", Shortcuts()),
            _ => ("Turn on what you want", Choices()),
        };
        AutomationProperties.SetName(_heading, $"{_heading.Text}, step {_step} of {Steps}");
        for (var i = 0; i < Steps; i++)
            ((Ellipse)_dots.Children[i]).SetResourceReference(Shape.FillProperty, i == _step - 1 ? "Accent" : "CardHover");
        _back.Visibility = _step > 1 ? Visibility.Visible : Visibility.Hidden;
        _next.Content = _step < Steps ? "Next" : "Done";
        // A page that has only just been added can't take the keyboard until it's laid out.
        Dispatcher.InvokeAsync(() =>
        {
            _next.Focus();
            UIElementAutomationPeer.CreatePeerForElement(_heading)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }, DispatcherPriority.Input);
    }

    private static StackPanel Place()
    {
        var pictures = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        pictures.ColumnDefinitions.Add(new ColumnDefinition());
        pictures.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        pictures.ColumnDefinitions.Add(new ColumnDefinition());
        var notch = Picture(floating: false, "Click the notch to open Orbit.");
        var pill = Picture(floating: true, "Drag it away and it becomes a pill you can leave anywhere.");
        Grid.SetColumn(pill, 2);
        pictures.Children.Add(notch);
        pictures.Children.Add(pill);
        return Stack(Caption("Music, files, timers and small tools, in a notch at the top of your screen. It hides while a full-screen app is running."),
            pictures);
    }

    /// <summary>A small screen showing where Orbit sits.</summary>
    private static StackPanel Picture(bool floating, string caption)
    {
        var island = new Border
        {
            Width = 58, Height = 13, Background = Ui.Brush("Island"), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, BorderBrush = Ui.Brush("CardHover"), BorderThickness = new Thickness(floating ? 1 : 0),
            CornerRadius = floating ? new CornerRadius(6.5) : new CornerRadius(0, 0, 6, 6), Margin = floating ? new Thickness(96, 58, 0, 0) : default,
        };
        var light = new Ellipse { Width = 5, Height = 5, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 6, 0) };
        light.SetResourceReference(Shape.FillProperty, "Accent");
        island.Child = light;
        var screen = new Border { Height = 112, CornerRadius = new CornerRadius(10), Child = island };
        screen.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
        var text = Caption(caption);
        text.Margin = new Thickness(2, 8, 2, 0);
        return Stack(screen, text);
    }

    private StackPanel Shortcuts()
    {
        var page = Stack(Caption("These work in any app. Try the first one now, then press it again to come back."));
        page.Children.Add(Shortcut("Open or close Orbit", "Ctrl", "Alt", "O"));
        page.Children.Add(Shortcut("Search Tools", "Ctrl", "Alt", "K"));
        page.Children.Add(Shortcut("Close Orbit, or go back from a tool", "Esc"));
        ((FrameworkElement)page.Children[1]).Margin = new Thickness(0, 14, 0, 5);
        page.Children.Add(Caption(_island.ShortcutsAvailable
            ? "Orbit also has an icon beside the clock, with the same menu as the panel."
            : "Another app is using Ctrl+Alt+O or Ctrl+Alt+K, so that shortcut won’t open Orbit. The icon beside the clock always works."));
        ((FrameworkElement)page.Children[^1]).Margin = new Thickness(0, 9, 0, 0);
        return page;
    }

    private static Border Shortcut(string does, params string[] keys)
    {
        var caps = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var key in keys)
            caps.Children.Add(new Border
            {
                Background = Ui.Brush("CardHover"), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 3, 8, 4), Margin = new Thickness(4, 0, 0, 0),
                Child = new UnreadText { Text = key, FontSize = 12, FontWeight = FontWeights.SemiBold },
            });
        var label = Ui.Text(does);
        AutomationProperties.SetName(label, $"{does}: {string.Join('+', keys)}");
        return Ui.Card(Ui.Row(label, caps));
    }

    private static StackPanel Choices() => Stack(
        Caption("Everything here is off until you turn it on. Change it later in Settings and AI usage."),
        Choice("Remember copied text", "Kept in memory and cleared when you quit. Skips copies that password managers mark as private.",
            Host.Settings.ClipboardHistory, Host.SetClipboardHistory),
        Choice("Check my ChatGPT allowance", "Runs the Codex program already on this PC, which contacts OpenAI.",
            Host.Settings.CheckChatGPT, on => Host.Settings.CheckChatGPT = on),
        Choice("Check my Claude allowance", "Runs the Claude Code program already on this PC, which contacts Anthropic.",
            Host.Settings.CheckClaude, on => Host.Settings.CheckClaude = on),
        Choice("Estimate token costs", "Reads Codex and Claude Code logs on this PC. Nothing is uploaded.",
            Host.Settings.LocalUsageHistory, on => Host.Settings.LocalUsageHistory = on),
        Choice("Check for updates daily", "Asks GitHub once a day. Nothing about you is sent.",
            Host.Settings.CheckForUpdates, Host.Updates.SetDailyChecks));

    private static StackPanel Choice(string label, string detail, bool on, Action<bool> change)
    {
        var box = new OrbitSwitch(label, value => { change(value); Host.Save(); });
        box.Show(on);
        AutomationProperties.SetHelpText(box, detail);
        var caption = Caption(detail);
        caption.Margin = new Thickness(0, -3, 60, 2);
        return Stack(box, caption);
    }

    private static TextBlock Caption(string text) => Ui.Text(text, "Caption");

    private static StackPanel Stack(params UIElement[] items)
    {
        var stack = new StackPanel();
        foreach (var item in items) stack.Children.Add(item);
        return stack;
    }

    /// <summary>Text a screen reader skips because the label beside it already says the same thing.</summary>
    private sealed class UnreadText : TextBlock
    {
        protected override AutomationPeer? OnCreateAutomationPeer() => null;
    }
}
