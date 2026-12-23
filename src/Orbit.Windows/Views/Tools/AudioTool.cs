using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Orbit.Core.Devices;
using Orbit.Windows.Platform;

namespace Orbit.Windows.Views.Tools;

/// <summary>Volume and mute for each speaker and microphone. Windows' own settings choose which one is used.</summary>
internal sealed class AudioTool : LiveTool<AudioReading>
{
    private readonly IAudioDevices _audio;
    private readonly StackPanel _outputs = new(), _inputs = new();
    private readonly TextBlock _noOutputs = Ui.Text("No speakers or headphones are connected.", "Caption");
    private readonly TextBlock _noInputs = Ui.Text("No microphones are connected.", "Caption");
    private readonly Button _choose, _muteAll;
    private readonly Dictionary<string, Row> _rows = [];
    private string? _asked;

    public AudioTool(IAudioDevices audio) : base(audio.Read, 1)
    {
        _audio = audio;
        _choose = SettingsLink("Choose in Windows", "Choose the output in Windows Settings", "sound");
        _muteAll = Ui.Button("Mute all", MuteAll, "Link");
        AutomationProperties.SetName(_muteAll, "Mute all microphones");
        var page = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        page.Children.Add(Header("Output", _choose));
        page.Children.Add(_noOutputs);
        page.Children.Add(_outputs);
        page.Children.Add(Header("Microphones", _muteAll, SettingsLink("Choose in Windows", "Choose the microphone in Windows Settings", "sound")));
        page.Children.Add(_noInputs);
        page.Children.Add(_inputs);
        var root = new DockPanel();
        DockPanel.SetDock(Status, Dock.Bottom);
        root.Children.Add(Status);
        root.Children.Add(ToolUi.Scroll(page));
        Content = root;
    }

    public override void Shown()
    {
        _asked = null;
        base.Shown();
    }

    protected override void Draw()
    {
        var reading = Feed.Latest;
        // While a slider is moving, what was read is already old. Another reading follows the change.
        if (reading is not null && !Feed.Changing)
        {
            var focused = IsKeyboardFocusWithin ? Keyboard.FocusedElement as UIElement : null;
            Fill(_outputs, reading.Of(input: false));
            Fill(_inputs, reading.Of(input: true));
            foreach (var gone in _rows.Keys.Except(reading.Devices.Select(Key)).ToList()) _rows.Remove(gone);
            _muteAll.IsEnabled = reading.Devices.Any(d => d is { Input: true, Muted: false });
            // Moving a row takes the keyboard from it.
            if (focused is { IsKeyboardFocused: false } or { IsVisible: false } or { IsEnabled: false }) (focused is { IsVisible: true, IsEnabled: true } ? focused : _choose).Focus();
        }
        _outputs.Visibility = _inputs.Visibility = reading is null ? Visibility.Collapsed : Visibility.Visible;
        _noOutputs.Visibility = reading is not null && _outputs.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _noInputs.Visibility = reading is not null && _inputs.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolUi.Say(Status, Feed.Slow ? Slow : Feed.Failed ? "Orbit can’t read your sound devices right now. It will keep trying."
            : Feed.Problem.Length > 0 ? Feed.Problem : reading is null ? "" : Result(reading));
    }

    /// <summary>Says what a mute button did, from what Windows says and not from what was asked.</summary>
    private string Result(AudioReading reading)
    {
        if (reading.EveryMicrophoneMuted) return "Every microphone is muted.";
        return reading.Devices.FirstOrDefault(d => Key(d) == _asked) is { Muted: { } muted } device ? $"{device.Name} is {(muted ? "muted" : "on")}." : "";
    }

    private static string Key(AudioDevice device) => device.Id;

    private void Fill(StackPanel panel, List<AudioDevice> devices)
    {
        var rows = devices.Select(d =>
        {
            if (!_rows.TryGetValue(Key(d), out var row)) _rows[Key(d)] = row = new Row(d, SetVolume, SetMuted);
            row.Show(d);
            return row;
        }).ToList();
        if (panel.Children.Cast<UIElement>().SequenceEqual(rows)) return;
        panel.Children.Clear();
        foreach (var row in rows) panel.Children.Add(row);
    }

    private void SetVolume(AudioDevice device, double level) =>
        Feed.Do("volume:" + device.Id, () => _audio.SetVolume(device.Id, level), $"Couldn’t change the volume of {device.Name}.");

    private void SetMuted(AudioDevice device, bool muted)
    {
        _asked = Key(device);
        Feed.Do("mute:" + device.Id, () => _audio.SetMuted(device.Id, muted), $"Couldn’t {(muted ? "mute" : "unmute")} {device.Name}.");
    }

    private void MuteAll()
    {
        foreach (var device in Feed.Latest?.Of(input: true) ?? [])
        {
            if (device.Muted == false) SetMuted(device, true);
        }
    }

    private sealed class Row : Border
    {
        private readonly TextBlock _name = Ui.Text(""), _use = Ui.Text("", "Caption", 11), _percent = Ui.Text("", "Caption"), _icon;
        private readonly Slider _slider = new() { Maximum = 1, SmallChange = 0.02, LargeChange = 0.1, Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _fixed = Ui.Text("Use its own volume control", "Caption");
        private readonly Button _mute;
        private AudioDevice _device;
        private bool _showing;

        public Row(AudioDevice device, Action<AudioDevice, double> setVolume, Action<AudioDevice, bool> setMuted)
        {
            _device = device;
            _mute = Ui.IconButton("", "", () => setMuted(_device, _device.Muted != true));
            _icon = (TextBlock)_mute.Content;
            _name.TextTrimming = TextTrimming.CharacterEllipsis;
            _name.TextWrapping = TextWrapping.NoWrap;
            _percent.Width = 38;
            _percent.TextAlignment = TextAlignment.Right;
            _fixed.Margin = new Thickness(10, 0, 0, 0);
            _slider.ValueChanged += (_, e) =>
            {
                _percent.Text = $"{e.NewValue * 100:0}%";
                if (!_showing) setVolume(_device, e.NewValue);
            };
            var words = new StackPanel { Width = 200, VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(_name);
            words.Children.Add(_use);
            var level = new Grid();
            level.Children.Add(_slider);
            level.Children.Add(_fixed);
            var row = Ui.Row(level, _percent, _mute);
            DockPanel.SetDock(words, Dock.Left);
            row.Children.Insert(0, words);
            row.MinHeight = 34;
            Child = row;
            Background = Ui.Brush("Card");
            CornerRadius = new CornerRadius(10);
            Padding = new Thickness(12, 4, 6, 4);
            Margin = new Thickness(0, 0, 0, 5);
        }

        public void Show(AudioDevice device)
        {
            _device = device;
            _name.Text = device.Name;
            _name.ToolTip = device.Name;
            _use.Text = device.Default ? "Default" : device.ForCalls ? "Default for calls" : "";
            _use.Visibility = _use.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            var adjustable = device.Volume is not null;
            _slider.Visibility = _percent.Visibility = adjustable ? Visibility.Visible : Visibility.Collapsed;
            _fixed.Visibility = adjustable ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(_slider, device.Name + " volume");
            if (device.Volume is { } volume && !_slider.IsMouseCaptureWithin)
            {
                _showing = true;
                _slider.Value = volume;
                _percent.Text = $"{volume * 100:0}%";
                _showing = false;
            }

            _mute.Visibility = device.Muted is null ? Visibility.Hidden : Visibility.Visible;
            var muted = device.Muted == true;
            _icon.Text = device.Input ? muted ? Glyphs.MicrophoneOff : Glyphs.Microphone : muted ? Glyphs.Mute : Glyphs.Volume;
            if (muted) _icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent"); else _icon.ClearValue(TextBlock.ForegroundProperty);
            var action = (muted ? "Unmute " : "Mute ") + device.Name;
            _mute.ToolTip = action;
            AutomationProperties.SetName(_mute, action);
        }
    }
}
