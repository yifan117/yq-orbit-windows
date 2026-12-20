using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Orbit.Windows.Views.Tools;

/// <summary>Pieces shared by search, the launcher, snippets and the tool editor.</summary>
internal static class ToolUi
{
    /// <summary>A text box with a hint that disappears as soon as there is text.</summary>
    public static Grid Field(TextBox box, string name, string hint, double leftInset = 10)
    {
        box.Style = Ui.Style("Field");
        box.FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        box.FontSize = 13;
        box.Padding = new Thickness(leftInset / 2, 4, 4, 4); // The style applies its padding twice, around the text and its scroller.
        AutomationProperties.SetName(box, name);
        var label = Ui.Text(hint, "Caption", 13);
        label.IsHitTestVisible = false;
        label.TextWrapping = TextWrapping.NoWrap;
        label.Margin = new Thickness(leftInset + 3, 9, 0, 0);
        label.VerticalAlignment = VerticalAlignment.Top;
        box.TextChanged += (_, _) => label.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var grid = new Grid();
        grid.Children.Add(box);
        grid.Children.Add(label);
        return grid;
    }

    public static TextBlock Status()
    {
        var text = Ui.Text("", "Caption");
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.TextWrapping = TextWrapping.NoWrap;
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        return text;
    }

    /// <summary>Shows a message and has a screen reader read it out.</summary>
    public static void Say(TextBlock status, string text)
    {
        if (status.Text == text) return;
        status.Text = text;
        if (text.Length == 0 || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        UIElementAutomationPeer.CreatePeerForElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public static ScrollViewer Scroll(UIElement content) =>
        new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content, Focusable = false };

    public static Button Enable(Button button, bool enabled)
    {
        button.IsEnabled = enabled;
        return button;
    }

    /// <summary>Redraws a list without losing the keyboard's place: back to the same button, or the nearest one that still works.</summary>
    public static void Redraw(Panel panel, Action draw)
    {
        var before = panel.IsKeyboardFocusWithin ? Buttons(panel) : [];
        var at = before.FindIndex(b => b.IsKeyboardFocused);
        var name = at < 0 ? "" : AutomationProperties.GetName(before[at]);
        draw();
        if (at < 0) return;
        panel.UpdateLayout();
        var after = Buttons(panel);
        var next = after.Find(b => b.IsEnabled && AutomationProperties.GetName(b) == name)
            ?? after.Where(b => b.IsEnabled).MinBy(b => Math.Abs(after.IndexOf(b) - at));
        next?.Focus();
    }

    private static List<Button> Buttons(DependencyObject parent)
    {
        var found = new List<Button>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button button) found.Add(button); else found.AddRange(Buttons(child));
        }
        return found;
    }
}
