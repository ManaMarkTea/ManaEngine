using System.Numerics;

namespace ManaCore.Graphics
{
    /// <summary>
    /// How much of something standing between a camera and what it follows (<see cref="ManaCameraData.Subject"/>) is dithered
    /// away, so the subject shows through it. It comes and goes with distance from the line of sight, never at once.
    /// </summary>
    public static class ManaViewClearing
    {
        // ---- Tuning ----
        /// <summary>The most dithered away: what is left shows there is still something there.</summary>
        public const float MostHidden = 0.85f;
        /// <summary>Clear space kept either side of the line of sight, metres: about half a car.</summary>
        public const float Margin = 1.0f;
        /// <summary>Over how many metres further out it fades back in.</summary>
        public const float Edge = 2.0f;

        /// <summary>The share to dither away of a thing standing at a place (xyz its foot, w how far it reaches round it); 0 without a subject.</summary>
        public static float Share(in ManaCameraData camera, Vector4 stand)
        {
            if (camera.Subject is not { } subject)
            {
                return 0.0f;
            }
            var eye = new Vector2(camera.Position.X, camera.Position.Z);
            var line = new Vector2(subject.X, subject.Z) - eye;
            var foot = new Vector2(stand.X, stand.Z) - eye;
            var length = line.Length();
            if (length < 0.01f)
            {
                return 0.0f;
            }
            var along = Vector2.Dot(foot, line) / length;
            var aside = Vector2.Distance(foot, line * Math.Clamp(along / length, 0.0f, 1.0f));
            var share = 1.0f - Smooth((aside - stand.W - Margin) / Edge);
            // Past the subject it is behind it, not in the way.
            return MostHidden * share * (1.0f - Smooth((along - length) / Edge));
        }

        /// <summary>Whether anything in a box could be in the way; false costs next to nothing.</summary>
        public static bool Reaches(in ManaCameraData camera, (Vector3 Min, Vector3 Max) bounds)
        {
            if (camera.Subject is not { } subject)
            {
                return false;
            }
            const float Reach = Margin + Edge;
            var low = Vector3.Min(camera.Position, subject);
            var high = Vector3.Max(camera.Position, subject);
            return bounds.Min.X <= high.X + Reach && bounds.Max.X >= low.X - Reach && bounds.Min.Z <= high.Z + Reach && bounds.Max.Z >= low.Z - Reach;
        }

        private static float Smooth(float t)
        {
            t = Math.Clamp(t, 0.0f, 1.0f);
            return t * t * (3.0f - 2.0f * t);
        }
    }
}
