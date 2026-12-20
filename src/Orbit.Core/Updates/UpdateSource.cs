using System.Net;

namespace Orbit.Core.Updates;

/// <summary>GitHub asked Orbit to slow down.</summary>
public sealed class RateLimitedException(DateTimeOffset until) : Exception("GitHub has limited update checks for now.")
{
    public DateTimeOffset Until { get; } = until;
}

/// <summary>
/// Asks fixed addresses on GitHub over HTTPS and follows only expected redirects. Requests carry no Orbit version,
/// account, cookie or identifier.
/// </summary>
public sealed class UpdateSource : IDisposable
{
    public const string Repository = "https://github.com/yifan117/yq-orbit-windows";
    private const string ReleasesUrl = "https://api.github.com/repos/yifan117/yq-orbit-windows/releases?per_page=30";
    private const int MaxFeedBytes = 4 * 1024 * 1024;
    private const int MaxRedirects = 3;
    private static readonly TimeSpan LongestDownload = TimeSpan.FromHours(6);

    private static readonly string[] FeedHosts = ["api.github.com"];
    private static readonly string[] DownloadHosts = ["github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com"];

    private readonly Lazy<HttpClient> _http;
    private readonly IClock _clock;
    private readonly TimeSpan _stall;

    public UpdateSource(IClock clock) : this(() => new SocketsHttpHandler(), clock, TimeSpan.FromSeconds(30)) { }

    /// <summary>Tests and debug builds pass a handler that connects to a server on this PC instead of GitHub.</summary>
    internal UpdateSource(Func<SocketsHttpHandler> createHandler, IClock clock, TimeSpan stall)
    {
        (_clock, _stall) = (clock, stall);
        // Nothing is created until the first check, so this costs nothing for someone who never checks.
        _http = new(() =>
        {
            var handler = createHandler();
            handler.AllowAutoRedirect = false;
            handler.UseCookies = false;
            handler.ConnectTimeout = TimeSpan.FromSeconds(15);
            handler.PooledConnectionIdleTimeout = TimeSpan.FromSeconds(10);
            var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Orbit-for-Windows"); // GitHub refuses requests without one.
            return http;
        });
    }

    public Task<byte[]> ReleasesAsync(CancellationToken cancel) => ReadAsync(new Uri(ReleasesUrl), FeedHosts, MaxFeedBytes, cancel);

    /// <summary>A small file attached to the release for <paramref name="version"/>.</summary>
    public Task<byte[]> AssetAsync(SemVersion version, string name, int maxBytes, CancellationToken cancel) =>
        ReadAsync(AssetUri(version, name), DownloadHosts, maxBytes, cancel);

    /// <summary>Copies a release file of exactly <paramref name="size"/> bytes.</summary>
    public Task DownloadAsync(SemVersion version, string name, long size, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> write,
        CancellationToken cancel) =>
        WithinAsync(LongestDownload, token => FetchAsync(AssetUri(version, name), DownloadHosts, size, exact: true, write, token), cancel);

    private static Uri AssetUri(SemVersion version, string name) => new($"{Repository}/releases/download/v{version}/{name}");

    private async Task<byte[]> ReadAsync(Uri uri, string[] hosts, int maxBytes, CancellationToken cancel)
    {
        using var buffer = new MemoryStream();
        await WithinAsync(_stall * 2, token => FetchAsync(uri, hosts, maxBytes, exact: false,
            (bytes, _) => { buffer.Write(bytes.Span); return default; }, token), cancel).ConfigureAwait(false);
        return buffer.ToArray();
    }

    /// <summary>Ends a reply that keeps arriving a little at a time.</summary>
    private static async Task WithinAsync(TimeSpan limit, Func<CancellationToken, Task> fetch, CancellationToken cancel)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(limit);
        try { await fetch(deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException e) when (!cancel.IsCancellationRequested) { throw new HttpRequestException("The reply took too long.", e); }
    }

    private async Task FetchAsync(Uri uri, string[] hosts, long limit, bool exact, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> write,
        CancellationToken cancel)
    {
        // The timer restarts whenever data arrives, so a slow download can finish but a stuck one can't hang.
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try
        {
            stall.CancelAfter(_stall);
            using var response = await SendAsync(uri, hosts, stall.Token).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is { } length && (length > limit || (exact && length != limit))) throw WrongSize();
            await using var body = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            var chunk = new byte[81_920];
            long total = 0;
            while (await ReadChunkAsync(body, chunk, stall.Token).ConfigureAwait(false) is > 0 and var count)
            {
                total += count;
                if (total > limit) throw WrongSize();
                await write(chunk.AsMemory(0, count), cancel).ConfigureAwait(false);
                stall.CancelAfter(_stall);
            }
            if (exact && total != limit) throw WrongSize();
        }
        catch (OperationCanceledException e) when (!cancel.IsCancellationRequested)
        {
            throw new HttpRequestException("The connection stopped responding.", e);
        }
    }

    /// <summary>Keeps a lost connection apart from a full or missing drive, which also reports an IOException.</summary>
    private static async ValueTask<int> ReadChunkAsync(Stream body, byte[] chunk, CancellationToken cancel)
    {
        try { return await body.ReadAsync(chunk, cancel).ConfigureAwait(false); }
        catch (IOException e) { throw new HttpRequestException("The connection was lost.", e); }
    }

    private static UpdateException WrongSize() => new("The download isn’t the size it should be, so it wasn’t used.");

    private async Task<HttpResponseMessage> SendAsync(Uri uri, string[] hosts, CancellationToken cancel)
    {
        for (var redirects = 0; ; redirects++)
        {
            if (!IsAllowed(uri, hosts)) throw Unexpected();
            var response = await _http.Value.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next && redirects < MaxRedirects)
                {
                    if (!Uri.TryCreate(uri, next, out var target)) throw Unexpected();
                    uri = target;
                    continue;
                }
                if (LimitedUntil(response) is { } until) throw new RateLimitedException(until);
                throw new HttpRequestException($"The server answered {(int)response.StatusCode}.", null, response.StatusCode);
            }
        }
    }

    private static UpdateException Unexpected() => new("The update came from an unexpected address, so Orbit ignored it.");

    internal static bool IsAllowed(Uri uri, string[] hosts) =>
        uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "" } && hosts.Contains(uri.Host, StringComparer.Ordinal);

    private DateTimeOffset? LimitedUntil(HttpResponseMessage response)
    {
        string? Header(string name) => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
        var wait = response.Headers.RetryAfter?.Delta;
        if (response.StatusCode != HttpStatusCode.TooManyRequests
            && !(response.StatusCode == HttpStatusCode.Forbidden && (wait is not null || Header("x-ratelimit-remaining") == "0"))) return null;
        var now = _clock.Now;
        if (wait is null && long.TryParse(Header("x-ratelimit-reset"), out var reset) && reset is > 0 and < 253_402_300_799)
            wait = DateTimeOffset.FromUnixTimeSeconds(reset) - now;
        // A wrong clock or odd reply must not stop checks for longer than a day.
        return now + TimeSpan.FromMinutes(Math.Clamp((wait ?? TimeSpan.FromHours(1)).TotalMinutes, 1, 24 * 60));
    }

    public void Dispose()
    {
        if (_http.IsValueCreated) _http.Value.Dispose();
    }
}
