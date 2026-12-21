using System.Diagnostics;

namespace Mana.Code.Networking
{
    /// <summary>
    /// The hub every player connects to: numbers peers, forwards their data and answers pings with its own clock, which
    /// becomes the time everyone shares. It knows nothing of games, so the same relay runs inside a hosting player's
    /// process (<see cref="ManaWebSocketRelayServer"/>) or headless on a server. Thread-safe: links may call in from any thread.
    /// </summary>
    public sealed class ManaNetRelay
    {
        private byte _host;
        private uint _term;
        private readonly object _lock = new();
        private readonly Func<double> _clock;
        private readonly ManaNetRelayLink?[] _peers = new ManaNetRelayLink?[ManaNetProtocol.MaxPeers + 1];

        /// <param name="game">Only clients saying this game in their Hello are let in.</param>
        /// <param name="clock">Seconds for the shared clock; the process's own stopwatch when null.</param>
        public ManaNetRelay(string game, Func<double>? clock = null)
        {
            Game = game;
            if (clock == null)
            {
                var watch = Stopwatch.StartNew();
                clock = () => watch.Elapsed.TotalSeconds;
            }
            _clock = clock;
        }

        public string Game { get; }

        public double Time => _clock();

        public int PeerCount
        {
            get
            {
                lock (_lock)
                {
                    return _peers.Count(peer => peer != null);
                }
            }
        }

        /// <summary>A new client link. <paramref name="send"/> must not block (queue the frame); <paramref name="close"/> drops the connection.</summary>
        public ManaNetRelayLink Connect(Action<byte[]> send, Action close) => new(this, send, close);

        internal void OnFrame(ManaNetRelayLink link, byte[] frame)
        {
            lock (_lock)
            {
                if (link.Closed)
                {
                    return;
                }
                try
                {
                    Handle(link, frame);
                }
                catch (Exception error) when (error is EndOfStreamException or InvalidDataException)
                {
                    RefuseLocked(link, "malformed frame");
                }
            }
        }

        internal void OnClose(ManaNetRelayLink link)
        {
            lock (_lock)
            {
                if (link.Closed)
                {
                    return;
                }
                link.Closed = true;
                if (link.Id == 0 || _peers[link.Id] != link)
                {
                    return;
                }
                _peers[link.Id] = null;
                var left = new ManaNetWriter(4);
                left.WriteByte(ManaNetProtocol.Left);
                left.WriteByte(link.Id);
                if (_host == link.Id)
                {
                    _host = _peers.FirstOrDefault(peer => peer != null)?.Id ?? 0;
                    _term++;
                }
                left.WriteByte(_host);
                left.WriteUInt(_term);
                BroadcastLocked(left.ToArray(), except: null);
            }
        }

        private void Handle(ManaNetRelayLink link, byte[] frame)
        {
            var reader = new ManaNetReader(frame);
            var kind = reader.ReadByte();
            if (link.Id == 0 && kind != ManaNetProtocol.Hello)
            {
                RefuseLocked(link, "say hello first");
                return;
            }
            switch (kind)
            {
                case ManaNetProtocol.Hello:
                    Hello(link, reader);
                    break;
                case ManaNetProtocol.Data:
                    Forward(link, reader);
                    break;
                case ManaNetProtocol.Ping:
                    var pong = new ManaNetWriter(24);
                    pong.WriteByte(ManaNetProtocol.Pong);
                    pong.WriteDouble(reader.ReadDouble());
                    pong.WriteDouble(_clock());
                    link.Send(pong.ToArray());
                    break;
                default:
                    RefuseLocked(link, $"unknown frame {kind}");
                    break;
            }
        }

        private void Hello(ManaNetRelayLink link, ManaNetReader reader)
        {
            if (link.Id != 0)
            {
                RefuseLocked(link, "said hello twice");
                return;
            }
            var version = reader.ReadUShort();
            var game = reader.ReadString();
            var name = reader.ReadString();
            if (name.Length > 48 || name.Any(char.IsControl))
            {
                RefuseLocked(link, "invalid player name");
                return;
            }
            if (version != ManaNetProtocol.Version)
            {
                RefuseLocked(link, $"protocol {version}, relay speaks {ManaNetProtocol.Version}");
                return;
            }
            if (!string.Equals(game, Game, StringComparison.Ordinal))
            {
                RefuseLocked(link, $"this relay is for {Game}, not {game}");
                return;
            }
            var id = 0;
            for (var candidate = 1; candidate <= ManaNetProtocol.MaxPeers; candidate++)
            {
                if (_peers[candidate] == null)
                {
                    id = candidate;
                    break;
                }
            }
            if (id == 0)
            {
                RefuseLocked(link, "full");
                return;
            }
            link.Id = (byte)id;
            link.Name = name;
            _peers[id] = link;

            var welcome = new ManaNetWriter(64);
            welcome.WriteByte(ManaNetProtocol.Welcome);
            welcome.WriteByte(link.Id);
            welcome.WriteDouble(_clock());
            if (_host == 0)
            {
                _host = link.Id;
                _term++;
            }
            welcome.WriteByte(_host);
            welcome.WriteUInt(_term);
            var peers = _peers.Where(peer => peer != null).ToList();
            welcome.WriteByte((byte)peers.Count);
            foreach (var peer in peers)
            {
                welcome.WriteByte(peer!.Id);
                welcome.WriteString(peer.Name);
            }
            link.Send(welcome.ToArray());

            var joined = new ManaNetWriter(32);
            joined.WriteByte(ManaNetProtocol.Joined);
            joined.WriteByte(link.Id);
            joined.WriteString(name);
            BroadcastLocked(joined.ToArray(), except: link);
        }

        private void Forward(ManaNetRelayLink link, ManaNetReader reader)
        {
            var target = reader.ReadByte();
            var payload = reader.ReadRest();
            var frame = new byte[payload.Length + 2];
            frame[0] = ManaNetProtocol.Forwarded;
            frame[1] = link.Id;
            payload.CopyTo(frame, 2);
            if (target == ManaNetProtocol.Everyone)
            {
                BroadcastLocked(frame, except: link);
            }
            else if (target <= ManaNetProtocol.MaxPeers && _peers[target] is { } to && to != link)
            {
                to.Send(frame);
            }
        }

        private void BroadcastLocked(byte[] frame, ManaNetRelayLink? except)
        {
            foreach (var peer in _peers)
            {
                if (peer != null && peer != except)
                {
                    peer.Send(frame);
                }
            }
        }

        private void RefuseLocked(ManaNetRelayLink link, string reason)
        {
            var refused = new ManaNetWriter(64);
            refused.WriteByte(ManaNetProtocol.Refused);
            refused.WriteString(reason);
            link.Send(refused.ToArray());
            OnClose(link);
            link.Close();
        }
    }

    /// <summary>The relay's end of one client connection: feed it what arrives, tell it when the connection drops.</summary>
    public sealed class ManaNetRelayLink
    {
        private readonly ManaNetRelay _relay;
        private readonly Action<byte[]> _send;
        private readonly Action _close;

        internal ManaNetRelayLink(ManaNetRelay relay, Action<byte[]> send, Action close)
        {
            _relay = relay;
            _send = send;
            _close = close;
        }

        /// <summary>0 until its Hello is accepted.</summary>
        public byte Id { get; internal set; }

        public string Name { get; internal set; } = "";

        internal bool Closed { get; set; }

        public void Receive(byte[] frame) => _relay.OnFrame(this, frame);

        public void Disconnect() => _relay.OnClose(this);

        internal void Send(byte[] frame) => _send(frame);

        internal void Close() => _close();
    }
}
