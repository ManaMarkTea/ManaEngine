using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using ManaCore.Diagnostics;

namespace Mana.Code.Networking
{
    /// <summary>
    /// Serves a <see cref="ManaNetRelay"/> over plain WebSockets on a TCP port, without ASP.NET: a hosting player runs
    /// one in-process for a LAN game. A browser needs <c>wss://</c> from an https page, so for it the relay sits behind
    /// a TLS proxy on a server instead (Plans/Multiplayer.md).
    /// </summary>
    [UnsupportedOSPlatform("browser")]
    public sealed class ManaWebSocketRelayServer : IDisposable
    {
        public const int DefaultPort = 7777;
        private const string Magic = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();

        /// <param name="port">0 picks a free port (tests); see <see cref="Port"/>.</param>
        public ManaWebSocketRelayServer(ManaNetRelay relay, int port = DefaultPort, bool loopbackOnly = false)
        {
            Relay = relay;
            var address = IPAddress.Any;
            if (loopbackOnly)
            {
                address = IPAddress.Loopback;
            }
            _listener = new TcpListener(address, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync();
        }

        public ManaNetRelay Relay { get; }

        public int Port { get; }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }
                client.NoDelay = true;
                _ = ServeAsync(client);
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var _ = client;
            var stream = client.GetStream();
            WebSocket socket;
            try
            {
                socket = await UpgradeAsync(stream, _stop.Token).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                ManaLog.WriteDiagnostic($"[Net] Refused a connection: {error.Message}");
                return;
            }
            using var connection = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            var outbox = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
            var link = Relay.Connect(frame => outbox.Writer.TryWrite(frame), () => outbox.Writer.TryComplete());
            var sending = SendLoopAsync(socket, outbox.Reader, connection.Token);
            try
            {
                await ManaWebSocketTransport.ReceiveLoopAsync(socket, null, connection.Token, link.Receive).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
            finally
            {
                link.Disconnect();
                outbox.Writer.TryComplete();
            }
            try
            {
                await sending.ConfigureAwait(false);
                if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, connection.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
            }
            socket.Dispose();
        }

        private static async Task SendLoopAsync(WebSocket socket, ChannelReader<byte[]> frames, CancellationToken stop)
        {
            try
            {
                await foreach (var frame in frames.ReadAllAsync(stop).ConfigureAwait(false))
                {
                    await socket.SendAsync(frame, WebSocketMessageType.Binary, true, stop).ConfigureAwait(false);
                }
                // The relay closed this link (a refusal): say goodbye so the client's receive ends.
                if (socket.State == WebSocketState.Open)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, null, stop).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Reads the HTTP upgrade request and answers it (RFC 6455 section 4.2).</summary>
        private static async Task<WebSocket> UpgradeAsync(NetworkStream stream, CancellationToken stop)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var header = new List<byte>(1024);
            var one = new byte[1];
            while (header.Count < 16384)
            {
                if (await stream.ReadAsync(one, timeout.Token).ConfigureAwait(false) == 0)
                {
                    throw new IOException("closed during the handshake");
                }
                header.Add(one[0]);
                var n = header.Count;
                if (n >= 4 && header[n - 4] == '\r' && header[n - 3] == '\n' && header[n - 2] == '\r' && header[n - 1] == '\n')
                {
                    break;
                }
            }
            var request = Encoding.ASCII.GetString(header.ToArray());
            string? key = null;
            foreach (var line in request.Split("\r\n"))
            {
                var colon = line.IndexOf(':');
                if (colon > 0 && line[..colon].Trim().Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
                {
                    key = line[(colon + 1)..].Trim();
                }
            }
            if (key == null)
            {
                var body = "Mana relay: connect with a WebSocket.\n";
                var reply = $"HTTP/1.1 400 Bad Request\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), timeout.Token).ConfigureAwait(false);
                throw new InvalidDataException("not a WebSocket upgrade");
            }
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + Magic)));
            var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                + $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), timeout.Token).ConfigureAwait(false);
            return WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(15) });
        }
    }
}
