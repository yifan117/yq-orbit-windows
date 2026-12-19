using System.Windows.Controls;

namespace Orbit.Windows;

/// <summary>
/// An on/off switch that reports every change the user makes. Screen readers flip a CheckBox
/// without raising Click, so this listens for the state change instead.
/// </summary>
internal sealed class OrbitSwitch : CheckBox
{
    private bool _showing;

    public OrbitSwitch(string label, Action<bool> changed)
    {
        Style = Ui.Style("Switch");
        Content = label;
        Checked += (_, _) => { if (!_showing) changed(true); };
        Unchecked += (_, _) => { if (!_showing) changed(false); };
    }

    /// <summary>Displays the current setting without treating it as a change.</summary>
    public void Show(bool on)
    {
        _showing = true;
        IsChecked = on;
        _showing = false;
    }
}
