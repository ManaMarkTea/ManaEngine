using Mana.Code.Components;
using Mana.Code.Shapes;
using ManaCore.Graphics;

namespace Mana.Code.Buildings
{
    public enum ManaBuildingStyle
    {
        /// <summary>A pastel seaside hotel: shops and an awning below, ledges over the windows, a neon fin.</summary>
        Hotel,
        /// <summary>A glass tower stepping in as it rises.</summary>
        Tower,
        /// <summary>A gabled house with a chimney.</summary>
        House
    }

    /// <summary>What a building is made from: the same settings always make the same building. Metres; 0 leaves the choice to the seed.</summary>
    public readonly record struct ManaBuildingSettings(ManaBuildingStyle Style, int Seed = 1)
    {
        public float Width { get; init; }

        public float Depth { get; init; }

        /// <summary>Storeys, the ground floor among them.</summary>
        public int Floors { get; init; }

        /// <summary>The share of its windows that are lit.</summary>
        public float Lit { get; init; } = 0.6f;

        /// <summary>RGB hex colours in place of the seed's: the walls, the trim, the neon or the roof, the lit windows, the dark ones.</summary>
        public string Colors { get; init; } = "";
    }

    /// <summary>A building's two meshes: what the light falls on, and what shines by itself (lit windows, neon).</summary>
    public sealed record ManaBuildingMeshes(ManaMeshCpuData Solid, ManaMeshCpuData Glow, Vector3 Size);

    /// <summary>
    /// Puts up a building as two meshes with their colours in their vertices, so it is two draws however many windows it has
    /// and alike ones go out together. Its front faces +Z, its foot is at the origin.
    /// </summary>
    public static class ManaBuildingMesher
    {
        // ---- Tuning ----
        /// <summary>Made buildings kept for the next one like them.</summary>
        private const int Kept = 128;
        private const float GroundFloor = 4.0f;
        private const float Storey = 3.3f;
        /// <summary>How far panes stand out of the wall, so the two never fight for the same place.</summary>
        private const float Proud = 0.05f;
        /// <summary>How far the walls go into the ground, for a site that is not level.</summary>
        private const float Footing = 1.0f;
        /// <summary>How much brighter neon is painted than a lit window, which shines with the same material.</summary>
        private const float NeonShine = 1.7f;

        private static readonly Vector3[] HotelWalls = [new(0.99f, 0.80f, 0.83f), new(0.72f, 0.90f, 0.84f), new(0.99f, 0.86f, 0.70f), new(0.80f, 0.78f, 0.95f), new(0.70f, 0.86f, 0.95f), new(0.98f, 0.93f, 0.76f)];
        private static readonly Vector3[] Neon = [new(1.0f, 0.30f, 0.62f), new(0.20f, 0.92f, 0.95f), new(1.0f, 0.62f, 0.20f), new(0.62f, 0.45f, 1.0f)];
        private static readonly Vector3[] TowerWalls = [new(0.62f, 0.60f, 0.72f), new(0.86f, 0.62f, 0.58f), new(0.88f, 0.85f, 0.82f), new(0.46f, 0.52f, 0.66f)];
        private static readonly Vector3[] HouseWalls = [new(0.86f, 0.80f, 0.68f), new(0.80f, 0.68f, 0.55f), new(0.74f, 0.78f, 0.74f), new(0.88f, 0.86f, 0.82f)];
        private static readonly Vector3[] Roofs = [new(0.52f, 0.20f, 0.14f), new(0.28f, 0.30f, 0.36f), new(0.40f, 0.26f, 0.17f), new(0.24f, 0.36f, 0.32f)];
        private static readonly Vector3 Cream = new(0.97f, 0.93f, 0.90f);
        private static readonly Vector3 Timber = new(0.27f, 0.17f, 0.11f);
        private static readonly Vector3 Stone = new(0.46f, 0.44f, 0.43f);
        private static readonly Vector3 DarkPane = new(0.24f, 0.24f, 0.38f);
        private static readonly Vector3 LitPane = new(1.0f, 0.78f, 0.45f);

        private static readonly Dictionary<ManaBuildingSettings, ManaBuildingMeshes> Made = [];

        /// <summary>The building's meshes, shared by every building of the same settings.</summary>
        public static ManaBuildingMeshes Mesh(ManaBuildingSettings settings)
        {
            lock (Made)
            {
                if (Made.TryGetValue(settings, out var known))
                {
                    return known;
                }
            }
            using var solid = new ManaShapeMeshBuilder();
            using var glow = new ManaShapeMeshBuilder();
            var size = new Site(settings, solid, glow).Build();
            var made = new ManaBuildingMeshes(solid.Data(), glow.Data(), size);
            lock (Made)
            {
                if (Made.Count >= Kept)
                {
                    Made.Clear();
                }
                Made[settings] = made;
            }
            return made;
        }

        /// <summary>One side of a block: its middle on the ground, the way along it (to the right, seen from outside) and out of it.</summary>
        private readonly record struct Side(Vector3 Foot, Vector3 Along, Vector3 Out, float Length)
        {
            public Vector3 At(float across, float up, float proud = 0.0f) => Foot + Along * across + Vector3.UnitY * up + Out * proud;
        }

        private sealed class Site
        {
            private readonly ManaBuildingSettings _settings;
            private readonly ManaShapeMeshBuilder _solid;
            private readonly ManaShapeMeshBuilder _glow;
            private readonly Random _random;
            private readonly Vector3[] _colors;
            private readonly Vector3 _litPane;
            private readonly Vector3 _darkPane;

            public Site(ManaBuildingSettings settings, ManaShapeMeshBuilder solid, ManaShapeMeshBuilder glow)
            {
                _settings = settings;
                _solid = solid;
                _glow = glow;
                // The runtime's own hash differs from run to run.
                _random = new Random(unchecked(settings.Seed * 7919 + (int)settings.Style * 104729));
                _colors = ManaRoadComponent.Parse(settings.Colors);
                _litPane = Color(3, LitPane);
                _darkPane = Color(4, DarkPane);
            }

            /// <summary>Builds it, and answers with the size of its block: its width, height to the eaves and depth.</summary>
            public Vector3 Build() => _settings.Style switch
            {
                ManaBuildingStyle.Tower => Tower(),
                ManaBuildingStyle.House => House(),
                _ => Hotel()
            };

            // ---- choices ----

            private float Between(float low, float high) => low + (high - low) * _random.NextSingle();

            private T Pick<T>(T[] from) => from[_random.Next(from.Length)];

            /// <summary>A length asked for, or the seed's; it always takes a turn, so one setting changed leaves the rest alone.</summary>
            private float Length(float asked, float low, float high)
            {
                var own = MathF.Round(Between(low, high) * 2.0f) * 0.5f;
                if (asked > 0.0f)
                {
                    return asked;
                }
                return own;
            }

            private int Storeys(int low, int high)
            {
                var own = _random.Next(low, high + 1);
                if (_settings.Floors > 0)
                {
                    return _settings.Floors;
                }
                return own;
            }

            private Vector3 Color(int index, Vector3 own)
            {
                if (index < _colors.Length)
                {
                    return _colors[index];
                }
                return own;
            }

            // ---- pieces ----

            private static Vector4 Paint(Vector3 color, float shade = 1.0f) => new(color * shade, 1.0f);

            private static Side[] Sides(Vector3 middle, float width, float depth) =>
            [
                new(middle + new Vector3(0.0f, 0.0f, depth * 0.5f), Vector3.UnitX, Vector3.UnitZ, width),
                new(middle + new Vector3(width * 0.5f, 0.0f, 0.0f), -Vector3.UnitZ, Vector3.UnitX, depth),
                new(middle - new Vector3(0.0f, 0.0f, depth * 0.5f), -Vector3.UnitX, -Vector3.UnitZ, width),
                new(middle - new Vector3(width * 0.5f, 0.0f, 0.0f), Vector3.UnitZ, -Vector3.UnitX, depth)
            ];

            /// <summary>A block standing on <paramref name="foot"/>, without the bottom nobody sees.</summary>
            private void Block(Vector3 foot, float width, float height, float depth, Vector3 color) =>
                _solid.Box(foot + new Vector3(0.0f, height * 0.5f, 0.0f), new Vector3(width, height, depth), Paint(color));

            /// <summary>A bar on a side, <paramref name="deep"/> metres out from the wall.</summary>
            private void Bar(Side side, float across, float up, float width, float height, float deep, Vector3 color, bool shines = false)
            {
                var into = _solid;
                var shade = 1.0f;
                if (shines)
                {
                    into = _glow;
                    shade = NeonShine;
                }
                into.Box(side.At(across, up, deep * 0.5f), side.Along, new Vector3(width, height, deep), Paint(color, shade));
            }

            private void Pane(Side side, float across, float up, float width, float height, bool lit, float proud = Proud)
            {
                var into = _solid;
                var color = Paint(_darkPane);
                if (lit)
                {
                    into = _glow;
                    color = Paint(_litPane, Between(0.75f, 1.0f));
                }
                into.Quad(side.At(across - width * 0.5f, up - height * 0.5f, proud), side.At(across + width * 0.5f, up - height * 0.5f, proud),
                    side.At(across + width * 0.5f, up + height * 0.5f, proud), side.At(across - width * 0.5f, up + height * 0.5f, proud), color, side.Out);
            }

            private bool IsLit() => _random.NextSingle() < _settings.Lit;

            /// <summary>Middles of as many bays about <paramref name="wide"/> metres apart as fit a side, a margin kept at its ends.</summary>
            private static IEnumerable<float> Bays(float length, float wide, float margin)
            {
                var count = Math.Max(1, (int)((length - margin * 2.0f) / wide));
                var step = (length - margin * 2.0f) / count;
                for (var i = 0; i < count; i++)
                {
                    yield return -length * 0.5f + margin + step * (i + 0.5f);
                }
            }

            // ---- styles ----

            private Vector3 Hotel()
            {
                var width = Length(_settings.Width, 11.0f, 18.0f);
                var depth = Length(_settings.Depth, 10.0f, 13.0f);
                var floors = Math.Max(2, Storeys(3, 7));
                var walls = Color(0, Pick(HotelWalls));
                var trim = Color(1, Vector3.Lerp(walls, Cream, 0.7f));
                var neon = Color(2, Pick(Neon));
                var middle = _random.Next(3);
                var ribbon = _random.Next(2) == 0;
                var every = _random.Next(1, 3);
                var edged = _random.Next(3) > 0;
                var height = GroundFloor + (floors - 1) * Storey;
                Block(new Vector3(0.0f, -Footing, 0.0f), width + 0.3f, Footing + 0.5f, depth + 0.3f, walls * 0.8f);
                Block(Vector3.Zero, width, height, depth, walls);
                var sides = Sides(Vector3.Zero, width, depth);
                var front = sides[0];
                Shops(front, trim, neon);

                // The middle of the front belongs to the fin or the stair tower.
                var clear = 0.0f;
                if (middle != 2)
                {
                    clear = 1.7f;
                }
                for (var floor = 1; floor < floors; floor++)
                {
                    var up = GroundFloor + (floor - 1) * Storey + Storey * 0.52f;
                    for (var i = 0; i < sides.Length; i++)
                    {
                        var side = sides[i];
                        var wide = 1.5f;
                        var apart = 2.6f;
                        if (ribbon && i == 0)
                        {
                            wide = 2.5f;
                            apart = 2.9f;
                        }
                        foreach (var across in Bays(side.Length, apart, 0.7f))
                        {
                            if (i == 0 && MathF.Abs(across) - wide * 0.5f < clear)
                            {
                                continue;
                            }
                            Pane(side, across, up, wide, 1.6f, IsLit());
                            if (i < 2 || i == 3)
                            {
                                Bar(side, across, up - 0.88f, wide + 0.24f, 0.14f, 0.14f, trim);
                            }
                        }
                    }
                    if (floor % every == 0)
                    {
                        Bar(front, 0.0f, up + 1.16f, width, 0.22f, 0.65f, trim);
                        if (edged)
                        {
                            // A tube along the ledge's lip.
                            Bar(front, 0.0f, up + 1.16f, width - 0.3f, 0.09f, 0.72f, neon, shines: true);
                        }
                    }
                }

                Block(new Vector3(0.0f, height, 0.0f), width + 0.5f, 0.5f, depth + 0.5f, trim);
                Bar(Sides(Vector3.Zero, width + 0.5f, depth + 0.5f)[0], 0.0f, height + 0.25f, width, 0.12f, 0.08f, neon, shines: true);
                switch (middle)
                {
                    case 0:
                        // A fin up the front, past the roof, edged with neon.
                        var fin = height - 4.4f + Between(1.6f, 3.2f);
                        Bar(front, 0.0f, 4.4f + fin * 0.5f, 1.2f, fin, 0.95f, Cream);
                        Bar(front, -0.68f, 4.4f + fin * 0.5f, 0.12f, fin - 0.5f, 0.85f, neon, shines: true);
                        Bar(front, 0.68f, 4.4f + fin * 0.5f, 0.12f, fin - 0.5f, 0.85f, neon, shines: true);
                        break;
                    case 1:
                        // A stair tower of glass blocks, stepped at the top.
                        Bar(front, 0.0f, height * 0.5f + 2.6f, 3.0f, height - 4.0f, 0.5f, trim);
                        Bar(front, 0.0f, height + 1.5f, 1.8f, 1.8f, 0.5f, trim);
                        Pane(front, 0.0f, height * 0.5f + 2.3f, 1.3f, height - 6.0f, lit: true, 0.55f);
                        Bar(front, 0.0f, height + 1.5f, 0.9f, 0.9f, 0.62f, neon, shines: true);
                        break;
                    default:
                        // A parapet rising in steps to the middle, and tubes up both corners.
                        Bar(front, 0.2f - width * 0.5f, GroundFloor + (height - GroundFloor) * 0.5f, 0.16f, height - GroundFloor - 0.4f, 0.2f, neon, shines: true);
                        Bar(front, width * 0.5f - 0.2f, GroundFloor + (height - GroundFloor) * 0.5f, 0.16f, height - GroundFloor - 0.4f, 0.2f, neon, shines: true);
                        for (var step = 0; step < 3; step++)
                        {
                            _solid.Box(new Vector3(0.0f, height + 0.5f + 0.35f + step * 0.7f, depth * 0.5f - 0.2f), new Vector3(width * (0.62f - step * 0.17f), 0.7f, 0.4f), Paint(Vector3.Lerp(walls, trim, step * 0.5f)));
                        }
                        Bar(front, 0.0f, height + 1.55f, width * 0.2f, 0.5f, 0.12f, neon, shines: true);
                        break;
                }
                RoofUnits(new Vector3(0.0f, height + 0.5f, -depth * 0.15f), width * 0.7f, depth * 0.5f, walls * 0.85f);
                return new Vector3(width, height, depth);
            }

            /// <summary>The street front: panes between piers, a striped awning over all but the way in.</summary>
            private void Shops(Side front, Vector3 trim, Vector3 neon)
            {
                var index = 0;
                var bays = Bays(front.Length, 4.4f, 0.4f).ToArray();
                var door = bays.Length / 2;
                var step = front.Length / bays.Length;
                foreach (var across in bays)
                {
                    var wide = step - 1.0f;
                    Pane(front, across, 1.9f, wide, 2.8f, lit: true);
                    Bar(front, across, 1.9f, 0.1f, 2.8f, 0.12f, _darkPane * 0.7f);
                    if (index == door)
                    {
                        Bar(front, across, 3.5f, wide + 0.4f, 0.2f, 1.9f, Cream);
                        Bar(front, across, 3.5f, wide + 0.2f, 0.1f, 1.98f, neon, shines: true);
                    }
                    else
                    {
                        const int stripes = 6;
                        for (var stripe = 0; stripe < stripes; stripe++)
                        {
                            var left = across + wide * ((float)stripe / stripes - 0.5f);
                            var right = left + wide / stripes;
                            var color = Paint(Cream);
                            if (stripe % 2 == 0)
                            {
                                color = Paint(Vector3.Lerp(neon, Cream, 0.35f));
                            }
                            var a = front.At(left, 3.55f, 0.02f);
                            var b = front.At(right, 3.55f, 0.02f);
                            var c = front.At(right, 3.05f, 1.35f);
                            var d = front.At(left, 3.05f, 1.35f);
                            _solid.Quad(a, b, c, d, color, Vector3.UnitY);
                            // Seen from the pavement too.
                            _solid.Quad(a, b, c, d, color * new Vector4(0.7f, 0.7f, 0.7f, 1.0f), -Vector3.UnitY);
                        }
                    }
                    index++;
                }
                Bar(front, 0.0f, 3.75f, front.Length, 0.3f, 0.3f, trim);
            }

            private Vector3 Tower()
            {
                var width = Length(_settings.Width, 14.0f, 22.0f);
                var depth = Length(_settings.Depth, 14.0f, 20.0f);
                var floors = Math.Max(4, Storeys(10, 20));
                var walls = Color(0, Pick(TowerWalls));
                var trim = Color(1, Vector3.Lerp(walls, Cream, 0.45f));
                var neon = Color(2, Pick(Neon));
                var tiers = Math.Min(_random.Next(1, 4), floors / 4);
                var piers = _random.Next(2) == 0;
                var foot = 0.0f;
                var w = width;
                var d = depth;
                Block(new Vector3(0.0f, -Footing, 0.0f), width + 1.0f, Footing + 0.6f, depth + 1.0f, trim * 0.8f);
                var left = floors;
                for (var tier = 0; tier < tiers; tier++)
                {
                    var here = left;
                    if (tier < tiers - 1)
                    {
                        here = Math.Max(2, (int)(left * 0.55f));
                    }
                    left -= here;
                    var tall = here * Storey + 0.8f;
                    Block(new Vector3(0.0f, foot, 0.0f), w, tall, d, walls);
                    foreach (var side in Sides(new Vector3(0.0f, foot, 0.0f), w, d))
                    {
                        for (var floor = 0; floor < here; floor++)
                        {
                            // Rooms along a floor light up a few bays at a time, and dark ones make one long pane.
                            var up = floor * Storey + Storey * 0.55f;
                            Pane(side, 0.0f, up, side.Length - 1.4f, 2.0f, lit: false);
                            foreach (var across in Bays(side.Length, 2.3f, 0.7f))
                            {
                                if (_random.NextSingle() < _settings.Lit * 0.75f)
                                {
                                    Pane(side, across, up, 1.9f, 1.8f, lit: true, Proud * 2.0f);
                                }
                            }
                        }
                        if (piers)
                        {
                            foreach (var across in Bays(side.Length, 4.6f, -1.6f))
                            {
                                if (MathF.Abs(across) < side.Length * 0.5f)
                                {
                                    Bar(side, across, tall * 0.5f, 0.45f, tall, 0.35f, trim);
                                }
                            }
                        }
                    }
                    foot += tall;
                    Block(new Vector3(0.0f, foot, 0.0f), w + 0.6f, 0.5f, d + 0.6f, trim);
                    foreach (var side in Sides(new Vector3(0.0f, foot, 0.0f), w + 0.6f, d + 0.6f))
                    {
                        Bar(side, 0.0f, 0.25f, side.Length, 0.14f, 0.08f, neon, shines: true);
                    }
                    if (tier < tiers - 1)
                    {
                        w *= 0.74f;
                        d *= 0.74f;
                    }
                }
                if (_random.Next(2) == 0)
                {
                    // A mast with a light at its tip.
                    Block(new Vector3(0.0f, foot + 0.5f, 0.0f), w * 0.4f, 2.2f, d * 0.4f, trim);
                    Block(new Vector3(0.0f, foot + 2.7f, 0.0f), 0.5f, 8.0f, 0.5f, trim * 0.7f);
                    _glow.Box(new Vector3(0.0f, foot + 11.1f, 0.0f), Vector3.UnitX, new Vector3(0.8f), Paint(neon, NeonShine));
                }
                else
                {
                    RoofUnits(new Vector3(0.0f, foot + 0.5f, 0.0f), w * 0.7f, d * 0.7f, walls * 0.8f);
                }
                return new Vector3(width, foot, depth);
            }

            private void RoofUnits(Vector3 middle, float width, float depth, Vector3 color)
            {
                var count = _random.Next(2, 4);
                for (var i = 0; i < count; i++)
                {
                    // Each in its own strip of the roof, so no two run into each other.
                    var strip = width / count;
                    var wide = strip * Between(0.45f, 0.8f);
                    Block(middle + new Vector3(-width * 0.5f + strip * (i + 0.5f), 0.0f, Between(-0.3f, 0.3f) * depth), wide, Between(0.9f, 2.0f), MathF.Min(depth * 0.4f, Between(1.4f, 2.6f)), Vector3.Lerp(color, Stone, 0.3f));
                }
            }

            private Vector3 House()
            {
                var width = Length(_settings.Width, 6.5f, 10.0f);
                var depth = Length(_settings.Depth, 6.0f, 8.0f);
                var floors = Storeys(1, 2);
                var walls = Color(0, Pick(HouseWalls));
                var trim = Color(1, Timber);
                var roof = Color(2, Pick(Roofs));
                const float storey = 2.7f;
                var height = floors * storey + 0.3f;
                var timbered = _random.Next(2) == 0;
                Block(new Vector3(0.0f, -Footing, 0.0f), width + 0.24f, Footing + 0.45f, depth + 0.24f, Stone);
                Block(Vector3.Zero, width, height, depth, walls);
                var sides = Sides(Vector3.Zero, width, depth);
                var front = sides[0];
                var door = Between(-0.2f, 0.2f) * width;
                Bar(front, door, 1.35f, 1.1f, 2.1f, 0.08f, trim);
                Bar(front, door, 2.55f, 1.8f, 0.12f, 0.8f, roof);
                Bar(front, door, 0.2f, 1.6f, 0.3f, 0.7f, Stone);
                for (var floor = 0; floor < floors; floor++)
                {
                    var up = floor * storey + 1.75f;
                    for (var i = 0; i < sides.Length; i++)
                    {
                        foreach (var across in Bays(sides[i].Length, 2.1f, 0.4f))
                        {
                            if (i == 0 && floor == 0 && MathF.Abs(across - door) < 1.45f)
                            {
                                continue;
                            }
                            Bar(sides[i], across, up, 1.16f, 1.26f, 0.06f, trim);
                            Pane(sides[i], across, up, 0.96f, 1.06f, IsLit(), 0.08f);
                            if (!timbered && i == 0)
                            {
                                Bar(sides[i], across - 0.8f, up, 0.4f, 1.26f, 0.07f, roof);
                                Bar(sides[i], across + 0.8f, up, 0.4f, 1.26f, 0.07f, roof);
                            }
                        }
                        if (timbered)
                        {
                            Bar(sides[i], 0.0f, (floor + 1) * storey + 0.2f, sides[i].Length, 0.2f, 0.07f, trim);
                            Bar(sides[i], sides[i].Length * 0.5f - 0.1f, (floor + 0.5f) * storey + 0.2f, 0.2f, storey, 0.07f, trim);
                            Bar(sides[i], 0.1f - sides[i].Length * 0.5f, (floor + 0.5f) * storey + 0.2f, 0.2f, storey, 0.07f, trim);
                        }
                    }
                }
                Gable(width, height, depth, Between(0.75f, 1.05f), walls, roof, trim);
                return new Vector3(width, height, depth);
            }

            /// <summary>A roof with its ridge along the front, thick at the eaves, and the wall filled in under its ends.</summary>
            private void Gable(float width, float height, float depth, float pitch, Vector3 walls, Vector3 roof, Vector3 trim)
            {
                const float over = 0.5f;
                const float thick = 0.24f;
                var rise = depth * 0.5f * pitch;
                var x = width * 0.5f + over;
                var z = depth * 0.5f + over;
                var eaves = height - over * pitch;
                Vector3 Ridge(float side, float drop) => new(x * side, height + rise - drop + thick, 0.0f);
                Vector3 Edge(float side, float way, float drop) => new(x * side, eaves - drop + thick, z * way);
                for (var way = -1; way <= 1; way += 2)
                {
                    var outward = new Vector3(0.0f, 1.0f, way * pitch);
                    _solid.Quad(Ridge(-1.0f, 0.0f), Ridge(1.0f, 0.0f), Edge(1.0f, way, 0.0f), Edge(-1.0f, way, 0.0f), Paint(roof), outward);
                    _solid.Quad(Ridge(-1.0f, thick), Ridge(1.0f, thick), Edge(1.0f, way, thick), Edge(-1.0f, way, thick), Paint(roof, 0.55f), -outward);
                    _solid.Quad(Edge(-1.0f, way, 0.0f), Edge(1.0f, way, 0.0f), Edge(1.0f, way, thick), Edge(-1.0f, way, thick), Paint(trim), new Vector3(0.0f, 0.0f, way));
                    for (var side = -1; side <= 1; side += 2)
                    {
                        _solid.Quad(Ridge(side, 0.0f), Edge(side, way, 0.0f), Edge(side, way, thick), Ridge(side, thick), Paint(trim), new Vector3(side, 0.0f, 0.0f));
                    }
                }
                for (var side = -1; side <= 1; side += 2)
                {
                    var at = width * 0.5f * side;
                    _solid.Triangle(new Vector3(at, height, -depth * 0.5f), new Vector3(at, height, depth * 0.5f), new Vector3(at, height + rise, 0.0f), Paint(walls, 0.85f), new Vector3(side, 0.0f, 0.0f));
                }
                var stack = Between(0.2f, 0.36f) * width;
                Block(new Vector3(stack, height + rise * 0.3f, -depth * 0.2f), 0.8f, rise * 0.7f + 1.0f, 0.8f, Stone);
                Block(new Vector3(stack, height + rise + 1.0f, -depth * 0.2f), 1.0f, 0.2f, 1.0f, Stone * 0.7f);
            }
        }
    }
}
