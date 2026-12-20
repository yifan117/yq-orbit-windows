using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Orbit.Core.Updates;

namespace Orbit.Core.Tests;

/// <summary>
/// Stands in for GitHub on this PC, over real HTTPS with a certificate made for the test. Orbit keeps using its real
/// addresses, and <see cref="Handler"/> connects them all here, so the host and redirect rules are tested too.
/// </summary>
internal sealed class UpdateServer : IDisposable
{
    internal sealed record Reply(int Status, byte[] Body, int? CutAfter = null, bool Stall = false, bool Drip = false, bool NoLength = false, bool Silent = false, params (string Name, string Value)[] Headers);

    public const string Feed = "api.github.com/repos/yifan117/yq-orbit-windows/releases?per_page=30";
    public const string AssetHost = "release-assets.githubusercontent.com";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly CancellationTokenSource _stop = new();

    public UpdateServer(int port = 0)
    {
        _listener = new(IPAddress.Loopback, port);
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public string CertificateHash => _certificate.GetCertHashString();
    /// <summary>Replies by host and path. Anything else is 404.</summary>
    public ConcurrentDictionary<string, Reply> Replies { get; } = new();
    /// <summary>Every request as it arrived, headers included.</summary>
    public ConcurrentQueue<string> Requests { get; } = new();

    public static string Asset(string version, string name) => $"github.com/yifan117/yq-orbit-windows/releases/download/v{version}/{name}";

    public SocketsHttpHandler Handler() => new()
    {
        UseProxy = false,
        ConnectCallback = async (_, cancel) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(IPAddress.Loopback, Port, cancel); }
            catch { socket.Dispose(); throw; }
            return new NetworkStream(socket, ownsSocket: true);
        },
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == _certificate.GetCertHashString(),
        },
    };

    /// <summary>Publishes a release with a signed manifest, redirecting the files as GitHub does.</summary>
    public void Publish(string version, byte[] installer, ECDsa key, Func<UpdateManifest, UpdateManifest>? change = null)
    {
        Assert.True(SemVersion.TryParse(version, out var parsed));
        var manifest = UpdateManifest.For(parsed, installer.Length, Convert.ToHexString(SHA256.HashData(installer)).ToLowerInvariant(), "10.0.19041");
        if (change is not null) manifest = change(manifest);
        var bytes = manifest.ToBytes();
        Replies[Feed] = Releases((version, true, "### New\n\n- **Faster** music"));
        File(version, UpdateManifest.FileName, bytes);
        File(version, UpdateManifest.SignatureName, UpdateManifest.Sign(bytes, key));
        File(version, UpdateManifest.InstallerName, installer);
    }

    public void File(string version, string name, byte[] bytes)
    {
        Replies[Asset(version, name)] = new(302, [], Headers: ("Location", $"https://{AssetHost}/{version}/{name}?sig=1"));
        Replies[$"{AssetHost}/{version}/{name}?sig=1"] = new(200, bytes);
    }

    public static Reply Releases(params (string Version, bool Installer, string Notes)[] releases) =>
        new(200, JsonSerializer.SerializeToUtf8Bytes(releases.Select(r => new
        {
            tag_name = "v" + r.Version, draft = false, prerelease = r.Version.Contains('-'), body = r.Notes,
            assets = (r.Installer ? [UpdateManifest.InstallerName, UpdateManifest.FileName, UpdateManifest.SignatureName] : new[] { "orbit-windows-x64.zip" })
                .Select(name => new { name, state = "uploaded" }),
        })));

    private async Task AcceptAsync()
    {
        try
        {
            while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            using (client)
            await using (var tls = new SslStream(client.GetStream()))
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _stop.Token);
                var request = new StringBuilder();
                var buffer = new byte[4096];
                while (!request.ToString().Contains("\r\n\r\n"))
                {
                    var count = await tls.ReadAsync(buffer, _stop.Token);
                    if (count == 0) return;
                    request.Append(Encoding.ASCII.GetString(buffer, 0, count));
                }
                var text = request.ToString();
                Requests.Enqueue(text);
                var host = text.Split("\r\n").Single(l => l.StartsWith("Host: ", StringComparison.OrdinalIgnoreCase))[6..];
                var reply = Replies.GetValueOrDefault(host + text.Split(' ')[1], new(404, []));
                if (reply.Silent) await Task.Delay(Timeout.Infinite, _stop.Token);
                var head = $"HTTP/1.1 {reply.Status} Test\r\n" + (reply.NoLength ? "" : $"Content-Length: {reply.Body.Length}\r\n") + "Connection: close\r\n"
                    + string.Concat(reply.Headers.Select(h => $"{h.Name}: {h.Value}\r\n")) + "\r\n";
                await tls.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token);
                for (var i = 0; reply.Drip && i < reply.Body.Length; i++)
                {
                    await tls.WriteAsync(reply.Body.AsMemory(i, 1), _stop.Token);
                    await Task.Delay(100, _stop.Token);
                }
                await tls.WriteAsync(reply.Body.AsMemory(0, reply.CutAfter ?? reply.Body.Length), _stop.Token);
                await tls.FlushAsync(_stop.Token);
                if (reply.Stall) await Task.Delay(Timeout.Infinite, _stop.Token);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or AuthenticationException or SocketException) { }
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Orbit update test", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return new X509Certificate2(certificate.Export(X509ContentType.Pkcs12)); // Windows can't serve a certificate whose key is only in memory.
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _certificate.Dispose();
    }
}
