using System.Collections.Concurrent;
using System.Diagnostics;

namespace Mana.Code.Networking
{
    /// <summary>
    /// A client joined to a relay in the same process: the hosting player's own link, and every test's.
    /// <see cref="Latency"/> holds frames back each way to try lag without a network.
    /// </summary>
    public sealed class ManaLoopbackTransport : IManaNetTransport
    {
        private readonly ConcurrentQueue<(long Due, byte[] Frame)> _inbox = new();
        private readonly ConcurrentQueue<(long Due, byte[] Frame)> _outbox = new();
        private readonly ManaNetRelayLink _link;
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private volatile bool _closed;

        public ManaLoopbackTransport(ManaNetRelay relay)
        {
            _link = relay.Connect(frame =>
            {
                if (_inbox.Count >= 512)
                {
                    Error = "receive backlog exceeded";
                    Dispose();
                    return;
                }
                _inbox.Enqueue((Due(), frame));
            }, () => _closed = true);
        }

        /// <summary>One-way delay, seconds; frames are delivered when <see cref="TryReceive"/> is next called after it passes.</summary>
        public double Latency { get; set; }

        public bool IsOpen => !_closed;

        public bool IsClosed => _closed;

        public string? Error { get; private set; }

        public void Send(byte[] frame)
        {
            if (_closed)
            {
                return;
            }
            if (Latency <= 0 && _outbox.IsEmpty)
            {
                _link.Receive(frame);
                return;
            }
            if (_outbox.Count >= 512)
            {
                Error = "send backlog exceeded";
                Dispose();
                return;
            }
            _outbox.Enqueue((Due(), frame));
        }

        public bool TryReceive(out byte[] frame)
        {
            var now = _watch.ElapsedTicks;
            while (!_closed && _outbox.TryPeek(out var pending) && pending.Due <= now && _outbox.TryDequeue(out pending))
            {
                _link.Receive(pending.Frame);
            }
            if (_inbox.TryPeek(out var next) && next.Due <= now && _inbox.TryDequeue(out next))
            {
                frame = next.Frame;
                return true;
            }
            frame = Array.Empty<byte>();
            if (_closed && _inbox.IsEmpty && Error == null)
            {
                Error = "closed by the relay";
            }
            return false;
        }

        public void Dispose()
        {
            if (!_closed)
            {
                _closed = true;
                _link.Disconnect();
            }
        }

        private long Due() => _watch.ElapsedTicks + (long)(Latency * Stopwatch.Frequency);
    }
}
