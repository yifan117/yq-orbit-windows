using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Orbit.Core;

namespace Orbit.Windows.Views;

/// <summary>Controls whichever app Windows reports as the current media session.</summary>
public sealed class MusicView : IslandView
{
    private readonly TextBlock _source = Ui.Text("", "Caption");
    private readonly TextBlock _title = Ui.Text("", "Heading");
    private readonly TextBlock _artist = Ui.Text("", "Caption");
    private readonly TextBlock _elapsed = Ui.Text("", size: 11);
    private readonly TextBlock _total = Ui.Text("", size: 11);
    private readonly Border _cover = new() { Width = 84, Height = 84, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 16, 0) };
    private readonly Slider _position = new() { Margin = new Thickness(10, 0, 10, 0) };
    private readonly Button _previous, _play, _next;
    private readonly DockPanel _timeline;
    private readonly StackPanel _player = new();
    private readonly TextBlock _empty = Ui.Text("Play something in Spotify, a browser or any app with Windows media controls.", "Caption");
    private bool _updating;
    private bool _seeking;

    public MusicView()
    {
        _title.TextTrimming = _artist.TextTrimming = TextTrimming.CharacterEllipsis;
        _artist.TextWrapping = TextWrapping.NoWrap;
        _previous = Ui.IconButton(Glyphs.Previous, "Previous track", () => _ = Host.Media.PreviousAsync(), 18);
        _play = Ui.IconButton(Glyphs.Play, "Play", () => _ = Host.Media.PlayPauseAsync(), 22);
        _next = Ui.IconButton(Glyphs.Next, "Next track", () => _ = Host.Media.NextAsync(), 18);
        foreach (var button in new[] { _previous, _play, _next })
        {
            button.MinWidth = 44;
            button.MinHeight = 34;
            button.Margin = new Thickness(0, 0, 10, 0);
        }

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-7, 6, 0, 0) };
        controls.Children.Add(_previous);
        controls.Children.Add(_play);
        controls.Children.Add(_next);
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        details.Children.Add(_title);
        details.Children.Add(_artist);
        details.Children.Add(controls);
        var track = new DockPanel { Margin = new Thickness(0, 8, 0, 12) };
        DockPanel.SetDock(_cover, Dock.Left);
        track.Children.Add(_cover);
        track.Children.Add(details);

        _timeline = new DockPanel();
        DockPanel.SetDock(_elapsed, Dock.Left);
        DockPanel.SetDock(_total, Dock.Right);
        _timeline.Children.Add(_elapsed);
        _timeline.Children.Add(_total);
        _timeline.Children.Add(_position);
        AutomationProperties.SetName(_position, "Position");
        _position.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _seeking = true));
        _position.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { _seeking = false; Seek(); }));
        _position.ValueChanged += (_, _) =>
        {
            if (_updating) return;
            _elapsed.Text = TimeText.Countdown((int)_position.Value);
            if (!_seeking) Seek(); // A click or arrow key. A drag seeks once, when released.
        };

        _source.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _player.Children.Add(_source);
        _player.Children.Add(track);
        _player.Children.Add(_timeline);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        var root = new Grid { Height = 142 };
        root.Children.Add(_player);
        root.Children.Add(_empty);
        Content = root;
    }

    private void Seek() => _ = Host.Media.SeekAsync(TimeSpan.FromSeconds(_position.Value));

    public override void Refresh()
    {
        var now = Host.Media.Current;
        _player.Visibility = now is null ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = now is null ? Visibility.Visible : Visibility.Collapsed;
        if (now is null) return;

        _source.Text = now.Source;
        _title.Text = now.Title.Length > 0 ? now.Title : "Untitled";
        _artist.Text = now.Artist;
        if (now.Artwork is { } image)
        {
            _cover.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            _cover.Child = null;
        }
        else
        {
            _cover.Background = Ui.Brush("AccentSoft");
            _cover.Child ??= Ui.Icon(Glyphs.Music, 28, accent: true);
        }
        ((TextBlock)_play.Content).Text = now.Playing ? Glyphs.Pause : Glyphs.Play;
        _play.ToolTip = now.Playing ? "Pause" : "Play";
        AutomationProperties.SetName(_play, now.Playing ? "Pause" : "Play");
        _previous.IsEnabled = now.CanPrevious;
        _next.IsEnabled = now.CanNext;

        // Live streams and some browsers report no length.
        _timeline.Visibility = now.Duration > TimeSpan.Zero ? Visibility.Visible : Visibility.Hidden;
        _position.IsEnabled = now.CanSeek;
        if (_seeking || Mouse.Captured is Thumb) return;
        _updating = true;
        _position.Maximum = Math.Max(1, now.Duration.TotalSeconds);
        _position.SmallChange = 5;
        _position.LargeChange = 15;
        _position.Value = now.PositionAt(DateTimeOffset.Now).TotalSeconds;
        _updating = false;
        _elapsed.Text = TimeText.Countdown((int)_position.Value);
        _total.Text = TimeText.Countdown((int)now.Duration.TotalSeconds);
    }
}
