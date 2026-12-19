#if DEBUG
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using Orbit.Core;
using Orbit.Core.Updates;

namespace Orbit.Windows.Platform;

/// <summary>
/// Lets a debug build try updates against a server on this PC. ORBIT_UPDATE_TEST holds a port, the server certificate's
/// hash, a public key, and "installed" or "portable", separated by |. Release builds don't contain this.
/// </summary>
internal sealed record UpdateTestServer(UpdateSource Source, IReadOnlyList<string> Keys, bool Installed)
{
    public static UpdateTestServer? FromEnvironment()
    {
        if (Environment.GetEnvironmentVariable("ORBIT_UPDATE_TEST")?.Split('|') is not [var port, var hash, var key, var kind]) return null;
        var source = new UpdateSource(() => new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, cancel) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(IPAddress.Loopback, int.Parse(port), cancel); }
                catch { socket.Dispose(); throw; }
                return new NetworkStream(socket, ownsSocket: true);
            },
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, c, _, _) => c?.GetCertHashString() == hash },
        }, SystemClock.Instance, TimeSpan.FromSeconds(10));
        return new(source, key.Length == 0 ? [] : [key], kind == "installed");
    }
}
#endif
