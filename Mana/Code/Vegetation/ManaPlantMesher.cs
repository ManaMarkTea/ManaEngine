using ManaCore.Graphics;

namespace Mana.Code.Vegetation
{
    public enum ManaPlantSpecies { Oak, Maple, Birch, Fir, Pine, Palm, Bush, Grass }

    public enum ManaPlantSeason { Summer, Autumn, Winter }

    /// <summary>What a plant is grown from: the same settings always grow the same plant.</summary>
    public readonly record struct ManaPlantSettings(ManaPlantSpecies Species, ManaPlantSeason Season = ManaPlantSeason.Summer, int Seed = 1)
    {
        /// <summary>Metres tall; 0 is as tall as its kind grows.</summary>
        public float Height { get; init; }

        /// <summary>How much of its foliage it carries: 1 all of it, less thins it out.</summary>
        public float Fullness { get; init; } = 1.0f;

        /// <summary>RGB hex colours for the foliage in place of the season's, separated by spaces.</summary>
        public string Colors { get; init; } = "";

        /// <summary>The coarse build for a plant seen from afar: the same outline from a third or so of the triangles.</summary>
        public bool Far { get; init; }
    }

    /// <summary>
    /// Grows a plant as one low-poly mesh with its colours in its vertices, so a whole tree is one draw of one material
    /// and alike trees go out together. Faces nobody can see, inside the crown, are left out.
    /// </summary>
    public static class ManaPlantMesher
    {
        // ---- Tuning ----
        /// <summary>Grown plants kept for the next one like them.</summary>
        private const int Kept = 256;
        /// <summary>How far a leaf ball's corners stray from round, as a share of its size.</summary>
        private const float Ragged = 0.07f;
        /// <summary>A ball reaches at least this share of its size every way, whichever way its corners stray.</summary>
        private const float Core = 0.72f;
        /// <summary>How deep the points are cut off a ball, as a share of its size, and how much it swells to make up for them.</summary>
        private const float CutDeep = 0.17f;
        private const float CutSwell = 1.05f;
        /// <summary>Balls smaller than this, in the metres they are grown at, keep their points: nobody sees them.</summary>
        private const float CutFrom = 0.5f;
        private static readonly Vector3 Bark = new(0.15f, 0.08f, 0.05f);
        private static readonly Vector3 BirchBark = new(0.88f, 0.86f, 0.80f);
        private static readonly Vector3 BirchMark = new(0.08f, 0.08f, 0.08f);
        private static readonly Vector3 Snow = new(0.90f, 0.94f, 0.98f);

        private static readonly Dictionary<ManaPlantSettings, ManaMeshCpuData> Grown = [];

        /// <summary>The plant's mesh, foot at the origin. One mesh is shared by every plant of the same settings, which is what lets them draw together.</summary>
        public static ManaMeshCpuData Mesh(ManaPlantSettings settings)
        {
            lock (Grown)
            {
                if (Grown.TryGetValue(settings, out var grown))
                {
                    return grown;
                }
            }
            var made = new Growth(settings).Data();
            lock (Grown)
            {
                if (Grown.Count >= Kept)
                {
                    Grown.Clear();
                }
                Grown[settings] = made;
            }
            return made;
        }

        /// <summary>How tall a kind of plant grows by itself, in metres.</summary>
        public static float NaturalHeight(ManaPlantSpecies species) => species switch
        {
            ManaPlantSpecies.Oak => 6.6f,
            ManaPlantSpecies.Maple => 6.4f,
            ManaPlantSpecies.Birch => 7.4f,
            ManaPlantSpecies.Fir => 8.0f,
            ManaPlantSpecies.Pine => 9.0f,
            ManaPlantSpecies.Palm => 7.0f,
            ManaPlantSpecies.Bush => 1.3f,
            _ => 0.6f
        };

        private static Vector3[] Foliage(ManaPlantSpecies species, ManaPlantSeason season)
        {
            if (season == ManaPlantSeason.Autumn)
            {
                switch (species)
                {
                    case ManaPlantSpecies.Oak: return [new(0.86f, 0.40f, 0.02f), new(0.72f, 0.26f, 0.01f), new(0.90f, 0.52f, 0.04f)];
                    case ManaPlantSpecies.Maple: return [new(0.67f, 0.05f, 0.01f), new(0.92f, 0.20f, 0.01f), new(0.77f, 0.09f, 0.01f)];
                    case ManaPlantSpecies.Birch: return [new(0.92f, 0.50f, 0.01f), new(0.76f, 0.62f, 0.08f), new(0.96f, 0.64f, 0.04f)];
                    case ManaPlantSpecies.Bush: return [new(0.61f, 0.14f, 0.01f), new(0.44f, 0.07f, 0.01f), new(0.71f, 0.30f, 0.03f)];
                    case ManaPlantSpecies.Grass: return [new(0.46f, 0.34f, 0.06f), new(0.58f, 0.44f, 0.09f)];
                }
            }
            return species switch
            {
                ManaPlantSpecies.Oak => [new(0.14f, 0.30f, 0.03f), new(0.19f, 0.36f, 0.04f), new(0.25f, 0.36f, 0.03f)],
                ManaPlantSpecies.Maple => [new(0.06f, 0.25f, 0.03f), new(0.09f, 0.32f, 0.04f), new(0.13f, 0.36f, 0.04f)],
                ManaPlantSpecies.Birch => [new(0.23f, 0.44f, 0.06f), new(0.30f, 0.49f, 0.07f), new(0.18f, 0.36f, 0.04f)],
                ManaPlantSpecies.Fir => [new(0.06f, 0.24f, 0.15f), new(0.08f, 0.29f, 0.18f), new(0.05f, 0.21f, 0.14f)],
                ManaPlantSpecies.Pine => [new(0.10f, 0.29f, 0.12f), new(0.13f, 0.34f, 0.14f), new(0.08f, 0.25f, 0.11f)],
                ManaPlantSpecies.Palm => [new(0.18f, 0.46f, 0.10f), new(0.24f, 0.53f, 0.12f)],
                ManaPlantSpecies.Bush => [new(0.13f, 0.33f, 0.08f), new(0.18f, 0.39f, 0.09f), new(0.10f, 0.27f, 0.07f)],
                _ => [new(0.18f, 0.43f, 0.09f), new(0.24f, 0.50f, 0.11f)]
            };
        }

        private readonly record struct Ball(Vector3 Center, Vector3 Radius, Vector3 Color, Quaternion Turn);

        private sealed class Growth
        {
            private readonly ManaPlantSettings _settings;
            private readonly Random _random;
            private readonly Vector3[] _colors;
            private readonly List<Vector3> _positions = [];
            private readonly List<Vector3> _normals = [];
            private readonly List<Vector4> _tints = [];
            private readonly List<uint> _indexes = [];
            private readonly List<Ball> _balls = [];

            public Growth(ManaPlantSettings settings)
            {
                _settings = settings;
                _random = new Random(HashCode(settings.Seed, (int)settings.Species));
                _colors = Components.ManaRoadComponent.Parse(settings.Colors);
                if (_colors.Length == 0)
                {
                    _colors = Foliage(settings.Species, settings.Season);
                }
            }

            // The runtime's own hash differs from run to run.
            private static int HashCode(int seed, int species) => unchecked(seed * 7919 + species * 104729);

            private bool Winter => _settings.Season == ManaPlantSeason.Winter;

            public ManaMeshCpuData Data()
            {
                switch (_settings.Species)
                {
                    case ManaPlantSpecies.Oak: Broadleaf(3.55f, 0.65f, 4, 1.55f, new Vector3(1.6f, 1.36f, 1.6f), new Vector3(2.35f, 2.08f, 2.35f)); break;
                    case ManaPlantSpecies.Maple: Broadleaf(3.55f, 0.55f, 4, 1.43f, new Vector3(1.52f, 1.29f, 1.52f), new Vector3(2.21f, 1.95f, 2.21f)); break;
                    case ManaPlantSpecies.Birch: Broadleaf(4.6f, 0.30f, 3, 0.96f, new Vector3(1.02f, 1.21f, 1.02f), new Vector3(1.53f, 1.89f, 1.53f)); break;
                    case ManaPlantSpecies.Fir: Fir(); break;
                    case ManaPlantSpecies.Pine: Pine(); break;
                    case ManaPlantSpecies.Palm: Palm(); break;
                    case ManaPlantSpecies.Bush: Bush(); break;
                    default: Grass(); break;
                }
                AddBalls();

                var top = _positions.Max(position => position.Y);
                var height = _settings.Height;
                if (height <= 0.0f)
                {
                    height = NaturalHeight(_settings.Species) * (0.92f + 0.16f * new Random(_settings.Seed * 31).NextSingle());
                }
                var scale = height / MathF.Max(top, 0.01f);
                return new ManaMeshCpuData
                {
                    Positions = [.. _positions.Select(position => position * scale)],
                    Normals = [.. _normals],
                    Colors = [.. _tints],
                    Indexes = [.. _indexes],
                    TextureCoordinates0 = new Vector2[_positions.Count],
                    TextureCoordinates1 = new Vector2[_positions.Count]
                };
            }

            // ---- Kinds ----

            // A trunk under a big ball of leaves, with rings of smaller ones round it.
            private void Broadleaf(float trunk, float width, int around, float spread, Vector3 ball, Vector3 core)
            {
                var birch = _settings.Species == ManaPlantSpecies.Birch;
                var bark = Bark;
                if (birch)
                {
                    bark = BirchBark;
                }
                var lean = new Vector3(Between(-0.12f, 0.12f), 0.0f, Between(-0.12f, 0.12f)) * trunk;
                var top = lean with { Y = trunk };
                Limb(Vector3.Zero, top, width * 0.62f, width * 0.42f, Sides(5), bark);
                if (birch && !_settings.Far)
                {
                    for (var i = 0; i < 4; i++)
                    {
                        var at = Between(0.10f, 0.72f);
                        var foot = Vector3.Lerp(Vector3.Zero, top, at);
                        var ring = float.Lerp(width * 0.62f, width * 0.42f, at) * 1.05f;
                        Limb(foot, foot + Vector3.UnitY * Between(0.07f, 0.16f), ring, ring, 5, BirchMark);
                    }
                }
                if (Winter)
                {
                    Boughs(top, spread + ball.X * 0.6f, around + 2, width * 0.3f, bark);
                    return;
                }

                Leaves(top, core * Between(0.94f, 1.06f), 0);
                Span<float> heights = [-0.50f, 0.37f, 1.08f];
                Span<float> reaches = [1.0f, 0.83f, 0.46f];
                var turn = Between(0.0f, MathF.Tau);
                for (var ring = 0; ring < heights.Length; ring++)
                {
                    turn += MathF.PI / around;
                    for (var i = 0; i < around; i++)
                    {
                        // Drawn whether or not the ball is kept, so thinning a tree does not rearrange the rest of it.
                        var angle = turn + MathF.Tau * i / around + Between(-0.18f, 0.18f);
                        var reach = spread * reaches[ring] * Between(0.92f, 1.08f);
                        var size = ball * Between(0.88f, 1.10f);
                        var shade = _random.Next(3);
                        var kept = _random.NextSingle() < _settings.Fullness;
                        // From afar every other ball, a little larger, holds the same outline.
                        if (_settings.Far)
                        {
                            kept &= (i + ring) % 2 == 0;
                            size *= 1.18f;
                        }
                        if (kept)
                        {
                            Leaves(top + new Vector3(MathF.Cos(angle) * reach, heights[ring] * core.Y * 0.68f, MathF.Sin(angle) * reach), size, shade);
                        }
                    }
                }
            }

            private void Boughs(Vector3 top, float reach, int count, float width, Vector3 bark)
            {
                Limb(top, top + new Vector3(0.0f, reach * 1.1f, 0.0f), width * 1.3f, width * 0.3f, 4, bark);
                for (var i = 0; i < count; i++)
                {
                    var angle = i * 2.4f + Between(-0.3f, 0.3f);
                    var from = top * Between(0.62f, 1.0f);
                    var tip = from + new Vector3(MathF.Cos(angle) * reach * 0.8f, reach * Between(0.6f, 1.0f), MathF.Sin(angle) * reach * 0.8f);
                    Limb(from, tip, width, width * 0.25f, 4, bark);
                    if (_settings.Far)
                    {
                        continue;
                    }
                    var fork = Vector3.Lerp(from, tip, 0.5f);
                    Limb(fork, fork + new Vector3(MathF.Cos(angle + 0.9f), 1.2f, MathF.Sin(angle + 0.9f)) * reach * 0.35f, width * 0.55f, width * 0.15f, 3, bark);
                    Leaves(tip, new Vector3(0.22f, 0.12f, 0.22f), Snow);
                }
            }

            private void Fir()
            {
                Limb(Vector3.Zero, new Vector3(0.0f, 1.6f, 0.0f), 0.28f, 0.24f, Sides(6), Bark);
                var tiers = 5;
                if (_settings.Far)
                {
                    tiers = 3;
                }
                var sides = Sides(8);
                for (var tier = 0; tier < tiers; tier++)
                {
                    var up = tier / (float)tiers;
                    var foot = 1.1f + up * 5.6f;
                    var tall = float.Lerp(2.9f, 1.9f, up) * 5.0f / tiers;
                    var wide = float.Lerp(2.1f, 0.75f, up) * Between(0.93f, 1.07f);
                    Skirt(new Vector3(0.0f, foot, 0.0f), wide, MathF.Min(tall, 8.2f - foot), sides, Color(_random.Next(3)));
                }
            }

            // A cone of needles, its hem drooping at every other corner.
            private void Skirt(Vector3 foot, float wide, float tall, int sides, Vector3 color)
            {
                var turn = Between(0.0f, MathF.Tau);
                var tip = Vertex(foot + Vector3.UnitY * tall, Vector3.UnitY, color);
                var under = Vertex(foot + Vector3.UnitY * tall * 0.22f, -Vector3.UnitY, color * 0.6f);
                var first = _positions.Count;
                for (var i = 0; i < sides; i++)
                {
                    var angle = turn + MathF.Tau * i / sides;
                    var outward = new Vector3(MathF.Cos(angle), 0.0f, MathF.Sin(angle));
                    var reach = wide * Between(0.92f, 1.08f);
                    var drop = 0.0f;
                    if (i % 2 == 0)
                    {
                        drop = -0.10f * tall;
                        reach *= 1.08f;
                    }
                    var hem = color;
                    if (Winter)
                    {
                        hem = Snow;
                    }
                    Vertex(foot + outward * reach + Vector3.UnitY * drop, Vector3.Normalize(outward + Vector3.UnitY * 0.5f), hem);
                }
                var middle = foot + Vector3.UnitY * tall * 0.2f;
                for (var i = 0; i < sides; i++)
                {
                    var a = first + i;
                    var b = first + (i + 1) % sides;
                    Triangle(tip, a, b, middle);
                    Triangle(under, a, b, foot + Vector3.UnitY * tall);
                }
            }

            private void Pine()
            {
                var lean = new Vector3(Between(-0.5f, 0.5f), 6.6f, Between(-0.5f, 0.5f));
                Limb(Vector3.Zero, lean, 0.30f, 0.16f, Sides(6), new Vector3(0.45f, 0.27f, 0.16f));
                var clumps = 6;
                if (_settings.Far)
                {
                    clumps = 4;
                }
                for (var i = 0; i < clumps; i++)
                {
                    var up = i / (clumps - 1.0f);
                    var angle = i * 2.4f + Between(-0.3f, 0.3f);
                    var from = lean * float.Lerp(0.62f, 0.98f, up);
                    var reach = float.Lerp(1.5f, 0.0f, up);
                    var at = from + new Vector3(MathF.Cos(angle) * reach, 0.5f + up * 0.6f, MathF.Sin(angle) * reach);
                    var kept = _random.NextSingle() < _settings.Fullness || i == clumps - 1;
                    var size = float.Lerp(1.55f, 1.25f, up) * Between(0.9f, 1.1f);
                    var shade = _random.Next(3);
                    if (!kept)
                    {
                        continue;
                    }
                    Limb(from, at, 0.09f, 0.05f, 3, Bark);
                    Leaves(at, new Vector3(size, size * 0.52f, size), shade);
                    if (Winter)
                    {
                        Leaves(at + Vector3.UnitY * size * 0.26f, new Vector3(size * 0.8f, size * 0.32f, size * 0.8f), Snow);
                    }
                }
            }

            private void Palm()
            {
                var bend = Between(0.5f, 1.4f);
                var toward = Between(0.0f, MathF.Tau);
                var lean = new Vector3(MathF.Cos(toward), 0.0f, MathF.Sin(toward));
                Vector3 Along(float t) => lean * (bend * t * t) + Vector3.UnitY * (6.0f * t);
                var pieces = 5;
                if (_settings.Far)
                {
                    pieces = 2;
                }
                for (var i = 0; i < pieces; i++)
                {
                    var from = i / (float)pieces;
                    var to = (i + 1) / (float)pieces;
                    Limb(Along(from), Along(to), float.Lerp(0.26f, 0.15f, from), float.Lerp(0.23f, 0.13f, to), Sides(6), new Vector3(0.52f, 0.40f, 0.27f));
                }
                var crown = Along(1.0f);
                for (var i = 0; i < 9; i++)
                {
                    var angle = MathF.Tau * i / 9.0f + Between(-0.15f, 0.15f);
                    var lift = Between(0.5f, 1.2f);
                    var color = Color(_random.Next(3));
                    if (_random.NextSingle() < _settings.Fullness)
                    {
                        Frond(crown, new Vector3(MathF.Cos(angle), 0.0f, MathF.Sin(angle)), 2.7f, 0.42f, lift, color);
                    }
                }
                Leaves(crown, new Vector3(0.28f, 0.24f, 0.28f), new Vector3(0.42f, 0.28f, 0.14f));
            }

            // A leaf that rises and then hangs, folded along its spine.
            private void Frond(Vector3 from, Vector3 outward, float length, float wide, float lift, Vector3 color)
            {
                var across = Vector3.Cross(outward, Vector3.UnitY);
                var pieces = 4;
                if (_settings.Far)
                {
                    pieces = 2;
                }
                var last = (Left: 0, Spine: 0, Right: 0);
                for (var i = 0; i <= pieces; i++)
                {
                    var t = i / (float)pieces;
                    var spine = from + outward * (length * t) + Vector3.UnitY * (lift * 2.2f * t - (lift * 2.2f + 1.1f) * t * t);
                    var half = wide * MathF.Sin(MathF.PI * MathF.Min(0.12f + t * 0.88f, 0.98f));
                    var edge = spine - Vector3.UnitY * half * 0.45f;
                    var row = (Vertex(edge - across * half, Vector3.UnitY, color * 0.88f), Vertex(spine, Vector3.UnitY, color), Vertex(edge + across * half, Vector3.UnitY, color * 0.88f));
                    if (i > 0)
                    {
                        var below = spine - Vector3.UnitY * 10.0f;
                        Triangle(last.Left, last.Spine, row.Item1, below);
                        Triangle(last.Spine, row.Item2, row.Item1, below);
                        Triangle(last.Spine, last.Right, row.Item3, below);
                        Triangle(last.Spine, row.Item3, row.Item2, below);
                    }
                    last = row;
                }
            }

            private void Bush()
            {
                var count = 5;
                if (_settings.Far)
                {
                    count = 2;
                }
                Leaves(new Vector3(0.0f, 0.55f, 0.0f), new Vector3(0.78f, 0.72f, 0.78f), 0);
                for (var i = 0; i < count; i++)
                {
                    var angle = MathF.Tau * i / count + Between(-0.3f, 0.3f);
                    var size = Between(0.42f, 0.62f);
                    var shade = _random.Next(3);
                    if (_random.NextSingle() < _settings.Fullness)
                    {
                        Leaves(new Vector3(MathF.Cos(angle) * 0.62f, size * 0.62f, MathF.Sin(angle) * 0.62f), new Vector3(size, size * 0.9f, size), shade);
                    }
                }
                if (Winter)
                {
                    Leaves(new Vector3(0.0f, 0.86f, 0.0f), new Vector3(0.66f, 0.46f, 0.66f), Snow);
                }
            }

            private void Grass()
            {
                var blades = 14;
                if (_settings.Far)
                {
                    blades = 5;
                }
                for (var i = 0; i < blades; i++)
                {
                    var angle = i * 2.4f + Between(-0.3f, 0.3f);
                    var outward = new Vector3(MathF.Cos(angle), 0.0f, MathF.Sin(angle));
                    var foot = outward * Between(0.02f, 0.20f);
                    var tip = foot + outward * Between(0.06f, 0.26f) + Vector3.UnitY * Between(0.32f, 0.62f);
                    var across = Vector3.Cross(outward, Vector3.UnitY) * 0.045f;
                    if (_settings.Far)
                    {
                        across *= 2.0f;
                    }
                    var color = Color(_random.Next(3));
                    if (Winter)
                    {
                        color = Vector3.Lerp(color, Snow, 0.7f);
                    }
                    if (_random.NextSingle() < _settings.Fullness || i < 3)
                    {
                        var a = Vertex(foot - across, Vector3.UnitY, color * 0.7f);
                        var b = Vertex(foot + across, Vector3.UnitY, color * 0.7f);
                        Triangle(a, b, Vertex(tip, Vector3.UnitY, color), foot - outward);
                    }
                }
            }

            // ---- Pieces ----

            private void Leaves(Vector3 center, Vector3 radius, int shade) => Leaves(center, radius, Color(shade));

            private void Leaves(Vector3 center, Vector3 radius, Vector3 color)
            {
                var turn = Quaternion.CreateFromYawPitchRoll(Between(0.0f, MathF.Tau), Between(-0.5f, 0.5f), Between(-0.5f, 0.5f));
                _balls.Add(new Ball(center, radius, color, turn));
            }

            private Vector3 Color(int shade) => _colors[shade % _colors.Length] * Between(0.95f, 1.05f);

            // Every ball without the faces that lie inside another. Near ones have their points cut off, which leaves a flat
            // five-sided face at each and six-sided ones between, as on a football; small ones and those afar stay as they are.
            private void AddBalls()
            {
                foreach (var ball in _balls)
                {
                    var corners = new Vector3[Corners.Length];
                    for (var i = 0; i < corners.Length; i++)
                    {
                        corners[i] = Corners[i] * Between(1.0f - Ragged, 1.0f + Ragged);
                    }
                    if (_settings.Far || ball.Radius.X < CutFrom)
                    {
                        foreach (var (a, b, c) in Faces)
                        {
                            Face(ball, [corners[a], corners[b], corners[c]]);
                        }
                        continue;
                    }
                    foreach (var (a, b, c) in Faces)
                    {
                        Face(ball, [Cut(a, b), Cut(b, a), Cut(b, c), Cut(c, b), Cut(c, a), Cut(a, c)]);
                    }
                    for (var i = 0; i < corners.Length; i++)
                    {
                        Face(ball, [.. Around[i].Select(next => Cut(i, next))]);
                    }

                    // Where the edge from one corner to another meets the plane that takes the corner's point off.
                    Vector3 Cut(int from, int to)
                    {
                        var outward = Corners[from];
                        var tall = corners[from].Length();
                        var share = Math.Clamp(tall * CutDeep / MathF.Max(tall - Vector3.Dot(corners[to], outward), 0.01f), 0.1f, 0.45f);
                        return Vector3.Lerp(corners[from], corners[to], share) * CutSwell;
                    }
                }
            }

            // One flat face of a ball, corners in order round it and given on a ball of radius one.
            private void Face(Ball ball, ReadOnlySpan<Vector3> corners)
            {
                Span<Vector3> placed = stackalloc Vector3[corners.Length];
                for (var i = 0; i < corners.Length; i++)
                {
                    placed[i] = ball.Center + Vector3.Transform(corners[i], ball.Turn) * ball.Radius;
                }
                foreach (var other in _balls)
                {
                    if (other == ball)
                    {
                        continue;
                    }
                    var hidden = true;
                    foreach (var corner in placed)
                    {
                        hidden &= Inside(corner, other);
                    }
                    if (hidden)
                    {
                        return;
                    }
                }
                var first = _positions.Count;
                foreach (var corner in placed)
                {
                    Vertex(corner, Vector3.Normalize((corner - ball.Center) / ball.Radius), ball.Color);
                }
                for (var i = 2; i < placed.Length; i++)
                {
                    Triangle(first, first + i - 1, first + i, ball.Center);
                }
            }

            private static bool Inside(Vector3 point, Ball ball) => ((point - ball.Center) / ball.Radius).LengthSquared() < Core * Core;

            // A straight tapering stem, open at both ends: they sit in the ground or in leaves.
            private void Limb(Vector3 from, Vector3 to, float thick, float thin, int sides, Vector3 color)
            {
                var along = Vector3.Normalize(to - from);
                var side = Vector3.UnitX;
                if (MathF.Abs(along.X) > 0.8f)
                {
                    side = Vector3.UnitZ;
                }
                var x = Vector3.Normalize(Vector3.Cross(along, side));
                var z = Vector3.Cross(x, along);
                var first = _positions.Count;
                for (var i = 0; i < sides; i++)
                {
                    var angle = MathF.Tau * i / sides;
                    var outward = x * MathF.Cos(angle) + z * MathF.Sin(angle);
                    Vertex(from + outward * thick, outward, color);
                    Vertex(to + outward * thin, outward, color);
                }
                var middle = (from + to) * 0.5f;
                for (var i = 0; i < sides; i++)
                {
                    var a = first + i * 2;
                    var b = first + (i + 1) % sides * 2;
                    Triangle(a, a + 1, b + 1, middle);
                    Triangle(a, b + 1, b, middle);
                }
            }

            private int Sides(int near)
            {
                if (_settings.Far)
                {
                    return Math.Max(3, near / 2 + 1);
                }
                return near;
            }

            private int Vertex(Vector3 position, Vector3 normal, Vector3 color)
            {
                _positions.Add(position);
                _normals.Add(normal);
                _tints.Add(new Vector4(color, 1.0f));
                return _positions.Count - 1;
            }

            /// <summary>A triangle facing away from <paramref name="inside"/>.</summary>
            private void Triangle(int a, int b, int c, Vector3 inside)
            {
                var normal = Vector3.Cross(_positions[b] - _positions[a], _positions[c] - _positions[a]);
                if (Vector3.Dot(normal, _positions[a] - inside) < 0.0f)
                {
                    (b, c) = (c, b);
                }
                _indexes.Add((uint)a);
                _indexes.Add((uint)b);
                _indexes.Add((uint)c);
            }

            private float Between(float low, float high) => float.Lerp(low, high, _random.NextSingle());
        }

        // ---- A ball: an icosahedron ----

        private static readonly Vector3[] Corners = MakeCorners();
        private static readonly (int, int, int)[] Faces =
        [
            (0, 11, 5), (0, 5, 1), (0, 1, 7), (0, 7, 10), (0, 10, 11), (1, 5, 9), (5, 11, 4), (11, 10, 2), (10, 7, 6), (7, 1, 8),
            (3, 9, 4), (3, 4, 2), (3, 2, 6), (3, 6, 8), (3, 8, 9), (4, 9, 5), (2, 4, 11), (6, 2, 10), (8, 6, 7), (9, 8, 1)
        ];

        /// <summary>The five corners next to each one, in order round it.</summary>
        private static readonly int[][] Around = [.. Corners.Select((_, i) => Neighbours(i))];

        private static int[] Neighbours(int corner)
        {
            var next = Faces.Where(face => face.Item1 == corner || face.Item2 == corner || face.Item3 == corner)
                .SelectMany(face => new[] { face.Item1, face.Item2, face.Item3 }).Where(i => i != corner).Distinct();
            var up = Corners[corner];
            var side = Vector3.Normalize(Vector3.Cross(up, new Vector3(up.Y, up.Z, -up.X)));
            var ahead = Vector3.Cross(up, side);
            return [.. next.OrderBy(i => MathF.Atan2(Vector3.Dot(Corners[i], ahead), Vector3.Dot(Corners[i], side)))];
        }

        private static Vector3[] MakeCorners()
        {
            var t = (1.0f + MathF.Sqrt(5.0f)) / 2.0f;
            Vector3[] corners = [new(-1, t, 0), new(1, t, 0), new(-1, -t, 0), new(1, -t, 0), new(0, -1, t), new(0, 1, t), new(0, -1, -t), new(0, 1, -t), new(t, 0, -1), new(t, 0, 1), new(-t, 0, -1), new(-t, 0, 1)];
            return [.. corners.Select(Vector3.Normalize)];
        }
    }
}
