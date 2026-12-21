namespace Mana.Code.Networking
{
    /// <summary>
    /// A remote object's recent states stamped on the shared clock, sampled a little in the past
    /// (<see cref="Delay"/>) so there is nearly always a state either side to blend between. Past the newest it
    /// holds the newest and says how stale it is; extrapolating is the game's call.
    /// </summary>
    public sealed class ManaSnapshotBuffer<T>
    {
        /// <summary>Behind real time by this much, seconds: a little over two send intervals at 30 Hz absorbs a late packet.</summary>
        public const double DefaultDelay = 0.1;

        private readonly Func<T, T, float, T> _blend;
        private readonly (double Time, T State)[] _ring;
        private int _start;

        public ManaSnapshotBuffer(Func<T, T, float, T> blend, int capacity = 32)
        {
            _blend = blend;
            _ring = new (double, T)[Math.Max(2, capacity)];
        }

        public double Delay { get; set; } = DefaultDelay;

        public int Count { get; private set; }

        public double NewestTime
        {
            get
            {
                if (Count == 0)
                {
                    return double.NegativeInfinity;
                }
                return At(Count - 1).Time;
            }
        }

        public void Clear()
        {
            Count = 0;
            _start = 0;
        }

        /// <summary>Adds a state; one no newer than the newest is dropped (a resent or reordered packet).</summary>
        public void Add(double time, T state)
        {
            if (Count > 0 && time <= NewestTime)
            {
                return;
            }
            if (Count == _ring.Length)
            {
                _start = (_start + 1) % _ring.Length;
                Count--;
            }
            _ring[(_start + Count) % _ring.Length] = (time, state);
            Count++;
        }

        /// <summary>The state at <paramref name="now"/> less <see cref="Delay"/>.</summary>
        /// <param name="now">The shared clock's time now.</param>
        /// <param name="state">The state blended at that time, or the newest held.</param>
        /// <param name="stale">Seconds past the newest state the sample wanted (0 while blending).</param>
        public bool TrySample(double now, out T state, out double stale)
        {
            stale = 0;
            if (Count == 0)
            {
                state = default!;
                return false;
            }
            var time = now - Delay;
            var newest = At(Count - 1);
            if (time >= newest.Time)
            {
                stale = time - newest.Time;
                state = newest.State;
                return true;
            }
            var oldest = At(0);
            if (time <= oldest.Time)
            {
                state = oldest.State;
                return true;
            }
            for (var i = Count - 2; i >= 0; i--)
            {
                var a = At(i);
                if (a.Time <= time)
                {
                    var b = At(i + 1);
                    var t = (float)((time - a.Time) / (b.Time - a.Time));
                    state = _blend(a.State, b.State, t);
                    return true;
                }
            }
            state = oldest.State;
            return true;
        }

        /// <summary>Sample an authoritative history for a lag-compensated query without moving the live object.</summary>
        public bool TryRewind(double now, double requested, double maxAge, out T state)
        {
            state = default!;
            if (Count == 0 || !double.IsFinite(requested) || !double.IsFinite(now) || !double.IsFinite(maxAge)
                || maxAge < 0 || requested > now || requested < now - maxAge || requested < At(0).Time || requested > NewestTime)
            {
                return false;
            }
            return TrySample(requested + Delay, out state, out _);
        }

        private (double Time, T State) At(int index) => _ring[(_start + index) % _ring.Length];
    }
}
