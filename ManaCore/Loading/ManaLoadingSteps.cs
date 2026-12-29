namespace ManaCore.Loading
{
    /// <summary>
    /// Loading done a piece at a time on the frame's own thread. Each piece hands back how far it has come, and whoever runs
    /// it may draw a frame before asking for the next: the one way a bar can move while the world is built, above all in a
    /// browser, which has no other thread.
    /// </summary>
    public static class ManaLoadingSteps
    {
        /// <summary>Does all of it at once, for a caller with no screen to draw meanwhile.</summary>
        public static void Finish(this IEnumerable<ManaLoadingProgress> steps)
        {
            foreach (var _ in steps)
            {
            }
        }

        /// <summary>The same steps as part of something longer, from one share of it to another.</summary>
        public static IEnumerable<ManaLoadingProgress> Within(this IEnumerable<ManaLoadingProgress> steps, float from, float to)
        {
            foreach (var step in steps)
            {
                yield return step with { Fraction = from + (to - from) * Math.Clamp(step.Fraction, 0.0f, 1.0f) };
            }
        }

        /// <summary>
        /// Goes on for about a frame's worth, reporting where it got to. Always at least one step. False when there are none left.
        /// </summary>
        public static bool Advance(this IEnumerator<ManaLoadingProgress> steps, IProgress<ManaLoadingProgress> progress)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var told = steps.Current.Status;
            do
            {
                if (!steps.MoveNext())
                {
                    return false;
                }
                progress.Report(steps.Current);
                // A step's name is drawn before its work is done, so the screen says what is being waited for.
                if (told != steps.Current.Status)
                {
                    // What a step took is the time from its line to the next.
                    ManaCore.Diagnostics.ManaLog.WriteDiagnosticElapsed($"Loading at {steps.Current.Fraction * 100.0f:0}%: {steps.Current.Status}.");
                    return true;
                }
            }
            while (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds < FrameMilliseconds);
            return true;
        }

        // Long enough that drawing the screen costs little of the wait, short enough that the bar looks alive.
        private const double FrameMilliseconds = 40.0;
    }
}
