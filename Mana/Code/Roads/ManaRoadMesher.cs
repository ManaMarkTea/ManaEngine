using ManaCore.Graphics;

namespace Mana.Code.Roads
{
    /// <summary>One sheet of a stretch of road, its points measured from the stretch's own centre.</summary>
    public sealed class ManaRoadSheet
    {
        internal readonly List<Vector3> Positions = new();
        internal readonly List<Vector3> Normals = new();
        internal readonly List<Vector4> Colors = new();
        internal readonly List<Vector2> Coordinates = new();
        internal readonly List<uint> Indexes = new();

        public IReadOnlyList<Vector3> Points => Positions;
        public IReadOnlyList<Vector4> Tints => Colors;
        public bool IsEmpty => Indexes.Count == 0;

        internal int Add(Vector3 position, Vector3 normal, Vector4 color, Vector2 coordinate)
        {
            Positions.Add(position);
            Normals.Add(normal);
            Colors.Add(color);
            Coordinates.Add(coordinate);
            return Positions.Count - 1;
        }

        /// <summary>Two triangles facing the way their corners' normals do.</summary>
        internal void Quad(int a, int b, int c, int d)
        {
            Triangle(a, b, c);
            Triangle(a, c, d);
        }

        private void Triangle(int a, int b, int c)
        {
            var normal = Vector3.Cross(Positions[b] - Positions[a], Positions[c] - Positions[a]);
            if (normal.LengthSquared() < 1e-12f)
            {
                return;
            }
            if (Vector3.Dot(normal, Normals[a] + Normals[b] + Normals[c]) < 0.0f)
            {
                (b, c) = (c, b);
            }
            Indexes.Add((uint)a);
            Indexes.Add((uint)b);
            Indexes.Add((uint)c);
        }

        public Vector3[] Triangles() => Indexes.Select(index => Positions[(int)index]).ToArray();

        /// <summary>The sheet as something to draw. <paramref name="picture"/> is a colour texture's path, one copy a metre before the material's scale.</summary>
        public Mana.Code.Shapes.ManaMesh Mesh(ManaContext context, Mana.Code.Materials.ManaMaterial material, string? picture = null)
        {
            var mesh = new Mana.Code.Shapes.ManaMesh(context) { Materials = [material] };
            Fill(mesh, picture);
            return mesh;
        }

        internal void Fill(Mana.Code.Shapes.ManaMesh mesh, string? picture = null)
        {
            mesh.SetCpuData(Data(picture));
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var point in Positions)
            {
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
            mesh.SetSize(min, max);
        }

        private ManaMeshCpuData Data(string? picture)
        {
            var coordinates = Coordinates.ToArray();
            return new ManaMeshCpuData
            {
                Indexes = Indexes.ToArray(), Positions = Positions.ToArray(), Normals = Normals.ToArray(), Colors = Colors.ToArray(),
                TextureCoordinates0 = coordinates, TextureCoordinates1 = coordinates, AlbedoTexturePath = picture
            };
        }
    }

    /// <summary>A stretch of road: its surface (kerbs and sides too), what fades into the ground beside it, and its paint.</summary>
    public sealed class ManaRoadChunk
    {
        public required Vector3 Center { get; init; }
        public ManaRoadSheet Surface { get; } = new();
        public ManaRoadSheet Fade { get; } = new();
        public ManaRoadSheet Paint { get; } = new();
    }

    /// <summary>
    /// A stretch of road left out for a junction (<see cref="ManaRoadJunction"/>), from one sample to another, and the
    /// longer stretch its own paint leaves out.
    /// </summary>
    public readonly record struct ManaRoadCut(int First, int Last, int PaintFirst, int PaintLast);

    /// <summary>Turns a path and a look into meshes. No engine objects in it, so it can be tested without a window.</summary>
    public sealed class ManaRoadMesher
    {
        // ---- Tuning ----
        private const float ColumnMetres = 0.5f;
        private const int FadeSteps = 6;
        /// <summary>How far the fade lies above the ground, and paint above the road, metres.</summary>
        private const float FadeLift = 0.025f;
        private const float PaintLift = 0.015f;
        /// <summary>
        /// Metres a side falls for each metre out: to the first it is lit as the road is, a verge and its ditch; from the
        /// second by its own slope alone, a tall bank.
        /// </summary>
        private const float VergeLit = 0.45f;
        private const float BankLit = 0.9f;
        private const float FadePatch = 1.7f;
        /// <summary>Metres over which the fade comes down to the ground, or this many to each metre of height; lower than a low bank it thins on the way.</summary>
        private const float Settle = 1.0f;
        private const float BankSlope = 2.5f;
        private const float LowBank = 0.4f;
        /// <summary>Ground rising more steeply than this, metres for each metre out, is a wall: the fade ends at its foot.</summary>
        private const float Wall = 1.2f;
        /// <summary>Ground lower than this a metre from the road is over a cliff's lip, not down a bank: the fade ends at the lip.</summary>
        private const float Sheer = 2.0f;
        private const float KerbHeight = 0.14f;
        private const float KerbWidth = 0.18f;
        private const float SlabDepth = 0.3f;
        /// <summary>Sides are sunk this far into the ground so none shows a gap under it.</summary>
        private const float Buried = 0.3f;
        /// <summary>Higher than this above the ground a road is a slab in the air, not walled down to it.</summary>
        private const float Airborne = 1.5f;
        private static readonly Vector3 Yellow = new(0.90f, 0.68f, 0.18f);

        private readonly ManaRoadPath _path;
        private readonly ManaRoadLook _look;
        private readonly Func<float, float, float?> _ground;
        private readonly bool _oneWay;
        private readonly float _fadeScale;
        private readonly (float Across, int Band)[] _columns;

        /// <param name="path">The road's centreline.</param>
        /// <param name="look">What it is made of.</param>
        /// <param name="ground">The drawn ground's height at an x, z, null where there is none.</param>
        /// <param name="oneWay">All lanes run the same way: no yellow line.</param>
        /// <param name="fadeScale">Stretches or shrinks how far the edges fade.</param>
        public ManaRoadMesher(ManaRoadPath path, ManaRoadLook look, Func<float, float, float?>? ground, bool oneWay = false, float fadeScale = 1.0f)
        {
            _path = path;
            _look = look;
            _ground = ground ?? ((_, _) => null);
            _oneWay = oneWay;
            _fadeScale = MathF.Max(fadeScale, 0.0f);
            _columns = Columns();
        }

        public ManaRoadPath Path => _path;
        public ManaRoadLook Look => _look;

        /// <summary>Stretches to leave out.</summary>
        public IReadOnlyList<ManaRoadCut> Cuts { get; init; } = [];

        private bool IsCut(int i)
        {
            foreach (var cut in Cuts)
            {
                if (i >= cut.First && i < cut.Last)
                {
                    return true;
                }
            }
            return false;
        }

        private bool HasPaint(int i)
        {
            foreach (var cut in Cuts)
            {
                if (i >= cut.PaintFirst && i < cut.PaintLast)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>A road that ends in a junction has no end of its own.</summary>
        private bool HasEnd(int i) => !Cuts.Any(cut => i >= cut.First && i <= cut.Last);

        /// <summary>Samples in one stretch: what is culled and drawn as one.</summary>
        public int ChunkSamples { get; init; } = 40;

        /// <summary>Samples from one row of corners to the next.</summary>
        public int Stride { get; init; } = 1;

        /// <summary>How the road's sides end at a sample, when not the same all along, and how far a shoulder drops there, metres.</summary>
        public Func<int, (ManaRoadEdge Edge, float Drop)>? EdgeAt { get; init; }

        private ManaRoadEdge EdgeOf(int i)
        {
            if (EdgeAt != null)
            {
                return EdgeAt(i).Edge;
            }
            return _look.Edge;
        }

        /// <summary>The rows from <paramref name="first"/> to <paramref name="last"/>, each with the one after it.</summary>
        private IEnumerable<(int Row, int Next)> Rows(int first, int last)
        {
            var i = first;
            while (i < last)
            {
                var next = Math.Min(i + Stride, last);
                // A row just where each cut begins and ends, to meet the junction there.
                foreach (var cut in Cuts)
                {
                    if (cut.First > i)
                    {
                        next = Math.Min(next, cut.First);
                    }
                    if (cut.Last > i)
                    {
                        next = Math.Min(next, cut.Last);
                    }
                }
                yield return (i, next);
                i = next;
            }
        }

        /// <summary>What the road must clear beyond its own edge, so its pavements are not buried either.</summary>
        public static float Verge(ManaRoadLook look)
        {
            if (look.Edge == ManaRoadEdge.Kerb)
            {
                return KerbWidth + look.Pavement;
            }
            return 0.0f;
        }

        public List<ManaRoadChunk> Build()
        {
            var chunks = new List<ManaRoadChunk>();
            for (var first = 0; first < _path.Count - 1; first += ChunkSamples)
            {
                var last = Math.Min(first + ChunkSamples, _path.Count - 1);
                // A last stretch of a few metres joins the one before it.
                if (_path.Count - 1 - last < ChunkSamples / 4)
                {
                    last = _path.Count - 1;
                }
                chunks.Add(BuildChunk(first, last));
                if (last == _path.Count - 1)
                {
                    break;
                }
            }
            return chunks;
        }

        private ManaRoadChunk BuildChunk(int first, int last)
        {
            var chunk = new ManaRoadChunk { Center = _path.Centers[(first + last) / 2] };
            BuildSurface(chunk, first, last);
            foreach (var (i, next) in Rows(first, last))
            {
                if (IsCut(i))
                {
                    continue;
                }
                var edge = EdgeOf(i);
                for (var side = -1; side <= 1; side += 2)
                {
                    if (edge == ManaRoadEdge.Fade)
                    {
                        Strip(chunk, i, Skirt(i, side), Skirt(next, side));
                    }
                    else if (edge == ManaRoadEdge.Shoulder)
                    {
                        BuildShoulder(chunk, i, next, side);
                    }
                    else
                    {
                        BuildSide(chunk, i, next, side);
                    }
                }
                if (edge is ManaRoadEdge.Kerb or ManaRoadEdge.Crisp)
                {
                    BuildUnderside(chunk, i, next);
                }
            }
            if (!_path.Loop && first == 0 && HasEnd(0))
            {
                BuildEnd(chunk, 0, -1.0f);
            }
            if (!_path.Loop && last == _path.Count - 1 && HasEnd(last))
            {
                BuildEnd(chunk, last, 1.0f);
            }
            if (_look.Lines != ManaRoadLines.None)
            {
                BuildPaint(chunk, first, last);
            }
            return chunk;
        }

        // ---- The road itself ----

        private (float, int)[] Columns()
        {
            var columns = new List<(float, int)>();
            if (_look.Bands is { Length: > 0 } bands)
            {
                var edges = _look.BandEdges;
                if (edges == null || edges.Length != bands.Length + 1)
                {
                    edges = Enumerable.Range(0, bands.Length + 1).Select(k => 2.0f * k / bands.Length - 1.0f).ToArray();
                }
                if (_look.BandsBlend)
                {
                    // Its own colour down the middle of each band, the mean where two meet: even and odd corners.
                    columns.Add((edges[0], 0));
                    for (var band = 0; band < bands.Length; band++)
                    {
                        columns.Add(((edges[band] + edges[band + 1]) * 0.5f, band * 2 + 1));
                        columns.Add((edges[band + 1], band * 2 + 2));
                    }
                    return columns.ToArray();
                }
                for (var band = 0; band < bands.Length; band++)
                {
                    // Each band has corners of its own, so its colour stops where the next one's starts.
                    columns.Add((edges[band], band));
                    columns.Add((edges[band + 1], band));
                }
                return columns.ToArray();
            }
            var count = Math.Clamp((int)MathF.Ceiling(_path.Widths.Max() / ColumnMetres), 4, 64);
            for (var c = 0; c <= count; c++)
            {
                columns.Add((2.0f * c / count - 1.0f, 0));
            }
            return columns.ToArray();
        }

        private void BuildSurface(ManaRoadChunk chunk, int first, int last)
        {
            var sheet = chunk.Surface;
            var joined = _look.BandsBlend || _look.Bands is not { Length: > 0 };
            void Row(int i)
            {
                var normal = _path.Normal(i);
                foreach (var (across, band) in _columns)
                {
                    var offset = across * _path.Widths[i] * 0.5f;
                    Add(sheet, chunk, _path.At(i, offset), normal, new Vector4(SurfaceColor(i, offset, band), 1.0f));
                }
            }
            Row(first);
            foreach (var (i, next) in Rows(first, last))
            {
                Row(next);
                if (IsCut(i))
                {
                    continue;
                }
                var row = sheet.Positions.Count - _columns.Length;
                for (var c = 0; c < _columns.Length - 1; c++)
                {
                    if (joined || _columns[c].Band == _columns[c + 1].Band)
                    {
                        sheet.Quad(row + c - _columns.Length, row + c + 1 - _columns.Length, row + c + 1, row + c);
                    }
                }
            }
        }

        private Vector3 SurfaceColor(int i, float offset, int band)
        {
            if (_look.Bands is { Length: > 0 } bands)
            {
                var streak = 1.0f + _look.Streaks * 2.0f * (Hash(i, 0, 10) - 0.5f);
                if (!_look.BandsBlend)
                {
                    return bands[band] * streak;
                }
                if (band % 2 == 1)
                {
                    return bands[band / 2] * streak;
                }
                return Vector3.Lerp(bands[Math.Max(band / 2 - 1, 0)], bands[Math.Min(band / 2, bands.Length - 1)], 0.5f) * streak;
            }
            var at = _path.At(i, offset);
            var shade = Mottled(_look, at);
            var lanes = _path.Lanes[i];
            shade -= _look.Ruts * float.Lerp(Track(i, offset, lanes.From), Track(i, offset, lanes.To), lanes.Share);
            if (_look.Repairs > 0.0f && Hash((int)MathF.Floor(i / 7.0f), (int)MathF.Floor(offset / 1.7f), 3) < _look.Repairs * 0.35f)
            {
                shade -= 0.14f;
            }
            return _look.Surface * shade;
        }

        /// <summary>How light or dark a patch of a surface is.</summary>
        internal static float Mottled(ManaRoadLook look, Vector3 at) =>
            1.0f + look.Mottle * 2.0f * (Noise(at.X, at.Z, 5.0f, 1) - 0.5f) + look.Mottle * (Noise(at.X, at.Z, 1.3f, 2) - 0.5f);

        /// <summary>The surface's corners across the road at a sample, -1 at the left edge to 1 at the right, with their colours.</summary>
        internal List<(float Across, Vector3 Color)> Row(int i)
        {
            var row = new List<(float Across, Vector3 Color)>();
            foreach (var (across, band) in _columns)
            {
                // Two bands meet in one place; one corner is enough there.
                if (row.Count == 0 || across - row[^1].Across > 1e-4f)
                {
                    row.Add((across, SurfaceColor(i, across * _path.Widths[i] * 0.5f, band)));
                }
            }
            return row;
        }

        // ---- A junction's corners ----

        // The ends of a corner's edge are taken from the roads it runs into, so the two join without a step.
        private readonly Dictionary<int, List<(Vector3 At, float Alpha, Vector3 Color)>> _skirtEnds = new();
        private readonly Dictionary<int, List<Vector3>> _profileEnds = new();

        /// <summary>Ends this corner at sample <paramref name="i"/> as another road's side is at <paramref name="sample"/>, or closes both off where they are not alike.</summary>
        internal void Meet(ManaRoadChunk chunk, int i, ManaRoadMesher road, int sample, int side, Matrix4x4 place, Vector3 open)
        {
            Vector3 Put(Vector3 at) => Vector3.Transform(at, place);
            var skirts = _look.Edge == ManaRoadEdge.Fade;
            if (skirts && road._look.Edge == ManaRoadEdge.Fade)
            {
                var skirt = road.Skirt(sample, side).Select(point => (Put(point.At), point.Alpha, point.Color)).ToList();
                if (skirt.Count == Skirt(i, -1).Count)
                {
                    _skirtEnds[i] = skirt;
                }
                return;
            }
            if (_look.Edge == road._look.Edge)
            {
                var profile = road.Profile(sample, side).Select(Put).ToList();
                if (profile.Count == Profile(i, -1).Count)
                {
                    _profileEnds[i] = profile;
                    return;
                }
            }
            if (!skirts)
            {
                Close(chunk, Profile(i, -1), _look, -open);
            }
            if (road._look.Edge != ManaRoadEdge.Fade)
            {
                Close(chunk, road.Profile(sample, side).Select(Put).ToList(), road._look, open);
            }
        }

        private static void Close(ManaRoadChunk chunk, List<Vector3> profile, ManaRoadLook look, Vector3 facing)
        {
            var tint = new Vector4(look.EdgeColor * 0.9f, 1.0f);
            int Corner(Vector3 at) => Add(chunk.Surface, chunk, at, facing, tint);
            var foot = profile[^1].Y;
            for (var c = 0; c < profile.Count - 2; c++)
            {
                chunk.Surface.Quad(Corner(profile[c]), Corner(profile[c + 1]), Corner(profile[c + 1] with { Y = foot }), Corner(profile[c] with { Y = foot }));
            }
        }

        /// <summary>One side's edge and its line, without the road: a junction's corner.</summary>
        internal void BuildSideOnly(ManaRoadChunk chunk, int side)
        {
            for (var i = 0; i < _path.Count - 1; i++)
            {
                if (_look.Edge == ManaRoadEdge.Fade)
                {
                    Strip(chunk, i, Skirt(i, side), Skirt(i + 1, side));
                }
                else
                {
                    BuildSide(chunk, i, i + 1, side);
                }
                if (_look.Lines == ManaRoadLines.Full)
                {
                    Line(chunk, i, 0.0f, 1.0f, k => side * (_path.Widths[k] * 0.5f - 0.28f), _look.LineColor);
                }
            }
        }

        /// <summary>1 where wheels run, 0 between and beside them.</summary>
        private float Track(int i, float offset, int lanes)
        {
            var lane = (offset / _path.Widths[i] + 0.5f) * lanes;
            var inLane = lane - MathF.Floor(lane) - 0.5f;
            var from = (MathF.Abs(inLane) - 0.23f) / 0.13f;
            return MathF.Exp(-from * from);
        }

        // ---- Edges that fade ----

        /// <summary>The fade at one sample, from just inside the road's edge out to where nothing is left of it.</summary>
        private List<(Vector3 At, float Alpha, Vector3 Color)> Skirt(int i, int side)
        {
            if (_skirtEnds.TryGetValue(i, out var given))
            {
                return given;
            }
            var points = new List<(Vector3 At, float Alpha, Vector3 Color)>();
            var half = _path.Widths[i] * 0.5f;
            var creep = MathF.Min(_look.Creep, half * 0.5f);
            if (creep > 0.0f)
            {
                points.Add((_path.At(i, side * (half - creep)) + new Vector3(0.0f, PaintLift, 0.0f), 0.0f, _look.EdgeColor));
                var within = _path.At(i, side * (half - creep * 0.45f)) + new Vector3(0.0f, PaintLift, 0.0f);
                points.Add((within, Math.Clamp((Noise(within.X, within.Z, 0.9f, 4) - 0.45f) * 3.0f, 0.0f, 1.0f), FadeColor(within)));
            }
            var edge = _path.At(i, side * half);
            if (creep > 0.0f)
            {
                edge.Y += PaintLift;
            }
            points.Add((edge, 1.0f, FadeColor(edge)));

            var outward = _path.Right(i) * side;
            var drop = 0.0f;
            if (_ground(edge.X + outward.X, edge.Z + outward.Z) is { } below)
            {
                drop = MathF.Max(0.0f, edge.Y - below);
            }
            // Down to the ground over a gentle slope, a longer one the higher the road stands; a tall bank is all dirt.
            var foot = MathF.Max(Settle, drop * BankSlope);
            var bank = MathF.Max(0.0f, drop - LowBank) * BankSlope;
            var reach = float.Lerp(_look.FadeNear, _look.FadeFar, Noise(edge.X, edge.Z, 6.0f, 5)) * _fadeScale;
            var stride = (bank + reach) / FadeSteps;
            var last = edge;
            if (drop > Sheer)
            {
                // A bank gentle enough for a cliff this high reached down through the air over whatever lay below.
                stride = 0.0f;
            }
            for (var step = 1; step <= FadeSteps; step++)
            {
                var away = stride * step;
                var at = OnGround(edge, edge + outward * away, MathF.Min(1.0f, away / foot));
                if (stride <= 0.0f || at.Y - last.Y > stride * Wall + FadeLift || last.Y - at.Y > stride * Wall + LowBank)
                {
                    // Up a cliff it hung from the top in sheets, and down one it was a curtain.
                    while (step++ <= FadeSteps)
                    {
                        points.Add((last, 0.0f, FadeColor(last)));
                    }
                    break;
                }
                last = at;
                points.Add((at, Thinning(at, Math.Clamp((away - bank) / MathF.Max(reach, 0.01f), 0.0f, 1.0f)), FadeColor(at)));
            }
            return points;
        }

        /// <summary>A point let down from the road's height to the ground as <paramref name="t"/> goes to 1, and never under it.</summary>
        private Vector3 OnGround(Vector3 road, Vector3 at, float t)
        {
            at.Y = road.Y;
            if (_ground(at.X, at.Z) is { } ground)
            {
                ground += FadeLift;
                at.Y = MathF.Max(float.Lerp(road.Y, ground, t), ground);
            }
            return at;
        }

        /// <summary>How much shows <paramref name="t"/> of the way out: all of it at the road, none at 1, patchy between.</summary>
        private static float Thinning(Vector3 at, float t)
        {
            var patch = Noise(at.X, at.Z, FadePatch, 6) - 0.5f;
            return Math.Clamp(1.0f - ManaRoadPath.SmoothStep(t) + patch * 3.6f * t * (1.0f - t), 0.0f, 1.0f);
        }

        private Vector3 FadeColor(Vector3 at) => _look.EdgeColor * (1.0f + _look.Mottle * 2.0f * (Noise(at.X, at.Z, 5.0f, 1) - 0.5f));

        private void Strip(ManaRoadChunk chunk, int i, List<(Vector3 At, float Alpha, Vector3 Color)> a, List<(Vector3 At, float Alpha, Vector3 Color)> b)
        {
            var sheet = chunk.Fade;
            var road = _path.Normal(i);
            // How far it falls over its whole width, past what the road's own lean gives it.
            var across = a[^1].At - a[0].At;
            var flat = new Vector2(across.X, across.Z).Length();
            var lean = -(road.X * across.X + road.Z * across.Z) / MathF.Max(road.Y, 0.1f);
            var steep = MathF.Abs(across.Y - lean) / MathF.Max(flat, 0.1f);
            for (var c = 0; c < a.Count - 1; c++)
            {
                if (a[c].Alpha + a[c + 1].Alpha + b[c].Alpha + b[c + 1].Alpha <= 0.0f)
                {
                    continue;
                }
                var normal = Vector3.Cross(b[c].At - a[c].At, a[c + 1].At - a[c].At);
                if (normal.LengthSquared() < 1e-10f)
                {
                    normal = Vector3.Cross(b[c + 1].At - b[c].At, a[c + 1].At - b[c].At);
                }
                if (normal.LengthSquared() < 1e-10f)
                {
                    continue;
                }
                normal = Vector3.Normalize(normal);
                if (normal.Y < 0.0f)
                {
                    normal = -normal;
                }
                // Its slight fall to the ground is not a side of the road: lit by that, the edge away from a low sun
                // counted as turned from it and stayed bright inside a shadow.
                normal = Vector3.Normalize(Vector3.Lerp(road, normal, ManaRoadPath.SmoothStep(Math.Clamp((steep - VergeLit) / (BankLit - VergeLit), 0.0f, 1.0f))));
                int Corner((Vector3 At, float Alpha, Vector3 Color) p) => Add(sheet, chunk, p.At, normal, new Vector4(p.Color, p.Alpha));
                sheet.Quad(Corner(a[c]), Corner(b[c]), Corner(b[c + 1]), Corner(a[c + 1]));
            }
        }

        // ---- Edges that stop ----

        private void BuildShoulder(ManaRoadChunk chunk, int i, int next, int side)
        {
            Vector3 Foot(int k)
            {
                var half = _path.Widths[k] * 0.5f;
                var drop = 0.0f;
                if (EdgeAt != null)
                {
                    drop = EdgeAt(k).Drop;
                }
                var edge = _path.At(k, side * half);
                return edge + _path.Right(k) * side * _look.Shoulder - new Vector3(0.0f, drop, 0.0f);
            }
            var a = _path.At(i, side * _path.Widths[i] * 0.5f);
            var b = _path.At(next, side * _path.Widths[next] * 0.5f);
            var tint = new Vector4(_look.ShoulderColor * (1.0f + _look.Streaks * 2.0f * (Hash(i, 0, 10) - 0.5f)), 1.0f);
            int Corner(Vector3 at) => Add(chunk.Surface, chunk, at, _path.Normal(i), tint);
            chunk.Surface.Quad(Corner(a), Corner(b), Corner(Foot(next)), Corner(Foot(i)));
        }

        private void BuildSide(ManaRoadChunk chunk, int i, int next, int side)
        {
            var sheet = chunk.Surface;
            var stone = _look.EdgeColor;
            var a = Profile(i, side);
            var b = Profile(next, side);
            for (var c = 0; c < a.Count - 1; c++)
            {
                var normal = Vector3.Cross(b[c] - a[c], a[c + 1] - a[c]);
                if (normal.LengthSquared() < 1e-10f)
                {
                    continue;
                }
                normal = Vector3.Normalize(normal);
                // Up, or out for an upright face -- except the kerb's, which looks back at the road.
                var facing = _path.Right(i) * side;
                if (_look.Edge == ManaRoadEdge.Kerb && c == 0)
                {
                    facing = -facing;
                }
                if (Vector3.Dot(normal, facing + Vector3.UnitY * 2.0f) < 0.0f)
                {
                    normal = -normal;
                }
                var color = stone;
                if (_look.Edge == ManaRoadEdge.Kerb)
                {
                    color = KerbColor(i, c);
                }
                var tint = new Vector4(color, 1.0f);
                int Corner(Vector3 at) => Add(sheet, chunk, at, normal, tint);
                sheet.Quad(Corner(a[c]), Corner(b[c]), Corner(b[c + 1]), Corner(a[c + 1]));
            }
        }

        private Vector3 KerbColor(int i, int part)
        {
            if (part <= 1)
            {
                // Kerbstones, a joint's worth of shade apart.
                return _look.EdgeColor * (1.12f + 0.06f * (Hash(i, part, 7) - 0.5f));
            }
            // Paving slabs, two samples long.
            return _look.EdgeColor * (0.94f + 0.08f * (Hash(i / 2, part, 8) - 0.5f));
        }

        /// <summary>The outline of one side at a sample, from the road's edge outward and down.</summary>
        private List<Vector3> Profile(int i, int side)
        {
            if (_profileEnds.TryGetValue(i, out var given))
            {
                return given;
            }
            var half = _path.Widths[i] * 0.5f;
            var edge = _path.At(i, side * half);
            var outward = _path.Right(i) * side;
            var points = new List<Vector3> { edge };
            var last = edge;
            if (_look.Edge == ManaRoadEdge.Kerb)
            {
                var top = edge + new Vector3(0.0f, KerbHeight, 0.0f);
                points.Add(top);
                points.Add(top + outward * KerbWidth);
                for (var slab = 1; slab <= 2; slab++)
                {
                    last = top + outward * (KerbWidth + _look.Pavement * slab / 2.0f);
                    points.Add(last);
                }
            }
            points.Add(Foot(last));
            return points;
        }

        /// <summary>The ground under a side, unless the road is up in the air there and so a slab with an underside.</summary>
        private float? Grounded(Vector3 at)
        {
            if (_ground(at.X, at.Z) is { } ground && at.Y - ground < Airborne)
            {
                return ground;
            }
            return null;
        }

        /// <summary>The slab's underside, where the road is in the air.</summary>
        private void BuildUnderside(ManaRoadChunk chunk, int i, int next)
        {
            var (left, right) = (Profile(i, -1), Profile(i, 1));
            if (Grounded(left[^2]) != null && Grounded(right[^2]) != null)
            {
                return;
            }
            var (nextLeft, nextRight) = (Profile(next, -1), Profile(next, 1));
            var tint = new Vector4(_look.EdgeColor * 0.8f, 1.0f);
            int Corner(Vector3 at) => Add(chunk.Surface, chunk, at, -Vector3.UnitY, tint);
            chunk.Surface.Quad(Corner(left[^1]), Corner(nextLeft[^1]), Corner(nextRight[^1]), Corner(right[^1]));
        }

        private Vector3 Foot(Vector3 at)
        {
            if (Grounded(at) is { } ground)
            {
                return at with { Y = MathF.Min(at.Y - SlabDepth, ground - Buried) };
            }
            return at with { Y = at.Y - SlabDepth };
        }

        // ---- The two ends ----

        private void BuildEnd(ManaRoadChunk chunk, int i, float way)
        {
            var along = new Vector3(_path.Tangents[i].X, 0.0f, _path.Tangents[i].Y) * way;
            if (EdgeOf(i) == ManaRoadEdge.Shoulder)
            {
                return;
            }
            if (EdgeOf(i) != ManaRoadEdge.Fade)
            {
                BuildCap(chunk, i, along);
                return;
            }

            // The whole width, fades included, carried on over the ground as it thins.
            var left = Skirt(i, -1);
            var right = Skirt(i, 1);
            var row = new List<(Vector3 At, float Alpha, Vector3 Color)>();
            // The road's own colours run on where the fade is of the same stuff.
            var same = _look.EdgeMaterial == _look.Material;
            var inside = left.Count - FadeSteps - 1;
            for (var c = left.Count - 1; c > inside; c--)
            {
                row.Add(left[c]);
            }
            foreach (var (across, band) in _columns)
            {
                var offset = across * _path.Widths[i] * 0.5f;
                var at = _path.At(i, offset);
                var color = FadeColor(at);
                if (same)
                {
                    color = SurfaceColor(i, offset, band);
                }
                row.Add((at, 1.0f, color));
            }
            for (var c = right.Count - FadeSteps; c < right.Count; c++)
            {
                row.Add(right[c]);
            }

            var reach = _look.FadeEnd * _fadeScale;
            if (reach < 0.5f)
            {
                return;
            }
            var steps = Math.Max(2, (int)MathF.Ceiling(reach));
            var previous = row;
            var walled = new bool[row.Count];
            for (var step = 1; step <= steps; step++)
            {
                var t = step / (float)steps;
                var next = new List<(Vector3 At, float Alpha, Vector3 Color)>();
                for (var c = 0; c < row.Count; c++)
                {
                    var (from, alpha, color) = row[c];
                    // Down on the ground within the first metre: things stand on it there.
                    var at = OnGround(from, from + along * (reach * t), 1.0f);
                    var last = previous[c];
                    // It climbs no wall, nor goes on past one.
                    walled[c] |= at.Y - last.At.Y > reach / steps * Wall + LowBank;
                    if (walled[c])
                    {
                        next.Add((at with { Y = last.At.Y }, 0.0f, color));
                        continue;
                    }
                    next.Add((at, alpha * Thinning(at, t), color));
                }
                StripAcross(chunk, previous, next);
                previous = next;
            }
        }

        private void StripAcross(ManaRoadChunk chunk, List<(Vector3 At, float Alpha, Vector3 Color)> a, List<(Vector3 At, float Alpha, Vector3 Color)> b)
        {
            var sheet = chunk.Fade;
            for (var c = 0; c < a.Count - 1; c++)
            {
                if (a[c].Alpha + a[c + 1].Alpha + b[c].Alpha + b[c + 1].Alpha <= 0.0f)
                {
                    continue;
                }
                int Corner((Vector3 At, float Alpha, Vector3 Color) p) => Add(sheet, chunk, p.At, Vector3.UnitY, new Vector4(p.Color, p.Alpha));
                sheet.Quad(Corner(a[c]), Corner(b[c]), Corner(b[c + 1]), Corner(a[c + 1]));
            }
        }

        /// <summary>The upright face that closes a road which stops clean.</summary>
        private void BuildCap(ManaRoadChunk chunk, int i, Vector3 along)
        {
            var top = new List<Vector3>();
            var left = Profile(i, -1);
            for (var c = left.Count - 2; c > 0; c--)
            {
                top.Add(left[c]);
            }
            foreach (var (across, _) in _columns)
            {
                top.Add(_path.At(i, across * _path.Widths[i] * 0.5f));
            }
            var right = Profile(i, 1);
            for (var c = 1; c < right.Count - 1; c++)
            {
                top.Add(right[c]);
            }
            var tint = new Vector4(_look.EdgeColor * 0.9f, 1.0f);
            int Corner(Vector3 at) => Add(chunk.Surface, chunk, at, along, tint);
            for (var c = 0; c < top.Count - 1; c++)
            {
                chunk.Surface.Quad(Corner(top[c]), Corner(top[c + 1]), Corner(Foot(top[c + 1])), Corner(Foot(top[c])));
            }
        }

        // ---- Paint ----

        private void BuildPaint(ManaRoadChunk chunk, int first, int last)
        {
            if (_look.Lines == ManaRoadLines.Chalk)
            {
                BuildChalk(chunk, first, last);
                return;
            }
            for (var i = first; i < last; i++)
            {
                if (!HasPaint(i))
                {
                    continue;
                }
                // Lines the two samples share, so none is drawn across a change of lanes.
                var here = _path.Lanes[i].Dividers().ToList();
                var there = _path.Lanes[i + 1].Dividers().ToList();
                foreach (var lane in here)
                {
                    if (!there.Any(other => MathF.Abs(other - lane) < 0.01f))
                    {
                        continue;
                    }
                    Divider(chunk, i, lane);
                }
                if (_look.Lines == ManaRoadLines.Full)
                {
                    Line(chunk, i, 0.0f, 1.0f, k => 0.28f - _path.Widths[k] * 0.5f, _look.LineColor);
                    Line(chunk, i, 0.0f, 1.0f, k => _path.Widths[k] * 0.5f - 0.28f, _look.LineColor);
                }
            }
        }

        /// <summary>Dashes between lanes counted from the left, each widening from nothing as its lane is added.</summary>
        private void BuildChalk(ManaRoadChunk chunk, int first, int last)
        {
            var every = Math.Max(1, (int)MathF.Round(_look.DashEvery / _path.Spacing));
            var on = Math.Max(1, (int)MathF.Round(_look.DashOn / _path.Spacing));
            for (var i = first; i < last; i++)
            {
                if (i % every != 0 || !HasPaint(i))
                {
                    continue;
                }
                var next = Math.Min(i + on, last);
                for (var lane = 1; lane < MathF.Max(_path.Lanes[i].Count, _path.Lanes[next].Count); lane++)
                {
                    Vector3 P(int k, float side)
                    {
                        var lanes = _path.Lanes[k].Count;
                        var offset = _path.Widths[k] * 0.5f * MathF.Min(0.98f, 2.0f * lane / lanes - 1.0f);
                        return _path.At(k, offset + side * _look.LineWidth * 0.5f * Math.Clamp(lanes - lane, 0.0f, 1.0f)) + new Vector3(0.0f, 0.025f, 0.0f);
                    }
                    int Corner(Vector3 at) => Add(chunk.Paint, chunk, at, _path.Normal(i), new Vector4(_look.LineColor, 1.0f));
                    chunk.Paint.Quad(Corner(P(i, -1.0f)), Corner(P(next, -1.0f)), Corner(P(next, 1.0f)), Corner(P(i, 1.0f)));
                }
            }
        }

        private void Divider(ManaRoadChunk chunk, int i, float lane)
        {
            float Offset(int k)
            {
                var lanes = _path.Lanes[k];
                // Each lane's share of the road, so the lines stay between lanes on a road given its own width.
                return lane * _path.Widths[k] / float.Lerp(lanes.From, lanes.To, lanes.Share);
            }
            var middle = MathF.Abs(lane) < 0.01f && !_oneWay && _look.Lines == ManaRoadLines.Full;
            if (middle && _path.Lanes[i].Nearest > 2)
            {
                Line(chunk, i, 0.0f, 1.0f, k => Offset(k) - _look.LineWidth, Yellow);
                Line(chunk, i, 0.0f, 1.0f, k => Offset(k) + _look.LineWidth, Yellow);
                return;
            }
            var color = _look.LineColor;
            if (middle)
            {
                color = Yellow;
            }
            // The part of this metre, if any, that a dash covers.
            var start = i * _path.Spacing % _look.DashEvery;
            var to = Math.Min((_look.DashOn - start) / _path.Spacing, 1.0f);
            var from = 0.0f;
            if (start + _path.Spacing > _look.DashEvery)
            {
                from = (_look.DashEvery - start) / _path.Spacing;
                to = 1.0f;
            }
            if (to - from > 1e-3f)
            {
                Line(chunk, i, from, to, Offset, color);
            }
        }

        private void Line(ManaRoadChunk chunk, int i, float from, float to, Func<int, float> offset, Vector3 color)
        {
            Vector3 P(float t, float across)
            {
                var a = _path.At(i, offset(i) + across);
                var b = _path.At(i + 1, offset(i + 1) + across);
                return Vector3.Lerp(a, b, t) + new Vector3(0.0f, PaintLift, 0.0f);
            }
            var normal = _path.Normal(i);
            int Corner(Vector3 at)
            {
                var worn = 0.25f * Noise(at.X, at.Z, 0.8f, 9);
                return Add(chunk.Paint, chunk, at, normal, new Vector4(Vector3.Lerp(color, _look.Surface, worn), 1.0f));
            }
            var half = _look.LineWidth * 0.5f;
            chunk.Paint.Quad(Corner(P(from, -half)), Corner(P(to, -half)), Corner(P(to, half)), Corner(P(from, half)));
        }

        // ---- Shared ----

        internal static int Add(ManaRoadSheet sheet, ManaRoadChunk chunk, Vector3 at, Vector3 normal, Vector4 color)
        {
            // Laid flat from above, so the picture runs on across stretches and bends; upright faces from the side.
            var coordinate = new Vector2(at.X, at.Z);
            if (MathF.Abs(normal.Y) < 0.5f)
            {
                coordinate = new Vector2(at.X + at.Z, at.Y);
            }
            return sheet.Add(at - chunk.Center, normal, color, coordinate);
        }

        /// <summary>Smooth noise from 0 to 1 whose patches are about <paramref name="size"/> metres across.</summary>
        private static float Noise(float x, float z, float size, int which)
        {
            x /= size;
            z /= size;
            var cx = (int)MathF.Floor(x);
            var cz = (int)MathF.Floor(z);
            var fx = ManaRoadPath.SmoothStep(x - cx);
            var fz = ManaRoadPath.SmoothStep(z - cz);
            var near = float.Lerp(Hash(cx, cz, which), Hash(cx + 1, cz, which), fx);
            var far = float.Lerp(Hash(cx, cz + 1, which), Hash(cx + 1, cz + 1, which), fx);
            return float.Lerp(near, far, fz);
        }

        private static float Hash(int x, int z, int which)
        {
            unchecked
            {
                var hash = (uint)x * 0x9E3779B1u ^ (uint)z * 0x85EBCA77u ^ (uint)which * 0xC2B2AE3Du;
                hash ^= hash >> 15;
                hash *= 0x7FEB352Du;
                hash ^= hash >> 13;
                hash *= 0x297A2D39u;
                hash ^= hash >> 16;
                return hash / (float)uint.MaxValue;
            }
        }
    }
}
