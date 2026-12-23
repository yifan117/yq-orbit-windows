using System.Windows;
using System.Windows.Controls;
using Orbit.Core.Devices;

namespace Orbit.Windows.Views.Tools;

/// <summary>How busy the PC is, once a second while the page is open.</summary>
internal sealed class StatsTool : LiveTool<SystemReading>
{
    private readonly Row _cpu = new("Processor", true), _memory = new("Memory", true), _disk = new("Disk", false),
        _space = new("Space on the Windows drive", true), _network = new("Network", false), _battery = new("Battery", true);
    private SystemReading? _before;

    public StatsTool(ISystemReader system) : base(system.Read, 1)
    {
        var page = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        foreach (var row in new[] { _cpu, _memory, _disk, _space, _network, _battery }) page.Children.Add(row);
        _battery.Visibility = Visibility.Collapsed;
        var root = new DockPanel();
        DockPanel.SetDock(Status, Dock.Bottom);
        root.Children.Add(Status);
        root.Children.Add(Reading(page, "System stats"));
        Content = root;
    }

    protected override void Draw()
    {
        var now = Feed.Latest;
        ToolUi.Say(Status, Feed.Slow ? Slow : Feed.Failed ? "Orbit can’t read these figures right now. It will keep trying."
            : "Updates once a second while this page is open.");
        if (now is null || ReferenceEquals(now, _before)) return;
        var use = SystemUse.Between(_before, now);
        _before = now;

        _cpu.Show(use.Cpu is { } cpu ? $"{cpu:0}%" : null, use.Cpu);
        _memory.Show(now.Memory is { } m ? $"{ByteText.Size(m.Used)} of {ByteText.Size(m.Total)}" : null, now.Memory is { Total: > 0 } part ? 100.0 * part.Used / part.Total : null);
        _disk.Show(use.Disk is { } disk ? $"Read {ByteText.Rate(disk.In)} · Write {ByteText.Rate(disk.Out)}" : null);
        _space.Show(now.Space is { } s ? $"{ByteText.Size(s.Free)} free of {ByteText.Size(s.Total)}" : null, now.Space is { Total: > 0 } space ? 100.0 * (space.Total - Math.Min(space.Free, space.Total)) / space.Total : null);
        _network.Show(now.Network is { Count: 0 } ? "Not connected" : use.Network is { } net ? $"Down {ByteText.Rate(net.In)} · Up {ByteText.Rate(net.Out)}" : null);
        _battery.Visibility = now.Battery is null ? Visibility.Collapsed : Visibility.Visible;
        if (now.Battery is { } battery) _battery.Show($"{battery.Level} · {battery.State}", battery.Percent);
    }

    private sealed class Row : Border
    {
        private readonly TextBlock _value = Ui.Text("—");
        private readonly ProgressBar? _bar;

        public Row(string name, bool bar)
        {
            _value.FontWeight = FontWeights.SemiBold;
            System.Windows.Documents.Typography.SetNumeralAlignment(_value, FontNumeralAlignment.Tabular);
            var content = new StackPanel();
            content.Children.Add(Ui.Row(Ui.Text(name), _value));
            if (bar)
            {
                _bar = new ProgressBar { Style = Ui.Style("Meter"), Maximum = 100, Height = 4, Margin = new Thickness(0, 5, 0, 1) };
                System.Windows.Automation.AutomationProperties.SetName(_bar, name);
                content.Children.Add(_bar);
            }
            Child = content;
            Background = Ui.Brush("Card");
            CornerRadius = new CornerRadius(10);
            Padding = new Thickness(12, 6, 12, 6);
            Margin = new Thickness(0, 0, 0, 5);
        }

        /// <param name="value">Null when Windows didn't say, which is shown as a dash and never as zero.</param>
        public void Show(string? value, double? percent = null)
        {
            _value.Text = value ?? "—";
            if (_bar is null) return;
            _bar.Value = percent ?? 0;
            _bar.Visibility = percent is null ? Visibility.Hidden : Visibility.Visible;
        }
    }
}
