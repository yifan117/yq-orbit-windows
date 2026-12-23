using System.Windows;
using System.Windows.Controls;
using Orbit.Core.Devices;

namespace Orbit.Windows.Views.Tools;

/// <summary>Connected Bluetooth devices, and anything else that tells Windows its battery level.</summary>
internal sealed class DevicesTool : LiveTool<DeviceReading>
{
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 10, 0) };
    private DeviceReading? _drawn;

    public DevicesTool(IConnectedDevices devices) : base(devices.Read, 10)
    {
        var root = new DockPanel();
        var header = Header("Connected devices", SettingsLink("Bluetooth settings", "Open Bluetooth settings", "bluetooth"));
        header.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        DockPanel.SetDock(Status, Dock.Bottom);
        root.Children.Add(Status);
        root.Children.Add(Reading(_list, "Connected devices"));
        Content = root;
    }

    protected override void Draw()
    {
        var now = Feed.Latest;
        ToolUi.Say(Status, Feed.Slow ? Slow : Feed.Failed ? "Orbit can’t read your devices right now. It will keep trying."
            : now is null ? "Looking at what’s connected…"
            : now.Devices.Any(d => d.Battery is null) ? "Some devices don’t tell Windows their battery level." : "");
        if (now is null || ReferenceEquals(now, _drawn)) return;
        _drawn = now;
        _list.Children.Clear();
        if (now.Pc is { } pc) _list.Children.Add(Row("This PC", pc.State, pc.Level, pc.Percent));
        foreach (var device in now.Devices)
            _list.Children.Add(Row(device.Name, device.Bluetooth ? "Bluetooth" : "", device.Battery is { } level ? $"{level}%" : "Level unknown", device.Battery));
        if (!now.Devices.Any(d => d.Bluetooth))
            _list.Children.Add(Ui.Text(now.Bluetooth ? "No Bluetooth devices are connected." : "Bluetooth is off, or this PC doesn’t have it.", "Caption"));
    }

    private static Border Row(string name, string about, string level, int? percent)
    {
        var title = Ui.Text(name);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.TextWrapping = TextWrapping.NoWrap;
        title.ToolTip = name;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(title);
        if (about.Length > 0) words.Children.Add(Ui.Text(about, "Caption", 11));
        var value = percent is null ? Ui.Text(level, "Caption") : Ui.Text(level);
        value.Margin = new Thickness(12, 0, 0, 0);
        if (percent is not null) value.FontWeight = FontWeights.SemiBold;
        return Ui.Card(Ui.Row(words, value), new Thickness(12, 6, 12, 6));
    }
}
