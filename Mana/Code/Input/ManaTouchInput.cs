using System.Numerics;

namespace Mana.Code.Input
{
    /// <summary>One finger on the screen, in shares of the window from its top left (0..1 each way).</summary>
    /// <param name="Id">The host's id for the touch, steady while it is down.</param>
    /// <param name="Start">Where it landed.</param>
    /// <param name="Position">Where it is now.</param>
    /// <param name="Age">Seconds since it landed.</param>
    public readonly record struct ManaTouchFinger(long Id, Vector2 Start, Vector2 Position, float Age);

    /// <summary>
    /// The raw fingers and tilt, for a mode that draws its own touch controls
    /// (<see cref="Mana.Code.GameModes.ManaTouchControls.Fingers"/>). Hosts write <see cref="Shared"/> from their touch
    /// events (on any thread); the mode reads a snapshot each frame. Script commands (<c>touch</c>) write it too.
    /// </summary>
    public sealed class ManaTouchInput
    {
        public static ManaTouchInput Shared { get; } = new();

        private readonly object _gate = new();
        private readonly List<Entry> _fingers = new();
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private Vector3? _gravity;
        private float _aspect = 9.0f / 16.0f;

        private sealed class Entry
        {
            public long Id;
            public Vector2 Start;
            public Vector2 Position;
            public double Landed;
        }

        /// <summary>
        /// Which way gravity pulls, in the device's own frame (x to the screen's right, y to its top, z out of it; length
        /// 1): (0, -1, 0) held upright, (0, 0, -1) lying face up. Null where the device has no sensor.
        /// </summary>
        public Vector3? Gravity
        {
            get
            {
                lock (_gate)
                {
                    return _gravity;
                }
            }
            set
            {
                lock (_gate)
                {
                    _gravity = value;
                }
            }
        }

        /// <summary>
        /// The player's hands are on the screen itself: always on a phone's app, and set by the web page when the browser
        /// is on a touch device. A mode that draws its own controls shows them when this is true.
        /// </summary>
        public bool IsTouchScreen { get; set; } = OperatingSystem.IsIOS() || OperatingSystem.IsAndroid();

        /// <summary>The window's width over its height, so a mode can draw round things round.</summary>
        public float Aspect
        {
            get
            {
                lock (_gate)
                {
                    return _aspect;
                }
            }
            set
            {
                lock (_gate)
                {
                    if (value > 0.0f && float.IsFinite(value))
                    {
                        _aspect = value;
                    }
                }
            }
        }

        public void Begin(long id, Vector2 at)
        {
            lock (_gate)
            {
                _fingers.RemoveAll(f => f.Id == id);
                _fingers.Add(new Entry { Id = id, Start = at, Position = at, Landed = _clock.Elapsed.TotalSeconds });
            }
        }

        public void Move(long id, Vector2 at)
        {
            lock (_gate)
            {
                foreach (var finger in _fingers)
                {
                    if (finger.Id == id)
                    {
                        finger.Position = at;
                    }
                }
            }
        }

        public void End(long id)
        {
            lock (_gate)
            {
                _fingers.RemoveAll(f => f.Id == id);
            }
        }

        /// <summary>Lets every finger go: the app went to the background, or a menu took the screen.</summary>
        public void Clear()
        {
            lock (_gate)
            {
                _fingers.Clear();
            }
        }

        /// <summary>The fingers down now, oldest first.</summary>
        public IReadOnlyList<ManaTouchFinger> Fingers()
        {
            lock (_gate)
            {
                var now = _clock.Elapsed.TotalSeconds;
                var list = new ManaTouchFinger[_fingers.Count];
                for (var i = 0; i < _fingers.Count; i++)
                {
                    var finger = _fingers[i];
                    list[i] = new ManaTouchFinger(finger.Id, finger.Start, finger.Position, (float)(now - finger.Landed));
                }
                return list;
            }
        }

        /// <summary>
        /// Gravity from the browser's <c>deviceorientation</c> angles (degrees): beta tips the top toward you, gamma the
        /// right side down. The Euler angles are W3C's Z-X'-Y''.
        /// </summary>
        public static Vector3 GravityFromOrientation(float betaDegrees, float gammaDegrees)
        {
            var beta = betaDegrees * MathF.PI / 180.0f;
            var gamma = gammaDegrees * MathF.PI / 180.0f;
            return new Vector3(MathF.Sin(gamma) * MathF.Cos(beta), -MathF.Sin(beta), -MathF.Cos(gamma) * MathF.Cos(beta));
        }
    }
}
