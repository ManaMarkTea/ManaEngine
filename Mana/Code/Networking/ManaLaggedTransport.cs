using System.Diagnostics;

namespace Mana.Code.Networking
{
    /// <summary>A bad connection to try a game on: one-way delay plus random jitter each way, seconds.</summary>
    public readonly record struct ManaNetLag(double Latency, double Jitter);

    /// <summary>
    /// Holds frames back each way by <see cref="ManaNetLag"/> (<c>--net-lag</c>), in order as TCP keeps them: a frame
    /// never overtakes the one before, so jitter bunches frames up the way a stalled socket does.
    /// </summary>
    public sealed class ManaLaggedTransport : IManaNetTransport
    {
        private readonly IManaNetTransport _inner;
        private readonly ManaNetLag _lag;
        private readonly Queue<(long Due, byte[] Frame)> _inbox = new();
        private readonly Queue<(long Due, byte[] Frame)> _outbox = new();
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private readonly Random _random;
        private long _lastIn;
        private long _lastOut;

        public ManaLaggedTransport(IManaNetTransport inner, ManaNetLag lag, int seed = 0)
        {
            _inner = inner;
            _lag = lag;
            _random = new Random(seed);
        }

        public bool IsOpen => _inner.IsOpen;

        public bool IsClosed => _inner.IsClosed && _inbox.Count == 0;

        public string? Error => _inner.Error;

        public void Send(byte[] frame)
        {
            _outbox.Enqueue((Due(ref _lastOut), frame));
        }

        public bool TryReceive(out byte[] frame)
        {
            var now = _watch.ElapsedTicks;
            while (_outbox.TryPeek(out var pending) && pending.Due <= now)
            {
                _inner.Send(_outbox.Dequeue().Frame);
            }
            while (_inner.TryReceive(out var arrived))
            {
                _inbox.Enqueue((Due(ref _lastIn), arrived));
            }
            if (_inbox.TryPeek(out var next) && next.Due <= now)
            {
                frame = _inbox.Dequeue().Frame;
                return true;
            }
            frame = Array.Empty<byte>();
            return false;
        }

        private long Due(ref long last)
        {
            var delay = _lag.Latency + _lag.Jitter * _random.NextDouble();
            last = Math.Max(last, _watch.ElapsedTicks + (long)(delay * Stopwatch.Frequency));
            return last;
        }

        public void Dispose() => _inner.Dispose();
    }
}
