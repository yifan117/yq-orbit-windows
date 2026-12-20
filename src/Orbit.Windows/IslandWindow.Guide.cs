using System.Windows;
using System.Windows.Threading;
using Orbit.Windows.Views;

namespace Orbit.Windows;

/// <summary>The first-run guide takes the place of the tabs until it's finished or skipped.</summary>
public partial class IslandWindow
{
    private GuideView? _guide;

    /// <summary>Opens the guide, also for someone who wants to see it again.</summary>
    public void StartGuide()
    {
        App.Host.Settings.ShowGuide = true;
        _guide = null;
        Expand(null);
    }

    /// <summary>Returns to the same step if Orbit was closed partway, such as when trying its shortcut.</summary>
    private void OpenGuide()
    {
        _guide ??= new GuideView(this, FinishGuide);
        if (ReferenceEquals(Page.Content, _guide)) return;
        (Page.Content as IslandView)?.Hidden();
        _guide.Shown(); // Fills in the step, so the page is laid out once at its full height.
        ChangePage(_guide, forwards: true, tabs: false);
    }

    private void FinishGuide()
    {
        EndGuide();
        Expand(null);
        // The tabs can't take the keyboard until they're laid out again.
        Dispatcher.InvokeAsync(() => _tabButtons.Values.FirstOrDefault(tab => tab.IsChecked == true)?.Focus(), DispatcherPriority.Input);
    }

    private void SkipGuide()
    {
        EndGuide();
        Collapse();
    }

    private void EndGuide()
    {
        App.Host.Settings.ShowGuide = false;
        App.Host.Save();
        _guide = null;
    }
}
