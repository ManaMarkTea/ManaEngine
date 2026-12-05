namespace ManaGeoTools.Code.Planet
{
    /// <summary>
    /// Where a tile's roads meet on the ground: crossings, and roads ending on another (a T). Each road gets a stretch
    /// round the meeting where its paint stops -- all of it through a crossing, the edge line on the joining side for
    /// the road joined -- and the lesser road a stop line where it reaches the other. Shallow meetings (a ramp merging,
    /// a road continuing as another class) are left alone; bridges never meet anything.
    /// </summary>
    public sealed class PlanetRoadJunctions
    {
        /// <summary>No paint inside the stretch.</summary>
        public const int ClearAll = 1;

        /// <summary>No edge line on the +side (the side vector's way) inside the stretch.</summary>
        public const int GapPlus = 2;

        /// <summary>No edge line on the -side inside the stretch.</summary>
        public const int GapMinus = 4;

        /// <summary>A stop line across the road where the stretch begins.</summary>
        public const int Bars = 8;

        /// <summary>The longest stretch kept clear each side of a meeting, in metres; very shallow crossings are capped.</summary>
        public const float MaxReach = 30.0f;

        // Meetings closer to straight than this are merges, not junctions.
        private const float MinSine = 0.34f;

        /// <summary>A stretch of one line kept clear: at <see cref="T"/> along segment <see cref="Segment"/>, <see cref="Reach"/> metres each way.</summary>
        public readonly record struct Mark(int Line, int Segment, float T, float Reach, int Flags);

        private readonly List<Mark>[] _byClass;

        private PlanetRoadJunctions(int classes)
        {
            _byClass = new List<Mark>[classes];
            for (var c = 0; c < classes; c++)
            {
                _byClass[c] = [];
            }
        }

        public IReadOnlyList<Mark> For(int lineClass) => _byClass[lineClass];

        public int Count => _byClass.Sum(marks => marks.Count);

        /// <summary>
        /// The colour.w a road vertex carries: the stretch's reach (whole metres) and flags in the thousands, its signed
        /// distance from the meeting in metres below -- linear along the road, so it interpolates exactly. 0 is no junction.
        /// </summary>
        public static float Pack(float reach, int flags, float distance)
        {
            var whole = Math.Clamp((int)MathF.Ceiling(reach), 1, (int)MaxReach);
            return (whole * 16 + (flags & 15)) * 1000.0f + distance;
        }

        /// <summary>What <see cref="Pack"/> put in, as planet_road.wgsl reads it.</summary>
        public static (float Reach, int Flags, float Distance) Unpack(float packed)
        {
            var key = MathF.Floor((packed + 500.0f) / 1000.0f);
            var distance = packed - key * 1000.0f;
            var k = (int)key;
            return (k / 16, k % 16, distance);
        }

        /// <param name="points">Lines by class, in one frame (a tile's, round its origin).</param>
        /// <param name="atGrade">Whether a class is on the ground (not a bridge).</param>
        /// <param name="halfWidthMetres">Half a class's drawn width.</param>
        /// <param name="rank">Importance, 0 the most: the lesser road (or both, when equal) gets the stop lines; -1 never does.</param>
        /// <param name="up">The way up at the tile.</param>
        public static PlanetRoadJunctions Find(Vector3[][][] points, Func<int, bool> atGrade, Func<int, float> halfWidthMetres,
            Func<int, int> rank, float metresPerUnit, Vector3 up)
        {
            var junctions = new PlanetRoadJunctions(points.Length);
            up = Vector3.Normalize(up);
            var east = Vector3.Cross(up, MathF.Abs(up.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            east = Vector3.Normalize(east);
            var north = Vector3.Cross(east, up);
            Vector2 Flat(Vector3 p) => new(Vector3.Dot(p, east), Vector3.Dot(p, north));

            // Every at-grade segment, bucketed on a grid so only near ones are tested against each other.
            var segments = new List<(int Class, int Line, int Segment, Vector2 A, Vector2 B)>();
            var lineIds = new Dictionary<(int, int), int>();
            for (var c = 0; c < points.Length; c++)
            {
                if (!atGrade(c))
                {
                    continue;
                }
                for (var l = 0; l < points[c].Length; l++)
                {
                    var line = points[c][l];
                    lineIds[(c, l)] = lineIds.Count;
                    for (var s = 0; s + 1 < line.Length; s++)
                    {
                        segments.Add((c, l, s, Flat(line[s]), Flat(line[s + 1])));
                    }
                }
            }
            if (segments.Count == 0)
            {
                return junctions;
            }

            var cell = 60.0f / metresPerUnit;
            var grid = new Dictionary<(int, int), List<int>>();
            for (var i = 0; i < segments.Count; i++)
            {
                var (_, _, _, a, b) = segments[i];
                var min = Vector2.Min(a, b);
                var max = Vector2.Max(a, b);
                for (var x = (int)MathF.Floor(min.X / cell); x <= (int)MathF.Floor(max.X / cell); x++)
                {
                    for (var y = (int)MathF.Floor(min.Y / cell); y <= (int)MathF.Floor(max.Y / cell); y++)
                    {
                        if (!grid.TryGetValue((x, y), out var list))
                        {
                            list = [];
                            grid[(x, y)] = list;
                        }
                        list.Add(i);
                    }
                }
            }

            // Where two lines meet, once per pair and place: a shared junction node shows up at both segments round it.
            var meetings = new List<(int First, int Second, int LineA, int LineB, Vector2 At, float TA, float TB)>();
            var tested = new HashSet<(int, int)>();
            var merge = 2.0f / metresPerUnit;
            foreach (var bucket in grid.Values)
            {
                for (var i = 0; i < bucket.Count; i++)
                {
                    for (var j = i + 1; j < bucket.Count; j++)
                    {
                        var first = segments[bucket[i]];
                        var second = segments[bucket[j]];
                        if (first.Class == second.Class && first.Line == second.Line)
                        {
                            continue;
                        }
                        var pair = (Math.Min(bucket[i], bucket[j]), Math.Max(bucket[i], bucket[j]));
                        if (!tested.Add(pair) || !Intersect(first.A, first.B, second.A, second.B, out var t, out var u))
                        {
                            continue;
                        }
                        var at = Vector2.Lerp(first.A, first.B, t);
                        var lineA = lineIds[(first.Class, first.Line)];
                        var lineB = lineIds[(second.Class, second.Line)];
                        var known = meetings.Any(m => ((m.LineA == lineA && m.LineB == lineB) || (m.LineA == lineB && m.LineB == lineA))
                            && Vector2.Distance(m.At, at) < merge);
                        if (!known)
                        {
                            meetings.Add((bucket[i], bucket[j], lineA, lineB, at, t, u));
                        }
                    }
                }
            }

            foreach (var (firstIndex, secondIndex, _, _, _, ta, tb) in meetings)
            {
                var a = segments[firstIndex];
                var b = segments[secondIndex];
                var lineA = points[a.Class][a.Line];
                var lineB = points[b.Class][b.Line];
                var endA = Ends(lineA.Length, a.Segment, ta);
                var endB = Ends(lineB.Length, b.Segment, tb);
                if (endA && endB)
                {
                    // Two ends at one place: a road changing class, or a corner -- nothing to paint round.
                    continue;
                }
                var dirA = Direction(lineA, a.Segment, ta, Flat);
                var dirB = Direction(lineB, b.Segment, tb, Flat);
                var sine = MathF.Abs(dirA.X * dirB.Y - dirA.Y * dirB.X);
                if (sine < MinSine)
                {
                    continue;
                }
                var cosine = MathF.Abs(Vector2.Dot(dirA, dirB));
                var halfA = halfWidthMetres(a.Class);
                var halfB = halfWidthMetres(b.Class);
                // How far along each road the other's ribbon covers its centre and edges, and a little more.
                var reachA = MathF.Min(MaxReach, (halfB + halfA * cosine) / sine + 0.5f);
                var reachB = MathF.Min(MaxReach, (halfA + halfB * cosine) / sine + 0.5f);
                var barsA = rank(a.Class) >= 0 && rank(a.Class) >= rank(b.Class);
                var barsB = rank(b.Class) >= 0 && rank(b.Class) >= rank(a.Class);

                if (!endA && !endB)
                {
                    junctions.Add(a.Class, a.Line, a.Segment, ta, reachA, ClearAll | Bar(barsA));
                    junctions.Add(b.Class, b.Line, b.Segment, tb, reachB, ClearAll | Bar(barsB));
                }
                else if (endA)
                {
                    junctions.Add(a.Class, a.Line, a.Segment, ta, reachA, ClearAll | Bar(barsA));
                    junctions.Add(b.Class, b.Line, b.Segment, tb, reachB, SideOf(lineA, a.Segment, ta, lineB, b.Segment, tb, up));
                }
                else
                {
                    junctions.Add(b.Class, b.Line, b.Segment, tb, reachB, ClearAll | Bar(barsB));
                    junctions.Add(a.Class, a.Line, a.Segment, ta, reachA, SideOf(lineB, b.Segment, tb, lineA, a.Segment, ta, up));
                }
            }
            return junctions;
        }

        private void Add(int lineClass, int line, int segment, float t, float reach, int flags)
        {
            _byClass[lineClass].Add(new Mark(line, segment, t, reach, flags));
        }

        private static int Bar(bool bars)
        {
            if (bars)
            {
                return Bars;
            }
            return 0;
        }

        // At the line's first or last point.
        private static bool Ends(int length, int segment, float t)
        {
            return (segment == 0 && t < 1e-3f) || (segment == length - 2 && t > 1.0f - 1e-3f);
        }

        // The line's way through the meeting: at a shared vertex, the average of the segments either side.
        private static Vector2 Direction(Vector3[] line, int segment, float t, Func<Vector3, Vector2> flat)
        {
            var from = segment;
            var to = segment + 1;
            if (t > 1.0f - 1e-3f && segment + 2 < line.Length)
            {
                to = segment + 2;
            }
            else if (t < 1e-3f && segment > 0)
            {
                from = segment - 1;
            }
            var direction = flat(line[to]) - flat(line[from]);
            if (direction.LengthSquared() < 1e-20f)
            {
                return Vector2.UnitX;
            }
            return Vector2.Normalize(direction);
        }

        // Which edge of the joined road the ending road comes in on.
        private static int SideOf(Vector3[] ending, int endingSegment, float endingT, Vector3[] joined, int segment, float t, Vector3 up)
        {
            var far = ending[^1];
            if (endingSegment == ending.Length - 2 && endingT > 0.5f)
            {
                far = ending[0];
            }
            var at = Vector3.Lerp(joined[segment], joined[segment + 1], t);
            var tangent = joined[segment + 1] - joined[segment];
            var side = Vector3.Cross(tangent, up);
            if (Vector3.Dot(far - at, side) > 0.0f)
            {
                return GapPlus;
            }
            return GapMinus;
        }

        // Segments ab and cd: where they cross (or touch), as shares t along ab and u along cd.
        private static bool Intersect(Vector2 a, Vector2 b, Vector2 c, Vector2 d, out float t, out float u)
        {
            t = 0.0f;
            u = 0.0f;
            var r = b - a;
            var s = d - c;
            var denominator = r.X * s.Y - r.Y * s.X;
            if (MathF.Abs(denominator) < 1e-20f)
            {
                return false;
            }
            var ac = c - a;
            t = (ac.X * s.Y - ac.Y * s.X) / denominator;
            u = (ac.X * r.Y - ac.Y * r.X) / denominator;
            const float slack = 1e-4f;
            if (t < -slack || t > 1.0f + slack || u < -slack || u > 1.0f + slack)
            {
                return false;
            }
            t = Math.Clamp(t, 0.0f, 1.0f);
            u = Math.Clamp(u, 0.0f, 1.0f);
            return true;
        }
    }
}
