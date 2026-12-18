using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Threading.Channels;

namespace Mana.Code.Networking
{
    internal static class ManaRelaySocket
    {
        private const int MaxFrame = 1 << 20;

        /// <summary>Serve a socket upgraded by the LAN listener or by a dedicated HTTPS host.</summary>
        public static async Task ServeSocketAsync(ManaNetRelay relay, WebSocket socket, CancellationToken stop)
        {
            using var connection = CancellationTokenSource.CreateLinkedTokenSource(stop);
            connection.CancelAfter(TimeSpan.FromSeconds(15));
            var outbox = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(512) { SingleReader = true });
            var link = relay.Connect(frame =>
            {
                if (!outbox.Writer.TryWrite(frame))
                {
                    connection.Cancel();
                }
            }, () => outbox.Writer.TryComplete());
            long window = Environment.TickCount64;
            int frames = 0, bytes = 0;
            var sending = SendLoopAsync(socket, outbox.Reader, connection.Token);
            try
            {
                await ReceiveLoopAsync(socket, null, connection.Token, frame =>
                {
                    var now = Environment.TickCount64;
                    if (now - window >= 1000)
                    {
                        window = now;
                        frames = bytes = 0;
                    }
                    bytes += frame.Length;
                    if (++frames > 2048 || bytes > 2 * MaxFrame)
                    {
                        throw new InvalidDataException("Relay traffic limit exceeded.");
                    }
                    connection.CancelAfter(TimeSpan.FromSeconds(30));
                    link.Receive(frame);
                }).ConfigureAwait(false);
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
                connection.CancelAfter(TimeSpan.FromSeconds(2));
                await sending.ConfigureAwait(false);
                if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, connection.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
            }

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

        /// <summary>Whole messages off a socket into a queue until it closes. Shared with the relay server.</summary>
        internal static async Task ReceiveLoopAsync(WebSocket socket, ConcurrentQueue<byte[]>? inbox, CancellationToken stop, Action<byte[]>? deliver = null)
        {
            var buffer = new byte[8192];
            var message = new MemoryStream();
            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(buffer, stop).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
                if (result.MessageType != WebSocketMessageType.Binary)
                {
                    throw new InvalidDataException("Expected a binary frame.");
                }
                message.Write(buffer, 0, result.Count);
                if (message.Length > MaxFrame)
                {
                    throw new InvalidDataException("Net frame over 1 MB.");
                }
                if (!result.EndOfMessage)
                {
                    continue;
                }
                var frame = message.ToArray();
                message.SetLength(0);
                if (inbox?.Count >= 512)
                {
                    throw new InvalidDataException("Receive backlog exceeded.");
                }
                inbox?.Enqueue(frame);
                deliver?.Invoke(frame);
            }
        }
    }
}
