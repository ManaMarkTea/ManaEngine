namespace Mana.Code.Roads
{
    /// <summary>One point a road passes through. A <see cref="Width"/> of 0 is as wide as its lanes need.</summary>
    public readonly record struct ManaRoadKnot(Vector3 Position, int Lanes = 2, float Width = 0.0f);

    public sealed record ManaRoadPathSettings
    {
        public float LaneWidth { get; init; } = 3.5f;

        /// <summary>Metres over which the road widens or narrows to another number of lanes, midway between two points.</summary>
        public float Taper { get; init; } = 24.0f;

        /// <summary>The last point joins the first.</summary>
        public bool Loop { get; init; }

        /// <summary>Bank per unit of curvature (1/m), and the most the road may tilt, degrees.</summary>
        public float BankPerCurvature { get; init; } = 2.5f;
        public float MaxBankDegrees { get; init; } = 7.0f;

        /// <summary>The ground's height at an x, z, or null where there is none. Null leaves the road at its points' heights.</summary>
        public Func<float, float, float?>? Ground { get; init; }

        /// <summary>How far the road lies above the ground at the least, and what it must clear beyond its own edge, metres.</summary>
        public float Lift { get; init; } = 0.05f;
        public float Verge { get; init; }
    }

    /// <summary>
    /// A road's centreline: a Catmull-Rom spline through its points, sampled about every metre, with the width, lanes,
    /// bank and height at each sample. Plain data with no engine in it, so tests and games can measure a road.
    /// </summary>
    public sealed class ManaRoadPath
    {
        // ---- Tuning ----
        private const float Step = 1.0f;
        private const int Dense = 48;
        /// <summary>Samples either side over which the ground's bumps and the bends' bank are evened out.</summary>
        private const int Smooth = 6;
        private const float Crown = 0.05f;

        private ManaRoadPath(int count, float spacing, bool loop)
        {
            Spacing = spacing;
            Loop = loop;
            Centers = new Vector3[count];
            Tangents = new Vector2[count];
            Widths = new float[count];
            Slopes = new float[count];
            Lanes = new ManaRoadLanes[count];
        }

        /// <summary>The samples. On a loop the last is the first again.</summary>
        public Vector3[] Centers { get; }

        /// <summary>The way the road runs at each sample (x, z), unit length.</summary>
        public Vector2[] Tangents { get; }
        public float[] Widths { get; }

        /// <summary>Rise per metre toward the right.</summary>
        public float[] Slopes { get; }
        public ManaRoadLanes[] Lanes { get; }

        /// <summary>Metres between samples: close to one, so that the last falls on the last point.</summary>
        public float Spacing { get; }
        public bool Loop { get; }
        public int Count => Centers.Length;
        public float Length => (Count - 1) * Spacing;

        /// <summary>How much higher the road is down its middle than at its edges, metres.</summary>
        internal float CrownHeight { get; set; } = Crown;

        public Vector3 Right(int i) => new(-Tangents[i].Y, 0.0f, Tangents[i].X);

        /// <summary>The road's surface <paramref name="offset"/> metres right of the centre, as if it went on past its edges.</summary>
        public Vector3 At(int i, float offset)
        {
            var across = Math.Clamp(offset / (Widths[i] * 0.5f), -1.0f, 1.0f);
            var rise = offset * Slopes[i] + CrownHeight * (1.0f - across * across);
            return Centers[i] + Right(i) * offset + new Vector3(0.0f, rise, 0.0f);
        }

        public Vector3 Normal(int i)
        {
            var a = Centers[Before(i)];
            var b = Centers[After(i)];
            return Vector3.Normalize(Vector3.Cross(Right(i) + new Vector3(0.0f, Slopes[i], 0.0f), b - a));
        }

        /// <summary>The road through these points, or null when they are too few or too close together to be one.</summary>
        public static ManaRoadPath? Build(IReadOnlyList<ManaRoadKnot> knots, ManaRoadPathSettings settings)
        {
            var loop = settings.Loop && knots.Count >= 3;
            var segments = knots.Count - 1;
            if (loop)
            {
                segments = knots.Count;
            }
            if (segments < 1)
            {
                return null;
            }

            var points = knots.Select(knot => knot.Position).ToArray();
            var ends = new float[segments + 1];
            var last = points[0];
            foreach (var (position, along) in Trace(points, loop))
            {
                var segment = (int)MathF.Ceiling(along);
                ends[segment] = MathF.Max(ends[segment], ends[Math.Max(segment - 1, 0)]) + Flat(last, position);
                last = position;
            }
            var length = ends[^1];
            if (!(length >= Step * 2.0f))
            {
                return null;
            }

            var count = (int)MathF.Round(length / Step) + 1;
            var path = new ManaRoadPath(count, length / (count - 1), loop);
            var (centers, alongs) = Sample(points, path.Spacing, loop);
            for (var i = 0; i < count; i++)
            {
                // The last sample is the last point, however the additions rounded on the way there.
                var along = (float)segments;
                path.Centers[i] = last;
                if (i < count - 1 && i < centers.Length)
                {
                    along = alongs[i];
                    path.Centers[i] = centers[i];
                }
                var segment = Math.Min((int)along, segments - 1);
                path.SetWidth(i, knots[segment], knots[(segment + 1) % knots.Count], MathF.Min(i * path.Spacing, length), ends[segment], ends[segment + 1], settings);
            }
            path.SetTangents();
            path.SetHeights(settings);
            return path;
        }

        /// <summary>
        /// The spline through these points, sampled every <paramref name="spacing"/> metres along the ground, with each
        /// sample's place among the points (2.5 is midway from the third to the fourth). What is left over at the end,
        /// less than one spacing, is dropped.
        /// </summary>
        public static (Vector3[] Centers, float[] Alongs) Sample(IReadOnlyList<Vector3> points, float spacing, bool loop = false)
        {
            var dense = Trace(points, loop);
            var centers = new List<Vector3> { dense[0].Position };
            var alongs = new List<float> { 0.0f };
            var travelled = 0.0f;
            var next = spacing;
            for (var i = 1; i < dense.Count; i++)
            {
                var a = dense[i - 1];
                var b = dense[i];
                var step = Flat(a.Position, b.Position);
                while (travelled + step >= next)
                {
                    var u = (next - travelled) / MathF.Max(step, 1e-6f);
                    centers.Add(Vector3.Lerp(a.Position, b.Position, u));
                    alongs.Add(a.Along + (b.Along - a.Along) * u);
                    next += spacing;
                }
                travelled += step;
            }
            return (centers.ToArray(), alongs.ToArray());
        }

        /// <summary>The spline in many small steps, not evenly spaced.</summary>
        private static List<(Vector3 Position, float Along)> Trace(IReadOnlyList<Vector3> points, bool loop)
        {
            var n = points.Count;
            var segments = n - 1;
            if (loop)
            {
                segments = n;
            }
            Vector3 P(int i)
            {
                if (loop)
                {
                    return points[(i % n + n) % n];
                }
                // Past the ends the points are mirrored, so the spline reaches both.
                if (i < 0)
                {
                    return 2.0f * points[0] - points[1];
                }
                if (i >= n)
                {
                    return 2.0f * points[n - 1] - points[n - 2];
                }
                return points[i];
            }
            var dense = new List<(Vector3 Position, float Along)>(segments * Dense + 1);
            for (var i = 0; i < segments; i++)
            {
                for (var k = 0; k < Dense; k++)
                {
                    var t = k / (float)Dense;
                    dense.Add((CatmullRom(P(i - 1), P(i), P(i + 1), P(i + 2), t), i + t));
                }
            }
            dense.Add((P(segments), segments));
            return dense;
        }

        /// <summary>
        /// A road a game has already worked out, sample by sample: its centres, full widths, rise per metre to the right
        /// and, if it has them, lanes (2.5 is midway from two to three). <paramref name="lift"/> raises what is drawn.
        /// </summary>
        public static ManaRoadPath FromSamples(IReadOnlyList<Vector3> centers, IReadOnlyList<float> widths, IReadOnlyList<float> slopes,
            IReadOnlyList<float>? lanes, float spacing, float lift = 0.0f)
        {
            var path = new ManaRoadPath(centers.Count, spacing, false);
            for (var i = 0; i < path.Count; i++)
            {
                path.Centers[i] = centers[i] + new Vector3(0.0f, lift, 0.0f);
                path.Widths[i] = widths[i];
                path.Slopes[i] = slopes[i];
                path.Lanes[i] = new ManaRoadLanes(1, 1, 0.0f);
                if (lanes != null && i < lanes.Count)
                {
                    var whole = (int)MathF.Floor(lanes[i]);
                    path.Lanes[i] = new ManaRoadLanes(whole, whole + 1, lanes[i] - whole);
                }
            }
            path.SetTangents();
            return path;
        }

        private void SetWidth(int i, ManaRoadKnot from, ManaRoadKnot to, float s, float start, float end, ManaRoadPathSettings settings)
        {
            var fromLanes = Math.Max(1, from.Lanes);
            var toLanes = Math.Max(1, to.Lanes);
            var over = MathF.Max(end - start, 1e-3f);
            if (fromLanes != toLanes)
            {
                over = MathF.Min(over, MathF.Max(settings.Taper, 1.0f));
            }
            var t = SmoothStep((s - (start + end) * 0.5f) / over + 0.5f);
            Lanes[i] = new ManaRoadLanes(fromLanes, toLanes, t);
            Widths[i] = float.Lerp(Width(from, fromLanes, settings), Width(to, toLanes, settings), t);
        }

        private static float Width(ManaRoadKnot knot, int lanes, ManaRoadPathSettings settings)
        {
            if (knot.Width > 0.0f)
            {
                return MathF.Max(knot.Width, 0.5f);
            }
            return lanes * MathF.Max(settings.LaneWidth, 0.5f);
        }

        private void SetTangents()
        {
            for (var i = 0; i < Count; i++)
            {
                var a = Centers[Before(i)];
                var b = Centers[After(i)];
                var way = new Vector2(b.X - a.X, b.Z - a.Z);
                if (way.LengthSquared() > 1e-8f)
                {
                    Tangents[i] = Vector2.Normalize(way);
                }
                else if (i > 0)
                {
                    Tangents[i] = Tangents[i - 1];
                }
                else
                {
                    Tangents[i] = Vector2.UnitY;
                }
            }
        }

        private void SetHeights(ManaRoadPathSettings settings)
        {
            var most = MathF.Tan(Math.Clamp(settings.MaxBankDegrees, 0.0f, 45.0f) * MathF.PI / 180.0f);
            var bank = new float[Count];
            for (var i = 0; i < Count; i++)
            {
                var a = Tangents[Before(i)];
                var b = Tangents[After(i)];
                // Positive when it turns left, which lifts the right (outer) side.
                bank[i] = (a.Y * b.X - a.X * b.Y) / (2.0f * Spacing) * settings.BankPerCurvature;
            }
            bank = Blur(Blur(bank));

            var heights = new float[Count];
            var covered = false;
            for (var i = 0; i < Count; i++)
            {
                heights[i] = Centers[i].Y;
                if (settings.Ground == null)
                {
                    continue;
                }
                var half = Widths[i] * 0.5f;
                var left = Under(settings.Ground, i, -half);
                var right = Under(settings.Ground, i, half);
                if (Under(settings.Ground, i, 0.0f) is { } middle && left != null && right != null)
                {
                    covered = true;
                    heights[i] = (left.Value + middle + right.Value) / 3.0f;
                    bank[i] += (right.Value - left.Value) / Widths[i];
                }
            }
            if (covered)
            {
                heights = Blur(Blur(heights));
                bank = Blur(bank);
            }
            for (var i = 0; i < Count; i++)
            {
                Slopes[i] = Math.Clamp(bank[i], -most, most);
                Centers[i].Y = heights[i];
            }
            if (covered)
            {
                Clear(settings);
            }
        }

        /// <summary>Lifts the road wherever the ground would come through it, easing up to each rise and down after it.</summary>
        private void Clear(ManaRoadPathSettings settings)
        {
            var needed = new float[Count];
            for (var i = 0; i < Count; i++)
            {
                var reach = Widths[i] * 0.5f + settings.Verge;
                var columns = Math.Max(2, (int)MathF.Ceiling(reach * 4.0f));
                for (var c = 0; c <= columns; c++)
                {
                    var offset = -reach + 2.0f * reach * c / columns;
                    if (Under(settings.Ground!, i, offset) is { } ground)
                    {
                        // Against the flat of the road: the crown is not counted on.
                        needed[i] = MathF.Max(needed[i], ground + settings.Lift - Centers[i].Y - offset * Slopes[i]);
                    }
                }
            }
            // The most needed nearby, then its mean: never less than the sample itself needs.
            var most = new float[Count];
            for (var i = 0; i < Count; i++)
            {
                for (var k = -Smooth; k <= Smooth; k++)
                {
                    most[i] = MathF.Max(most[i], needed[Near(i + k)]);
                }
            }
            most = Blur(most);
            for (var i = 0; i < Count; i++)
            {
                Centers[i].Y += most[i];
            }
        }

        private float? Under(Func<float, float, float?> ground, int i, float offset)
        {
            var at = Centers[i] + Right(i) * offset;
            return ground(at.X, at.Z);
        }

        private int Before(int i) => Near(i - 1);

        private int After(int i) => Near(i + 1);

        // On a loop the last sample is the first again, so a step past either end skips it.
        private int Near(int i)
        {
            if (!Loop)
            {
                return Math.Clamp(i, 0, Count - 1);
            }
            var round = Count - 1;
            return (i % round + round) % round;
        }

        private float[] Blur(float[] values)
        {
            var result = new float[values.Length];
            for (var i = 0; i < values.Length; i++)
            {
                var sum = 0.0f;
                for (var k = -Smooth; k <= Smooth; k++)
                {
                    sum += values[Near(i + k)];
                }
                result[i] = sum / (2 * Smooth + 1);
            }
            return result;
        }

        private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

        internal static float SmoothStep(float t)
        {
            t = Math.Clamp(t, 0.0f, 1.0f);
            return t * t * (3.0f - 2.0f * t);
        }

        private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            var t2 = t * t;
            var t3 = t2 * t;
            return 0.5f * (2.0f * p1 + (p2 - p0) * t + (2.0f * p0 - 5.0f * p1 + 4.0f * p2 - p3) * t2 + (3.0f * p1 - p0 - 3.0f * p2 + p3) * t3);
        }
    }

    /// <summary>The lanes at a sample: how many the road had, how many it is changing to, and how far along that it is.</summary>
    public readonly record struct ManaRoadLanes(int From, int To, float Share)
    {
        /// <summary>The number of lanes, part ones too while it changes.</summary>
        public float Count => float.Lerp(From, To, Share);

        public bool Changing => From != To && Share > 0.0f && Share < 1.0f;

        public int Nearest
        {
            get
            {
                if (Share < 0.5f)
                {
                    return From;
                }
                return To;
            }
        }

        /// <summary>
        /// Where the lanes part, in lanes from the centre. While the number changes only the lines both ends share are
        /// left, so none jumps sideways.
        /// </summary>
        public IEnumerable<float> Dividers()
        {
            var (from, to, changing) = (From, To, Changing);
            var first = to;
            if (Share <= 0.0f || changing)
            {
                first = from;
            }
            for (var k = 1; k < first; k++)
            {
                var at = k - first * 0.5f;
                if (!changing || (MathF.Abs(at) < to * 0.5f - 0.25f && (from - to) % 2 == 0))
                {
                    yield return at;
                }
            }
        }
    }
}
