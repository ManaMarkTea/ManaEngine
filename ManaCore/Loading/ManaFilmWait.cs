namespace ManaCore.Loading
{
    /// <summary>
    /// Lets a recording wait for what loads in the background. A take is not made in real time, so nothing in it need show
    /// half loaded: while <see cref="Active"/>, whatever streams calls <see cref="Hold"/> every frame it still has work
    /// under way, and may drop the limits that keep play smooth. The script runner films a frame only once nobody holds it.
    /// Main thread only.
    /// </summary>
    public static class ManaFilmWait
    {
        /// <summary>A take with record's "settle" is being filmed.</summary>
        public static bool Active { get; set; }

        /// <summary>
        /// A rehearsed take is being filmed: whatever has loaded stays as it is until the take ends, neither let go nor
        /// swapped for something coarser as the camera draws back, so nothing in the picture changes detail.
        /// </summary>
        public static bool Keep { get; set; }

        private static string? _reason;

        /// <summary>Not ready to be filmed this frame; <paramref name="reason"/> names what is waited for, for the log.</summary>
        public static void Hold(string reason)
        {
            if (Active)
            {
                _reason = reason;
            }
        }

        /// <summary>What held since the last call; null when nothing did.</summary>
        public static string? Take()
        {
            var reason = _reason;
            _reason = null;
            return reason;
        }
    }
}
