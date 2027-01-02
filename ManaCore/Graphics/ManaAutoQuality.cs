namespace ManaCore.Graphics
{
    /// <summary>
    /// Finds the quality a machine can keep up with from how long its frames take. Slow ones lower the level, then the
    /// scene's resolution; quick ones raise both again. Each change is judged by the frames after it: a lower resolution
    /// that did not help is given back (the processor is what is slow, and the picture was blurred for nothing), and a
    /// raise the machine could not hold is taken back.
    /// </summary>
    public sealed class ManaAutoQuality
    {
        // ---- Tuning ----
        /// <summary>Frames averaging more than this, milliseconds, are slow; less than <see cref="QuickFrame"/>, quick.</summary>
        private const float SlowFrame = 45.0f;
        private const float QuickFrame = 20.0f;
        private const float Window = 2000.0f;
        /// <summary>Loading and the first frames are always slow.</summary>
        private const float Warmup = 4000.0f;
        /// <summary>After a change its new targets are made: those frames tell nothing.</summary>
        private const float Settle = 500.0f;
        /// <summary>A lower resolution must take at least this share off the frame to be worth its blur.</summary>
        private const float WorthIt = 0.08f;
        /// <summary>Windows before the resolution is tried again after it did not help.</summary>
        private const int TryPixelsAgain = 30;
        private const int SlowClimb = 10;
        private const int SlowestClimb = 160;
        private static readonly float[] Scales = [1.0f, 0.75f, 0.55f, 0.4f];

        private enum Change { None, FewerPixels, MorePixels, HigherLevel }

        private ManaQualityLevel _start;
        private bool _levelHeld;
        private bool _pixelsHeld;
        private ManaQualityLevel _best = ManaQualityLevel.High;
        private int _step;
        private float _wait = Warmup;
        private float _time;
        private int _frames;
        private int _quick;
        // Soon at first, as loading may have caused the drop; slower once a climb has failed.
        private int _toClimb = 2;
        private int _pixelsWait;
        private Change _last;
        private float _before;

        public ManaAutoQuality(ManaQualityLevel start, bool levelHeld = false, bool pixelsHeld = false)
        {
            Restart(start, levelHeld, pixelsHeld);
        }

        public ManaQualityLevel Level { get; private set; }

        /// <summary>The share of the scene's resolution to draw it at.</summary>
        public float Scale => _pixelsHeld ? 1.0f : Scales[_step];

        /// <summary>The average of the last whole window, milliseconds.</summary>
        public float Average { get; private set; }

        /// <summary>Starts over at a level: the player's choice when it is held.</summary>
        public void Restart(ManaQualityLevel start, bool levelHeld, bool pixelsHeld)
        {
            _start = start;
            _levelHeld = levelHeld;
            _pixelsHeld = pixelsHeld;
            _best = ManaQualityLevel.High;
            Level = start;
            _step = LeastStep;
            _toClimb = 2;
            _pixelsWait = 0;
            _last = Change.None;
            Forget();
            _wait = MathF.Max(_wait, Settle);
        }

        // The low level starts under full resolution.
        private int LeastStep => Level == ManaQualityLevel.Low ? 1 : 0;

        /// <summary>One frame. <paramref name="counts"/> is false for one that says nothing: a hidden tab, a pause menu, a loading screen. True when something changed.</summary>
        public bool Frame(float milliseconds, bool counts)
        {
            // Frames near a second apart are a covered window the browser is holding back, or a load, not a slow machine.
            if (!counts || milliseconds <= 0.0f || milliseconds > 900.0f)
            {
                Forget();
                _wait = MathF.Max(_wait, Settle);
                return false;
            }
            if (_wait > 0.0f)
            {
                _wait -= milliseconds;
                return false;
            }
            _time += milliseconds;
            _frames++;
            if (_time < Window || _frames < 3)
            {
                return false;
            }
            Average = _time / _frames;
            Forget();
            var changed = Judge(Average);
            if (changed)
            {
                _wait = Settle;
                _quick = 0;
            }
            return changed;
        }

        private void Forget()
        {
            _time = 0.0f;
            _frames = 0;
        }

        private bool Judge(float average)
        {
            var last = _last;
            _last = Change.None;
            _pixelsWait = Math.Max(0, _pixelsWait - 1);
            if (last == Change.FewerPixels && average > _before * (1.0f - WorthIt))
            {
                _step--;
                _pixelsWait = TryPixelsAgain;
                return true;
            }
            if (last == Change.MorePixels && average > QuickFrame)
            {
                _step++;
                // Each failure waits twice as long: a picture that keeps going soft and sharp is worse than a soft one.
                _toClimb = Math.Clamp(_toClimb * 2, SlowClimb, SlowestClimb);
                return true;
            }
            if (last == Change.HigherLevel && average > QuickFrame)
            {
                _best = Level - 1;
                SetLevel(_best);
                return true;
            }
            if (average > SlowFrame)
            {
                _quick = 0;
                return Lower(average);
            }
            if (average >= QuickFrame)
            {
                _quick = 0;
                return false;
            }
            _quick++;
            return Raise();
        }

        private bool Lower(float average)
        {
            if (!_levelHeld && Level > ManaQualityLevel.Low)
            {
                SetLevel(Level - 1);
                return true;
            }
            if (_pixelsHeld || _pixelsWait > 0 || _step >= Scales.Length - 1)
            {
                return false;
            }
            _before = average;
            _step++;
            _last = Change.FewerPixels;
            return true;
        }

        private bool Raise()
        {
            if (!_pixelsHeld && _step > LeastStep)
            {
                if (_quick < _toClimb)
                {
                    return false;
                }
                _step--;
                _last = Change.MorePixels;
                return true;
            }
            var wait = SlowClimb;
            if (Level < _start)
            {
                wait = _toClimb;
            }
            if (_levelHeld || Level >= _best || _quick < wait)
            {
                return false;
            }
            SetLevel(Level + 1);
            _last = Change.HigherLevel;
            return true;
        }

        private void SetLevel(ManaQualityLevel level)
        {
            var least = LeastStep;
            Level = level;
            if (_step == least || _step < LeastStep)
            {
                _step = LeastStep;
            }
        }
    }
}
