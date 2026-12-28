namespace Mana.Code.Roads
{
    /// <summary>Which roads get a stop line where they reach a junction.</summary>
    public enum ManaRoadStops
    {
        /// <summary>Those that end at it, when another runs through; otherwise all of them.</summary>
        Joining,
        All,
        None
    }

    /// <summary>A road a junction may join: its mesher, and its frame's place in the junction's.</summary>
    public readonly record struct ManaRoadApproach(ManaRoadMesher Mesher, Matrix4x4 Place, bool OneWay = false);

    public sealed record ManaRoadJunctionSettings
    {
        /// <summary>A road passing or ending within this many metres of the middle joins, unless it is more than <see cref="Storey"/> above or below.</summary>
        public float Reach { get; init; } = 8.0f;

        /// <summary>Metres the corners' curves start before the roads' edges would meet.</summary>
        public float Corner { get; init; } = 6.0f;
        public ManaRoadStops Stops { get; init; }

        /// <summary>The furthest the roads may be cut back, metres, whatever the corners would like: another junction is beyond.</summary>
        public float Room { get; init; } = 60.0f;

        /// <summary>Zebra crossings over the roads that have pavements.</summary>
        public bool Crossings { get; init; } = true;
        public float BlendScale { get; init; } = 1.0f;

        /// <summary>The surface's height at an x, z, for a game whose cars drive on a height of its own; null lays it from road to road.</summary>
        public Func<float, float, float>? Height { get; init; }

        public const float Storey = 4.0f;
    }

    /// <summary>
    /// Where roads meet: each is cut short of the middle, and one surface laid between the cuts with rounded corners, edged
    /// as the widest road is. Plain data, as the roads themselves are.
    /// </summary>
    public sealed class ManaRoadJunction
    {
        // ---- Tuning ----
        /// <summary>Corners sharper than this are treated as this sharp, or the roads would be cut back without end (radians).</summary>
        private const float SharpestCorner = 0.45f;
        /// <summary>Two roads this near to straight on need no corner between them (radians).</summary>
        private const float Straight = 3.0f;
        /// <summary>A road left with fewer samples than this past the junction ends in it.</summary>
        private const int Stub = 4;
        private const float CurveMetres = 0.75f;
        private const float RingMetres = 1.0f;
        /// <summary>Metres over which each road's own colours run out into the junction's.</summary>
        private const float ColorRun = 3.0f;
        private const float Lift = 0.05f;
        private const float CornerWidth = 2.0f;
        private const float PaintLift = 0.02f;
        private const float StopWidth = 0.4f;
        private const float StripeWidth = 0.5f;
        private const float CrossingFrom = 0.8f;
        private const float CrossingTo = 3.4f;

        /// <summary>One road leaving the junction from a sample, towards the higher ones (<see cref="Way"/> 1) or the lower (-1).</summary>
        private sealed class Arm
        {
            public required ManaRoadApproach Road;
            public required int Index;
            public required int Sample;
            public required int Way;
            public required bool Ends;
            public Vector3 Away;

            public ManaRoadPath Path => Road.Mesher.Path;
            public Vector3 At(float offset) => Vector3.Transform(Path.At(Sample, offset), Road.Place);

            /// <summary>Its edge on the side turned to from it (1) or before it (-1), going round from x to z.</summary>
            public Vector3 Edge(int side) => At(side * Way * Path.Widths[Sample] * 0.5f);

            /// <summary>The road's surface this many metres off from the junction.</summary>
            public Vector3 Along(float metres, float offset)
            {
                var steps = metres / Path.Spacing;
                var from = Math.Clamp(Sample + Way * (int)steps, 0, Path.Count - 1);
                var to = Math.Clamp(from + Way, 0, Path.Count - 1);
                return Vector3.Transform(Vector3.Lerp(Path.At(from, offset), Path.At(to, offset), steps - (int)steps), Road.Place);
            }

            public float Length
            {
                get
                {
                    if (Path.Loop || Way > 0)
                    {
                        return (Path.Count - 1 - Sample) * Path.Spacing;
                    }
                    return Sample * Path.Spacing;
                }
            }
        }

        private readonly Vector3 _center;
        private readonly IReadOnlyList<ManaRoadApproach> _roads;
        private readonly ManaRoadJunctionSettings _settings;
        private readonly Func<float, float, float?> _ground;
        private readonly List<ManaRoadCut>[] _cuts;
        private List<Arm> _arms = [];

        private ManaRoadJunction(Vector3 center, IReadOnlyList<ManaRoadApproach> roads, ManaRoadJunctionSettings settings, Func<float, float, float?>? ground)
        {
            _center = center;
            _roads = roads;
            _settings = settings;
            _ground = ground ?? ((_, _) => null);
            _cuts = roads.Select(_ => new List<ManaRoadCut>()).ToArray();
            Look = ManaRoadLook.Of(ManaRoadStyle.Dirt);
        }

        /// <summary>Roads leaving it, counting one that runs through as two.</summary>
        public int Arms => _arms.Count;

        /// <summary>How far from the middle the roads are cut, metres.</summary>
        public float Radius { get; private set; }

        /// <summary>The widest road's, which the junction's surface and corners take.</summary>
        public ManaRoadLook Look { get; private set; }

        /// <summary>What each road given must leave out, in their order; empty for one that does not join.</summary>
        public IReadOnlyList<IReadOnlyList<ManaRoadCut>> Cuts => _cuts;

        public ManaRoadChunk? Chunk { get; private set; }

        /// <summary>The junction of the roads near <paramref name="center"/>, all in its frame; null where fewer than two roads meet.</summary>
        public static ManaRoadJunction? Build(Vector3 center, IReadOnlyList<ManaRoadApproach> roads, ManaRoadJunctionSettings settings, Func<float, float, float?>? ground = null)
        {
            var junction = new ManaRoadJunction(center, roads, settings, ground);
            if (!junction.Meet())
            {
                return null;
            }
            junction.Lay();
            return junction;
        }

        // ---- Which roads, cut where ----

        private bool Meet()
        {
            var near = new List<int>();
            var widest = 0.0f;
            var radius = 0.0f;
            for (var r = 0; r < _roads.Count; r++)
            {
                var path = _roads[r].Mesher.Path;
                var nearest = 0;
                var distance = float.MaxValue;
                for (var i = 0; i < path.Count; i++)
                {
                    var away = Away(r, i);
                    if (away < distance)
                    {
                        (nearest, distance) = (i, away);
                    }
                }
                var at = Vector3.Transform(path.Centers[nearest], _roads[r].Place);
                if (distance > _settings.Reach || MathF.Abs(at.Y - _center.Y) > ManaRoadJunctionSettings.Storey)
                {
                    continue;
                }
                near.Add(r);
                radius = MathF.Max(radius, MathF.Max(path.Widths[nearest] * 0.5f, distance) + 1.0f);
                if (path.Widths[nearest] > widest)
                {
                    widest = path.Widths[nearest];
                    Look = _roads[r].Mesher.Look;
                }
            }
            if (near.Count < 2)
            {
                return false;
            }

            var room = MathF.Max(radius, _settings.Room);
            // Cut further back until every corner has room for its curve.
            for (var round = 0; round < 10; round++)
            {
                FindArms(near, radius);
                var shortage = Shortage();
                if (_arms.Count < 2 || shortage < 0.25f || radius >= room)
                {
                    break;
                }
                radius = MathF.Min(radius + shortage, room);
            }
            Radius = radius;
            return _arms.Count >= 2;
        }

        private float Away(int road, int sample)
        {
            var at = Vector3.Transform(_roads[road].Mesher.Path.Centers[sample], _roads[road].Place);
            return Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(_center.X, _center.Z));
        }

        private void FindArms(List<int> near, float radius)
        {
            _arms = [];
            foreach (var r in near)
            {
                _cuts[r].Clear();
                var path = _roads[r].Mesher.Path;
                var last = path.Count - 1;
                var runs = new List<(int From, int To)>();
                for (var i = 0; i <= last; i++)
                {
                    if (Away(r, i) >= radius)
                    {
                        continue;
                    }
                    if (runs.Count > 0 && runs[^1].To == i - 1)
                    {
                        runs[^1] = (runs[^1].From, i);
                    }
                    else
                    {
                        runs.Add((i, i));
                    }
                }
                foreach (var (from, to) in runs)
                {
                    // An arm starts at the first sample outside. A loop's ends are one place, so a run cut off there has its other arm at the other.
                    var first = Math.Max(from - 1, 0);
                    var end = Math.Min(to + 1, last);
                    if (!path.Loop && first < Stub)
                    {
                        first = 0;
                    }
                    if (!path.Loop && last - end < Stub)
                    {
                        end = last;
                    }
                    _cuts[r].Add(new ManaRoadCut(first, end, first, end));
                    var ends = !path.Loop && (first == 0 || end == last);
                    if (first > 0)
                    {
                        AddArm(r, first, -1, ends);
                    }
                    if (end < last)
                    {
                        AddArm(r, end, 1, ends);
                    }
                }
            }
            _arms.Sort((a, b) => MathF.Atan2(a.Away.Z, a.Away.X).CompareTo(MathF.Atan2(b.Away.Z, b.Away.X)));
        }

        private void AddArm(int road, int sample, int way, bool ends)
        {
            var tangent = _roads[road].Mesher.Path.Tangents[sample];
            var away = Vector3.TransformNormal(new Vector3(tangent.X, 0.0f, tangent.Y) * way, _roads[road].Place);
            away.Y = 0.0f;
            _arms.Add(new Arm { Road = _roads[road], Index = road, Sample = sample, Way = way, Ends = ends, Away = Vector3.Normalize(away) });
        }

        /// <summary>The angle from one arm round to the next.</summary>
        private static float Turn(Arm from, Arm to)
        {
            var angle = MathF.Atan2(to.Away.Z, to.Away.X) - MathF.Atan2(from.Away.Z, from.Away.X);
            if (angle <= 1e-4f)
            {
                angle += MathF.Tau;
            }
            return angle;
        }

        /// <summary>Where the edges of two neighbouring arms would meet, as metres in from each cut.</summary>
        private static (float From, float To) Meeting(Arm from, Arm to)
        {
            var a = from.Edge(1);
            var b = to.Edge(-1);
            var across = from.Away.X * to.Away.Z - from.Away.Z * to.Away.X;
            var gap = b - a;
            // a - u * from.Away == b - v * to.Away
            var u = -(gap.X * to.Away.Z - gap.Z * to.Away.X) / across;
            var v = -(gap.X * from.Away.Z - gap.Z * from.Away.X) / across;
            return (u, v);
        }

        /// <summary>How much further back the roads must be cut for the corner that lacks the most room.</summary>
        private float Shortage()
        {
            // Pavements bend with the corner, so theirs must be wider than they are.
            var corner = MathF.Max(MathF.Max(_settings.Corner, 0.5f), ManaRoadMesher.Verge(Look) * 1.8f);
            var most = 0.0f;
            for (var i = 0; i < _arms.Count; i++)
            {
                var from = _arms[i];
                var to = _arms[(i + 1) % _arms.Count];
                var angle = Turn(from, to);
                if (angle >= Straight)
                {
                    continue;
                }
                angle = MathF.Max(angle, SharpestCorner);
                var room = MathF.Min(corner / MathF.Tan(angle * 0.5f), corner * 2.0f);
                var (u, v) = Meeting(from, to);
                most = MathF.Max(most, MathF.Max(room - u, room - v));
            }
            return most;
        }

        // ---- The surface between them ----

        private void Lay()
        {
            var chunk = new ManaRoadChunk { Center = _center };
            Chunk = chunk;
            var rim = new List<(Vector3 At, Vector3? Normal, Vector3 Color)>();
            var corners = new List<List<Vector3>>();
            for (var i = 0; i < _arms.Count; i++)
            {
                var arm = _arms[i];
                var half = arm.Path.Widths[arm.Sample] * 0.5f;
                var normal = Vector3.Normalize(Vector3.TransformNormal(arm.Path.Normal(arm.Sample), arm.Road.Place));
                var row = arm.Road.Mesher.Row(arm.Sample);
                if (arm.Way < 0)
                {
                    row.Reverse();
                }
                foreach (var (across, color) in row)
                {
                    rim.Add((arm.At(across * half), normal, color));
                }
                var curve = Corner(arm, _arms[(i + 1) % _arms.Count]);
                corners.Add(curve);
                foreach (var at in curve.Skip(1).SkipLast(1))
                {
                    rim.Add((at, null, Surface(at)));
                }
            }

            var middle = Middle(rim.Select(point => point.At).ToList());
            Fill(chunk, rim, middle);
            for (var i = 0; i < _arms.Count; i++)
            {
                EdgeCorner(chunk, _arms[i], _arms[(i + 1) % _arms.Count], corners[i], middle);
            }
            Paint(chunk);
        }

        private Vector3 Surface(Vector3 at) => Look.Plain * ManaRoadMesher.Mottled(Look, at);

        /// <summary>The edge from one arm round to the next: along the first's own edge, a bend, and out along the second's.</summary>
        private List<Vector3> Corner(Arm from, Arm to)
        {
            var a = from.Edge(1);
            var b = to.Edge(-1);
            var (inA, inB) = (a, b);
            var third = Vector3.Distance(a, b) / 3.0f;
            var (u, v) = (third, third);
            if (Turn(from, to) < Straight)
            {
                var meeting = Meeting(from, to);
                if (meeting.From > 0.0f && meeting.To > 0.0f)
                {
                    (u, v) = (meeting.From * 2.0f / 3.0f, meeting.To * 2.0f / 3.0f);
                }
            }
            inA -= from.Away * u;
            inB -= to.Away * v;
            var count = Math.Clamp((int)MathF.Ceiling((Vector3.Distance(a, inA) + Vector3.Distance(inA, inB) + Vector3.Distance(inB, b)) / CurveMetres), 3, 120);
            var verge = ManaRoadMesher.Verge(Look);
            var curve = new List<Vector3>();
            for (var i = 0; i <= count; i++)
            {
                var t = i / (float)count;
                var s = 1.0f - t;
                var at = s * s * s * a + 3.0f * s * s * t * inA + 3.0f * s * t * t * inB + t * t * t * b;
                at.Y = float.Lerp(a.Y, b.Y, ManaRoadPath.SmoothStep(t));
                if (i > 0 && i < count)
                {
                    at.Y = Clear(at);
                    if (verge > 0.0f)
                    {
                        var along = 3.0f * s * s * (inA - a) + 6.0f * s * t * (inB - inA) + 3.0f * t * t * (b - inB);
                        // Out of the junction: the way round has the middle on its right.
                        var outward = Vector3.Normalize(new Vector3(along.Z, 0.0f, -along.X));
                        at.Y = MathF.Max(at.Y, Clear(at + outward * verge * 0.5f));
                        at.Y = MathF.Max(at.Y, Clear(at + outward * verge));
                    }
                }
                curve.Add(at);
            }
            return curve;
        }

        /// <summary>A point's height, or the ground's just clear of it if that is higher.</summary>
        private float Clear(Vector3 at)
        {
            if (_settings.Height is { } height)
            {
                return height(at.X, at.Z);
            }
            if (_ground(at.X, at.Z) is { } ground)
            {
                return MathF.Max(at.Y, ground + Lift);
            }
            return at.Y;
        }

        /// <summary>The middle of the outline's area, at its mean height.</summary>
        private Vector3 Middle(List<Vector3> rim)
        {
            var (area, x, z, y) = (0.0f, 0.0f, 0.0f, 0.0f);
            for (var i = 0; i < rim.Count; i++)
            {
                var a = rim[i] - _center;
                var b = rim[(i + 1) % rim.Count] - _center;
                var part = a.X * b.Z - a.Z * b.X;
                area += part;
                x += (a.X + b.X) * part;
                z += (a.Z + b.Z) * part;
                y += rim[i].Y;
            }
            var middle = _center;
            if (MathF.Abs(area) > 1e-3f)
            {
                middle = new Vector3(_center.X + x / (3.0f * area), 0.0f, _center.Z + z / (3.0f * area));
            }
            middle.Y = y / rim.Count;
            middle.Y = Clear(middle);
            return middle;
        }

        // Rings from the middle out to the outline.
        private void Fill(ManaRoadChunk chunk, List<(Vector3 At, Vector3? Normal, Vector3 Color)> rim, Vector3 middle)
        {
            var rings = Math.Clamp((int)MathF.Ceiling(rim.Max(point => Vector3.Distance(point.At, middle)) / RingMetres), 3, 40);
            var points = new Vector3[rings + 1, rim.Count];
            var normals = new Vector3[rings + 1, rim.Count];
            for (var ring = 0; ring <= rings; ring++)
            {
                var t = ring / (float)rings;
                for (var i = 0; i < rim.Count; i++)
                {
                    var at = Vector3.Lerp(middle, rim[i].At, t);
                    if (ring < rings)
                    {
                        at.Y = Clear(at);
                    }
                    points[ring, i] = at;
                }
            }
            for (var ring = 0; ring < rings; ring++)
            {
                for (var i = 0; i < rim.Count; i++)
                {
                    var next = (i + 1) % rim.Count;
                    var normal = Vector3.Cross(points[ring + 1, next] - points[ring, i], points[ring + 1, i] - points[ring, next]);
                    if (normal.Y < 0.0f)
                    {
                        normal = -normal;
                    }
                    normals[ring, i] += normal;
                    normals[ring, next] += normal;
                    normals[ring + 1, i] += normal;
                    normals[ring + 1, next] += normal;
                }
            }
            var center = Vector3.Zero;
            for (var i = 0; i < rim.Count; i++)
            {
                center += normals[0, i];
            }
            var corners = new int[rings + 1, rim.Count];
            for (var ring = 0; ring <= rings; ring++)
            {
                for (var i = 0; i < rim.Count; i++)
                {
                    var at = points[ring, i];
                    var normal = normals[ring, i];
                    if (ring == 0)
                    {
                        normal = center;
                    }
                    if (ring == rings && rim[i].Normal is { } road)
                    {
                        normal = road;
                    }
                    if (normal.LengthSquared() < 1e-10f)
                    {
                        normal = Vector3.UnitY;
                    }
                    var inward = Vector3.Distance(at, rim[i].At);
                    var color = Vector3.Lerp(rim[i].Color, Surface(at), ManaRoadPath.SmoothStep(inward / ColorRun));
                    corners[ring, i] = ManaRoadMesher.Add(chunk.Surface, chunk, at, Vector3.Normalize(normal), new Vector4(color, 1.0f));
                }
            }
            for (var ring = 0; ring < rings; ring++)
            {
                for (var i = 0; i < rim.Count; i++)
                {
                    var next = (i + 1) % rim.Count;
                    chunk.Surface.Quad(corners[ring, i], corners[ring + 1, i], corners[ring + 1, next], corners[ring, next]);
                }
            }
        }

        /// <summary>The kerb, bank or fade round a corner: a narrow road's outer side, its two ends the roads' own.</summary>
        private void EdgeCorner(ManaRoadChunk chunk, Arm from, Arm to, List<Vector3> curve, Vector3 middle)
        {
            var count = curve.Count;
            var ways = new Vector3[count];
            var inward = new Vector3[count];
            for (var i = 0; i < count; i++)
            {
                ways[i] = curve[Math.Min(i + 1, count - 1)] - curve[Math.Max(i - 1, 0)];
            }
            ways[0] = -from.Away;
            ways[^1] = to.Away;
            var centers = new Vector3[count];
            var slopes = new float[count];
            for (var i = 0; i < count; i++)
            {
                ways[i] = Vector3.Normalize(ways[i] with { Y = 0.0f });
                inward[i] = new Vector3(-ways[i].Z, 0.0f, ways[i].X);
                var flat = middle - curve[i];
                slopes[i] = Math.Clamp(flat.Y / MathF.Max(new Vector2(flat.X, flat.Z).Length(), 1.0f), -0.3f, 0.3f);
                centers[i] = curve[i] + (inward[i] + new Vector3(0.0f, slopes[i], 0.0f)) * CornerWidth * 0.5f;
            }
            var length = curve.Zip(curve.Skip(1), Vector3.Distance).Sum();
            var path = ManaRoadPath.FromSamples(centers, Enumerable.Repeat(CornerWidth, count).ToArray(), slopes, null, length / (count - 1));
            path.CrownHeight = 0.0f;
            for (var i = 0; i < count; i++)
            {
                path.Tangents[i] = new Vector2(ways[i].X, ways[i].Z);
            }
            var mesher = new ManaRoadMesher(path, Look, _ground, fadeScale: _settings.BlendScale);
            mesher.Meet(chunk, 0, from.Road.Mesher, from.Sample, from.Way, from.Road.Place, -from.Away);
            mesher.Meet(chunk, count - 1, to.Road.Mesher, to.Sample, -to.Way, to.Road.Place, -to.Away);
            mesher.BuildSideOnly(chunk, -1);
        }

        // ---- Paint ----

        private void Paint(ManaRoadChunk chunk)
        {
            var through = _arms.Any(arm => !arm.Ends);
            foreach (var arm in _arms)
            {
                var look = arm.Road.Mesher.Look;
                if (look.Lines != ManaRoadLines.Full)
                {
                    continue;
                }
                var from = CrossingFrom;
                var crossing = _settings.Crossings && look.Edge == ManaRoadEdge.Kerb && arm.Length > CrossingTo + 3.0f;
                var half = arm.Path.Widths[arm.Sample] * 0.5f;
                if (crossing)
                {
                    var stripes = Math.Max(1, (int)((half * 2.0f - 0.6f + StripeWidth) / (StripeWidth * 2.0f)));
                    for (var stripe = 0; stripe < stripes; stripe++)
                    {
                        var middle = (stripe - (stripes - 1) * 0.5f) * StripeWidth * 2.0f;
                        Bar(chunk, arm, CrossingFrom, CrossingTo, middle - StripeWidth * 0.5f, middle + StripeWidth * 0.5f);
                    }
                    from = CrossingTo + CrossingFrom;
                }
                var stops = _settings.Stops == ManaRoadStops.All || (_settings.Stops == ManaRoadStops.Joining && (arm.Ends || !through || _arms.All(other => !other.Ends)));
                // Traffic keeps right, so what comes in is on the side before the arm; a one-way road comes in from its lower samples.
                var comes = !arm.Road.OneWay || arm.Way < 0;
                stops &= comes && arm.Length > from + 2.0f;
                if (stops)
                {
                    // To just short of the middle line, or right across.
                    var inner = -0.1f;
                    if (arm.Road.OneWay)
                    {
                        inner = half - 0.35f;
                    }
                    Bar(chunk, arm, from, from + StopWidth, -arm.Way * (half - 0.35f), arm.Way * inner);
                    from += StopWidth;
                }
                if (stops || crossing)
                {
                    LeavePaint(arm, (int)MathF.Ceiling((from + 0.3f) / arm.Path.Spacing));
                }
            }
        }

        /// <summary>The road's own lines stop this many samples short of its cut.</summary>
        private void LeavePaint(Arm arm, int samples)
        {
            var cuts = _cuts[arm.Index];
            for (var i = 0; i < cuts.Count; i++)
            {
                if (arm.Way > 0 && cuts[i].Last == arm.Sample)
                {
                    cuts[i] = cuts[i] with { PaintLast = arm.Sample + samples };
                }
                if (arm.Way < 0 && cuts[i].First == arm.Sample)
                {
                    cuts[i] = cuts[i] with { PaintFirst = arm.Sample - samples };
                }
            }
        }

        private static void Bar(ManaRoadChunk chunk, Arm arm, float from, float to, float left, float right)
        {
            var color = new Vector4(arm.Road.Mesher.Look.LineColor, 1.0f);
            var steps = Math.Max(1, (int)MathF.Ceiling((to - from) / arm.Path.Spacing));
            var columns = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(right - left)));
            int Corner(float along, float across) => ManaRoadMesher.Add(chunk.Paint, chunk,
                arm.Along(float.Lerp(from, to, along / steps), float.Lerp(left, right, across / columns)) + new Vector3(0.0f, PaintLift, 0.0f), Vector3.UnitY, color);
            for (var s = 0; s < steps; s++)
            {
                for (var c = 0; c < columns; c++)
                {
                    chunk.Paint.Quad(Corner(s, c), Corner(s + 1, c), Corner(s + 1, c + 1), Corner(s, c + 1));
                }
            }
        }
    }
}
