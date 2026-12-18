using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Threading.Channels;

namespace Mana.Code.Networking
{
    /// <summary>
    /// A client link over a WebSocket (<c>ws://</c> on a LAN, <c>wss://</c> to a hosted relay) -- the one transport the
    /// browser, phones and desktop all have. Each frame is one binary message.
    /// </summary>
    public sealed class ManaWebSocketTransport : IManaNetTransport
    {
        private const int MaxFrame = 1 << 20;
        private readonly ClientWebSocket _socket = new();
        private readonly ConcurrentQueue<byte[]> _inbox = new();
        private readonly Channel<byte[]> _outbox = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        private readonly CancellationTokenSource _stop = new();
        private volatile bool _open;
        private volatile bool _closed;

        public ManaWebSocketTransport(Uri uri)
        {
            Uri = uri;
            _ = RunAsync();
        }

        public Uri Uri { get; }

        public bool IsOpen => _open && !_closed;

        public bool IsClosed => _closed;

        public string? Error { get; private set; }

        public void Send(byte[] frame)
        {
            if (!_closed)
            {
                _outbox.Writer.TryWrite(frame);
            }
        }

        public bool TryReceive(out byte[] frame)
        {
            if (_inbox.TryDequeue(out var next))
            {
                frame = next;
                return true;
            }
            frame = Array.Empty<byte>();
            return false;
        }

        public void Dispose()
        {
            _closed = true;
            _outbox.Writer.TryComplete();
            _stop.Cancel();
            _socket.Dispose();
        }

        private async Task RunAsync()
        {
            try
            {
                await _socket.ConnectAsync(Uri, _stop.Token).ConfigureAwait(false);
                _open = true;
                var sending = SendLoopAsync();
                await ReceiveLoopAsync(_socket, _inbox, _stop.Token).ConfigureAwait(false);
                _outbox.Writer.TryComplete();
                await sending.ConfigureAwait(false);
            }
            catch (Exception error) when (!_stop.IsCancellationRequested)
            {
                Error = error.Message;
            }
            catch (Exception)
            {
            }
            finally
            {
                if (Error == null && !_stop.IsCancellationRequested)
                {
                    Error = "connection closed";
                }
                _closed = true;
            }
        }

        private async Task SendLoopAsync()
        {
            try
            {
                await foreach (var frame in _outbox.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
                {
                    await _socket.SendAsync(frame, WebSocketMessageType.Binary, true, _stop.Token).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (!_stop.IsCancellationRequested)
            {
                Error ??= error.Message;
                _stop.Cancel();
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
                inbox?.Enqueue(frame);
                deliver?.Invoke(frame);
            }
        }
    }
}
