using System.Windows.Controls;
using Orbit.Core.Devices;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Views.Tools;

/// <summary>A tool that shows what Windows says now. It reads only while it can be seen, and never on the page's own thread.</summary>
internal abstract class LiveTool<T> : IslandView where T : class
{
    protected const string Slow = "Windows is taking a while to answer, so this may be out of date.";

    protected LiveTool(Func<T> read, double seconds)
    {
        Feed = new LiveFeed<T>(read, TimeSpan.FromSeconds(seconds), work => Dispatcher.InvokeAsync(work));
        Feed.Changed += Draw;
        Status.TextWrapping = System.Windows.TextWrapping.Wrap;
        Status.MinHeight = 18;
    }

    protected LiveFeed<T> Feed { get; }
    protected TextBlock Status { get; } = ToolUi.Status();

    /// <summary>Shows <see cref="LiveFeed{T}.Latest"/>. Called after each read.</summary>
    protected abstract void Draw();

    public override void Shown()
    {
        Draw();
        Feed.Start();
    }

    public override void Hidden() => Feed.Stop();

    public override void Refresh()
    {
        if (IsVisible) Feed.Tick(); // Orbit hides its window while a full-screen app is running.
    }

    /// <summary>Opens a page of Windows' own settings.</summary>
    protected static Button SettingsLink(string label, string name, string page)
    {
        var link = Ui.Button(label, () => Shell.Open("ms-settings:" + page), "Link");
        System.Windows.Automation.AutomationProperties.SetName(link, name);
        return link;
    }

    /// <summary>A list with nothing to press in it still needs the keyboard, so the arrow keys can scroll it.</summary>
    protected static ScrollViewer Reading(System.Windows.UIElement content, string name)
    {
        var list = ToolUi.Scroll(content);
        list.Focusable = true;
        System.Windows.Automation.AutomationProperties.SetName(list, name);
        return list;
    }

    protected static DockPanel Header(string title, params System.Windows.UIElement[] actions)
    {
        var row = Ui.Row(Ui.Text(title, "Caption"), actions);
        row.MinHeight = 28;
        return row;
    }
}
