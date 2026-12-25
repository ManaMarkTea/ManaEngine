using System.Diagnostics;
using System.Runtime.Versioning;
using ManaCore.Diagnostics;

namespace Mana.Code.Networking
{
    /// <summary>One player in a session.</summary>
    public sealed record ManaNetPeer(byte Id, string Name);

    /// <summary>A game message from another player, read on the game's thread in <see cref="ManaNetSession.Poll"/>.</summary>
    /// <param name="From">The sending player's id.</param>
    /// <param name="Channel">The game's channel it was sent on.</param>
    /// <param name="Body">Its payload, to read the game's fields from.</param>
    /// <param name="Time">When it was read, on the shared clock (<see cref="ManaNetSession.Time"/>).</param>
    public readonly record struct ManaNetMessage(byte From, byte Channel, ManaNetReader Body, double Time);

    /// <summary>
    /// A game's view of a multiplayer session: who is in it, who hosts, a clock everyone shares, and messages on
    /// numbered channels. Poll it once a frame on the game's thread; handlers and events run there.
    /// <para>
    /// The relay assigns a host and changes it only when that peer leaves.
    /// </para>
    /// </summary>
    public sealed class ManaNetSession : IDisposable
    {
        /// <summary>Seconds between clock pings; the clock keeps the answer with the shortest round trip of the last few.</summary>
        public const double PingInterval = 1.0;

        /// <summary>The port a LAN host's relay listens on, and a ws:// address without one means. Here, not on the
        /// desktop-only relay server, so the browser build can read it too.</summary>
        public const int DefaultRelayPort = 7777;
        private const int ClockSamples = 8;

        private IManaNetTransport _transport;
        private ManaNetLag? _lag;
        private Uri? _address;
        private int _attempts;
        private double _retryAt;
        private bool _disposed;
        public event Action? Reconnecting;
        public int ReconnectAttempts { get; set; }
        private readonly IDisposable? _owned;
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private readonly List<ManaNetPeer> _peers = new();
        private readonly Dictionary<byte, Action<ManaNetMessage>> _handlers = new();
        private readonly Queue<(double RoundTrip, double Offset)> _clock = new();
        private readonly ManaNetWriter _frame = new();
        private double _offset;
        private double _nextPing;
        private bool _closedReported;

        public ManaNetSession(IManaNetTransport transport, string game, string playerName, IDisposable? owned = null)
        {
            _transport = transport;
            _owned = owned;
            Game = game;
            PlayerName = new string(playerName.Where(c => !char.IsControl(c)).Take(48).ToArray());
        }

        /// <summary>Hosts a game: a relay on <paramref name="port"/> for others to join, and this player on it in-process.</summary>
        [UnsupportedOSPlatform("browser")]
        public static ManaNetSession Host(string game, string playerName, int port = ManaWebSocketRelayServer.DefaultPort, ManaNetLag? lag = null)
        {
            var relay = new ManaNetRelay(game);
            var server = new ManaWebSocketRelayServer(relay, port);
            ManaLog.WriteDiagnostic($"[Net] Hosting {game} on port {server.Port}");
            IManaNetTransport transport = new ManaLoopbackTransport(relay);
            if (lag is { } bad)
            {
                transport = new ManaLaggedTransport(transport, bad);
            }
            return new ManaNetSession(transport, game, playerName, server);
        }

        /// <summary>Joins a relay by address: <c>ws://host:7777</c>, <c>wss://...</c>, or a bare host name (port 7777).</summary>
        public static ManaNetSession Join(string address, string game, string playerName, ManaNetLag? lag = null)
        {
            var uri = ParseAddress(address);
            ManaLog.WriteDiagnostic($"[Net] Joining {game} at {uri}");
            return new ManaNetSession(Connect(uri, lag), game, playerName) { _address = uri, _lag = lag };
        }

        private static IManaNetTransport Connect(Uri address, ManaNetLag? lag)
        {
            IManaNetTransport transport = new ManaWebSocketTransport(address);
            if (lag is { } bad)
            {
                transport = new ManaLaggedTransport(transport, bad);
            }
            return transport;
        }

        public static Uri ParseAddress(string address)
        {
            if (!address.Contains("://", StringComparison.Ordinal))
            {
                address = "ws://" + address;
            }
            var builder = new UriBuilder(address);
            if (new Uri(address).IsDefaultPort && builder.Scheme == "ws")
            {
                builder.Port = DefaultRelayPort;
            }
            return builder.Uri;
        }

        public string Game { get; }

        public string PlayerName { get; }

        /// <summary>This player's id; 0 until welcomed.</summary>
        public byte LocalId { get; private set; }

        // The socket can close on another thread, even between two listeners of PeerLeft.
        // Commit that change in Poll so all ownership checks in a frame agree.
        public bool Connected => LocalId != 0 && !Closed;

        /// <summary>Ended: refused, dropped or disposed. <see cref="Error"/> says why.</summary>
        public bool Closed => _disposed || _closedReported || Refusal != null;

        public string? Refusal { get; private set; }

        public string? Error => Refusal ?? _transport.Error;

        /// <summary>Everyone in the session, this player included, by id.</summary>
        public IReadOnlyList<ManaNetPeer> Peers => _peers;

        public byte HostId { get; private set; }
        public uint HostTerm { get; private set; }
        public long SentBytes { get; private set; }
        public long ReceivedBytes { get; private set; }
        public event Action? Polled;
        public event Action? HostChanged;

        public bool IsHost => Connected && HostId == LocalId;

        /// <summary>Seconds on the relay's clock, the same for every player give or take half the jitter.</summary>
        public double Time => _watch.Elapsed.TotalSeconds + _offset;

        /// <summary>The best recent round trip to the relay, seconds.</summary>
        public double RoundTrip { get; private set; }

        public event Action<ManaNetPeer>? PeerJoined;

        public event Action<ManaNetPeer>? PeerLeft;

        /// <summary>Raised once, the frame the relay lets this player in.</summary>
        public event Action? Welcomed;

        /// <summary>Raised once when the session ends for any reason.</summary>
        public event Action<string?>? Disconnected;

        public ManaNetPeer? Peer(byte id) => _peers.Find(peer => peer.Id == id);

        /// <summary>The handler for a channel's messages (one per channel; a game numbers its own).</summary>
        public void On(byte channel, Action<ManaNetMessage>? handler)
        {
            if (handler == null)
            {
                _handlers.Remove(channel);
            }
            else
            {
                _handlers[channel] = handler;
            }
        }

        /// <summary>Sends a message to everyone else, or to one peer.</summary>
        public void Send(byte channel, ReadOnlySpan<byte> body, byte to = ManaNetProtocol.Everyone)
        {
            if (!Connected)
            {
                return;
            }
            _frame.Clear();
            _frame.WriteByte(ManaNetProtocol.Data);
            _frame.WriteByte(to);
            _frame.WriteByte(channel);
            _frame.WriteBytes(body);
            SendFrame();
        }

        public void Send(byte channel, ManaNetWriter body, byte to = ManaNetProtocol.Everyone) => Send(channel, body.Written, to);

        // Rejoining is a new peer. Discard every old identity before accepting another welcome.
        private bool Retry(double now)
        {
            if (!_transport.IsClosed || _disposed || Refusal != null || _address == null)
            {
                return false;
            }
            if (_retryAt == 0)
            {
                if (_attempts >= ReconnectAttempts)
                {
                    return false;
                }
                _retryAt = now + Math.Min(8, Math.Pow(2, _attempts++));
                _transport.Dispose();
                var old = _peers.ToArray();
                _peers.Clear();
                var local = LocalId;
                LocalId = HostId = 0;
                HostTerm = 0;
                _clock.Clear();
                _helloSent = false;
                Reconnecting?.Invoke();
                foreach (var peer in old)
                {
                    if (peer.Id != local)
                    {
                        PeerLeft?.Invoke(peer);
                    }
                }
            }
            if (now >= _retryAt)
            {
                _retryAt = 0;
                _transport = Connect(_address, _lag);
            }
            return true;
        }

        /// <summary>Processes a bounded batch and keeps the clock. Call once per frame.</summary>
        public void Poll()
        {
            if (_disposed || _closedReported)
            {
                return;
            }
            if (!_helloSent && _transport.IsOpen)
            {
                _helloSent = true;
                _frame.Clear();
                _frame.WriteByte(ManaNetProtocol.Hello);
                _frame.WriteUShort(ManaNetProtocol.Version);
                _frame.WriteString(Game);
                _frame.WriteString(PlayerName);
                SendFrame();
            }
            for (var i = 0; i < 512 && _transport.TryReceive(out var frame); i++)
            {
                try
                {
                    ReceivedBytes += frame.Length;
                    Handle(frame);
                }
                catch (Exception error) when (error is EndOfStreamException or InvalidDataException)
                {
                    ManaLog.WriteDiagnostic($"[Net] Dropped a short frame: {error.Message}");
                }
            }
            var now = _watch.Elapsed.TotalSeconds;
            if (Retry(now))
            {
                return;
            }
            if (_transport.IsClosed || Refusal != null)
            {
                if (!_closedReported)
                {
                    _closedReported = true;
                    ManaLog.WriteDiagnostic($"[Net] Session ended: {Error ?? "closed"}");
                    Disconnected?.Invoke(Error);
                }
                return;
            }
            if (Connected && now >= _nextPing)
            {
                _nextPing = now + PingInterval;
                _frame.Clear();
                _frame.WriteByte(ManaNetProtocol.Ping);
                _frame.WriteDouble(now);
                SendFrame();
            }
            Polled?.Invoke();
        }

        private void SendFrame()
        {
            SentBytes += _frame.Length;
            _transport.Send(_frame.ToArray());
        }

        internal void Reserve(byte channel, Action<ManaNetMessage> receive) => _handlers.Add(channel, receive);

        private bool _helloSent;

        private void Handle(byte[] frame)
        {
            var reader = new ManaNetReader(frame);
            var kind = reader.ReadByte();
            switch (kind)
            {
                case ManaNetProtocol.Welcome:
                {
                    _attempts = 0;
                    LocalId = reader.ReadByte();
                    var relayTime = reader.ReadDouble();
                    HostId = reader.ReadByte();
                    HostTerm = reader.ReadUInt();
                    _offset = relayTime - _watch.Elapsed.TotalSeconds;
                    _peers.Clear();
                    var count = reader.ReadByte();
                    for (var i = 0; i < count; i++)
                    {
                        _peers.Add(new ManaNetPeer(reader.ReadByte(), reader.ReadString()));
                    }
                    _peers.Sort((a, b) => a.Id.CompareTo(b.Id));
                    ManaLog.WriteDiagnostic($"[Net] Welcomed as player {LocalId}, {_peers.Count} online");
                    _nextPing = 0;
                    Welcomed?.Invoke();
                    break;
                }
                case ManaNetProtocol.Joined:
                {
                    var peer = new ManaNetPeer(reader.ReadByte(), reader.ReadString());
                    _peers.RemoveAll(other => other.Id == peer.Id);
                    _peers.Add(peer);
                    _peers.Sort((a, b) => a.Id.CompareTo(b.Id));
                    ManaLog.WriteDiagnostic($"[Net] {peer.Name} joined as player {peer.Id}");
                    PeerJoined?.Invoke(peer);
                    break;
                }
                case ManaNetProtocol.Left:
                {
                    var id = reader.ReadByte();
                    var previous = HostId;
                    HostId = reader.ReadByte();
                    HostTerm = reader.ReadUInt();
                    if (previous != HostId)
                    {
                        HostChanged?.Invoke();
                    }
                    if (Peer(id) is { } peer)
                    {
                        _peers.Remove(peer);
                        ManaLog.WriteDiagnostic($"[Net] {peer.Name} left");
                        PeerLeft?.Invoke(peer);
                    }
                    break;
                }
                case ManaNetProtocol.Forwarded:
                {
                    var from = reader.ReadByte();
                    var channel = reader.ReadByte();
                    if (_handlers.TryGetValue(channel, out var handler))
                    {
                        handler(new ManaNetMessage(from, channel, reader, Time));
                    }
                    break;
                }
                case ManaNetProtocol.Pong:
                {
                    var sent = reader.ReadDouble();
                    var relayTime = reader.ReadDouble();
                    var now = _watch.Elapsed.TotalSeconds;
                    var roundTrip = now - sent;
                    // The relay read its clock about half way through the trip.
                    _clock.Enqueue((roundTrip, relayTime + roundTrip * 0.5 - now));
                    while (_clock.Count > ClockSamples)
                    {
                        _clock.Dequeue();
                    }
                    var best = _clock.MinBy(sample => sample.RoundTrip);
                    RoundTrip = best.RoundTrip;
                    // Ease small corrections in so remote cars do not hitch when the estimate improves.
                    if (_clock.Count == 1 || Math.Abs(best.Offset - _offset) > 0.25)
                    {
                        _offset = best.Offset;
                    }
                    else
                    {
                        _offset += (best.Offset - _offset) * 0.25;
                    }
                    break;
                }
                case ManaNetProtocol.Refused:
                    Refusal = reader.ReadString();
                    break;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _transport.Dispose();
            if (!_closedReported)
            {
                _closedReported = true;
                Disconnected?.Invoke(Error);
            }
            _owned?.Dispose();
        }
    }
}
