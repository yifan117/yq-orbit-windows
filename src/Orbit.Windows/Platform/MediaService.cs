using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace Orbit.Windows.Platform;

public sealed record NowPlaying(
    string Title, string Artist, string Album, string Source, bool Playing,
    bool CanPrevious, bool CanNext, bool CanSeek, ImageSource? Artwork, TimeSpan Position, TimeSpan Duration,
    DateTimeOffset Updated, double Rate)
{
    /// <summary>Apps report a position occasionally, so count forward from the last report while playing.</summary>
    public TimeSpan PositionAt(DateTimeOffset now)
    {
        var elapsed = Playing && now > Updated ? (now - Updated) * Rate : TimeSpan.Zero;
        var position = Position + elapsed;
        return position < TimeSpan.Zero ? TimeSpan.Zero : position > Duration ? Duration : position;
    }
}

/// <summary>
/// Follows the app Windows treats as the current media session (Spotify, browsers,
/// Media Player and others that publish system media controls).
/// </summary>
public sealed class MediaService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private int _generation;
    private (string Key, ImageSource? Image) _artwork = ("", null);

    public MediaService(Dispatcher dispatcher) => _dispatcher = dispatcher;

    public NowPlaying? Current { get; internal set; }
    public bool Available => _manager is not null;
    public event Action? Changed;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            _manager = null;
            return;
        }
        _manager.CurrentSessionChanged += (_, _) => _dispatcher.InvokeAsync(Attach);
        Attach();
    }

    private void Attach()
    {
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMedia;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnPlayback;
        }
        _session = _manager?.GetCurrentSession();
        if (_session is not null)
        {
            _session.MediaPropertiesChanged += OnMedia;
            _session.PlaybackInfoChanged += OnPlayback;
            _session.TimelinePropertiesChanged += OnPlayback;
        }
        _ = RefreshAsync();
    }

    private void OnMedia(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        _dispatcher.InvokeAsync(() => RefreshAsync());

    private void OnPlayback(GlobalSystemMediaTransportControlsSession sender, object args) =>
        _dispatcher.InvokeAsync(() => RefreshAsync());

    public async Task RefreshAsync()
    {
        var generation = ++_generation;
        var session = _session;
        if (session is null)
        {
            Current = null;
            Changed?.Invoke();
            return;
        }
        try
        {
            var media = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            // Position updates arrive often; only decode the cover again for a new track.
            var key = $"{session.SourceAppUserModelId}\n{media?.Title}\n{media?.Artist}\n{media?.AlbumTitle}";
            var artwork = _artwork.Key == key ? _artwork.Image : null;
            if (artwork is null && media?.Thumbnail is { } thumb) artwork = await LoadArtworkAsync(thumb);
            if (generation != _generation) return; // A newer refresh superseded this one.
            _artwork = (key, artwork);
            Current = new NowPlaying(
                media?.Title ?? "",
                media?.Artist ?? "",
                media?.AlbumTitle ?? "",
                FriendlySource(session.SourceAppUserModelId),
                playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                playback?.Controls.IsPreviousEnabled ?? false,
                playback?.Controls.IsNextEnabled ?? false,
                playback?.Controls.IsPlaybackPositionEnabled ?? false,
                artwork,
                timeline is null ? TimeSpan.Zero : timeline.Position - timeline.StartTime,
                timeline is null ? TimeSpan.Zero : timeline.EndTime - timeline.StartTime,
                timeline?.LastUpdatedTime ?? DateTimeOffset.Now,
                playback?.PlaybackRate ?? 1);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            if (generation != _generation) return;
            Current = null;
        }
        Changed?.Invoke();
    }

    private static async Task<BitmapImage?> LoadArtworkAsync(global::Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            using var source = stream.AsStream();
            using var copy = new MemoryStream();
            await source.CopyToAsync(copy);
            copy.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 160;
            image.StreamSource = copy;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Turns an app model ID such as "Spotify.exe" or "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic" into a name.</summary>
    public static string FriendlySource(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var name = id.Split('!')[0].Split('_')[0];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        var dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return name switch
        {
            "ZuneMusic" => "Media Player",
            "msedge" => "Edge",
            "chrome" => "Chrome",
            "firefox" => "Firefox",
            _ => name,
        };
    }

    /// <summary>Does what the button says. A blind toggle could do the opposite if the app changed state first.</summary>
    public Task PlayPauseAsync() => Current?.Playing == true
        ? Run(s => s.TryPauseAsync().AsTask())
        : Run(s => s.TryPlayAsync().AsTask());
    public Task NextAsync() => Run(s => s.TrySkipNextAsync().AsTask());
    public Task PreviousAsync() => Run(s => s.TrySkipPreviousAsync().AsTask());

    public Task SeekAsync(TimeSpan position) => Run(s =>
        s.TryChangePlaybackPositionAsync((s.GetTimelineProperties().StartTime + position).Ticks).AsTask());

    private async Task Run(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> command)
    {
        if (_session is not { } session) return;
        try { await command(session); }
        catch (System.Runtime.InteropServices.COMException) { }
        await RefreshAsync();
    }

    public void Dispose()
    {
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMedia;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnPlayback;
        }
        _session = null;
    }
}
