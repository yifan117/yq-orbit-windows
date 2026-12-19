using System.Windows.Controls;

namespace Orbit.Windows;

public enum IslandTab { Music, Shelf, Focus, Awake, Usage, Tools, Settings }

/// <summary>A page in the expanded island. Pages are created once and only updated while shown.</summary>
public abstract class IslandView : UserControl
{
    protected static OrbitHost Host => App.Host;

    /// <summary>Called when the page opens.</summary>
    public virtual void Shown() => Refresh();

    /// <summary>Called when the page or the island closes. Stop any work that only matters on screen.</summary>
    public virtual void Hidden() { }

    /// <summary>Called once a second and whenever shared state changes, while shown.</summary>
    public virtual void Refresh() { }
}
