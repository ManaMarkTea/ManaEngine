namespace Mana.Code.Recording
{
    /// <summary>
    /// A replay's clock: plays, pauses, runs at any speed and jumps anywhere. One can drive any number of
    /// <see cref="ManaRecording{T}"/>s, each sampled at <see cref="Time"/>, so they all stay together under one scrubber.
    /// </summary>
    public sealed class ManaPlayback
    {
        public float Duration { get; private set; }

        public float Time { get; private set; }

        public bool Playing { get; set; }

        public float Speed { get; set; } = 1.0f;

        public bool AtEnd => Time >= Duration;

        /// <summary>Loads a new length, back at the beginning.</summary>
        public void Reset(float duration, bool play = true)
        {
            Duration = MathF.Max(0.0f, duration);
            Time = 0.0f;
            Playing = play;
        }

        /// <summary>A longer or shorter set of recordings, without losing the place.</summary>
        public void Resize(float duration)
        {
            Duration = MathF.Max(0.0f, duration);
            Time = MathF.Min(Time, Duration);
        }

        public void Seek(float seconds)
        {
            if (float.IsFinite(seconds))
            {
                Time = Math.Clamp(seconds, 0.0f, Duration);
            }
        }

        /// <summary>Plays or pauses; from the end, plays again from the beginning.</summary>
        public void Toggle()
        {
            if (!Playing && AtEnd)
            {
                Time = 0.0f;
            }
            Playing = !Playing;
        }

        public void Tick(float seconds)
        {
            // With nothing loaded yet it waits, to start once there is something (Resize).
            if (!Playing || Duration <= 0.0f)
            {
                return;
            }
            Seek(Time + seconds * Speed);
            if (AtEnd)
            {
                Playing = false;
            }
        }
    }
}
