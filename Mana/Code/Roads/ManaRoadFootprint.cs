namespace Mana.Code.Roads
{
    /// <summary>
    /// The ground that roads and junctions cover, asked a point at a time: what grows or stands beside a road keeps off
    /// it. Filed in squares, so a wood of thousands asks quickly. A road well above or below a point does not cover it.
    /// </summary>
    public sealed class ManaRoadFootprint
    {
        // A road this far above the ground is a bridge, and things may stand under it.
        private const float Storey = 4.0f;
        private const float Square = 8.0f;

        private readonly record struct Spot(Vector3 At, float Radius);
        private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C);

        private readonly Dictionary<(int, int), List<Spot>> _spots = new();
        private readonly Dictionary<(int, int), List<Triangle>> _triangles = new();
        private readonly float _margin;

        /// <summary><paramref name="margin"/> is how many metres past its edges a road covers.</summary>
        public ManaRoadFootprint(float margin)
        {
            _margin = MathF.Max(margin, 0.0f);
        }

        public bool IsEmpty => _spots.Count == 0 && _triangles.Count == 0;

        /// <summary>A road along a path, which <paramref name="place"/> puts in the world, with a pavement of <paramref name="verge"/> metres.</summary>
        public void Add(ManaRoadPath path, Matrix4x4 place, float verge)
        {
            for (var i = 0; i < path.Count; i++)
            {
                var at = Vector3.Transform(path.Centers[i], place);
                var edge = Vector3.Transform(path.At(i, path.Widths[i] * 0.5f + verge), place);
                var radius = Flat(edge - at) + _margin;
                File(_spots, at, at, radius, new Spot(at, radius));
            }
        }

        /// <summary>A junction's surface, which lies in the world's frame.</summary>
        public void Add(ManaRoadChunk surface)
        {
            var points = surface.Surface.Positions;
            var indexes = surface.Surface.Indexes;
            for (var i = 0; i + 2 < indexes.Count; i += 3)
            {
                var triangle = new Triangle(points[(int)indexes[i]] + surface.Center, points[(int)indexes[i + 1]] + surface.Center,
                    points[(int)indexes[i + 2]] + surface.Center);
                File(_triangles, Vector3.Min(Vector3.Min(triangle.A, triangle.B), triangle.C),
                    Vector3.Max(Vector3.Max(triangle.A, triangle.B), triangle.C), _margin, triangle);
            }
        }

        public bool Covers(Vector3 at)
        {
            var square = SquareOf(at.X, at.Z);
            if (_spots.TryGetValue(square, out var spots))
            {
                foreach (var spot in spots)
                {
                    if (Flat(at - spot.At) < spot.Radius && MathF.Abs(at.Y - spot.At.Y) < Storey)
                    {
                        return true;
                    }
                }
            }
            if (_triangles.TryGetValue(square, out var triangles))
            {
                foreach (var triangle in triangles)
                {
                    if (MathF.Abs(at.Y - triangle.A.Y) < Storey && IsNear(at, triangle))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private bool IsNear(Vector3 at, Triangle triangle)
        {
            var ab = Side(triangle.A, triangle.B, at);
            var bc = Side(triangle.B, triangle.C, at);
            var ca = Side(triangle.C, triangle.A, at);
            if ((ab >= 0.0f && bc >= 0.0f && ca >= 0.0f) || (ab <= 0.0f && bc <= 0.0f && ca <= 0.0f))
            {
                return true;
            }
            return ToEdge(at, triangle.A, triangle.B) < _margin || ToEdge(at, triangle.B, triangle.C) < _margin
                || ToEdge(at, triangle.C, triangle.A) < _margin;
        }

        private static float Side(Vector3 a, Vector3 b, Vector3 at) => (b.X - a.X) * (at.Z - a.Z) - (b.Z - a.Z) * (at.X - a.X);

        private static float ToEdge(Vector3 at, Vector3 a, Vector3 b)
        {
            var from = new Vector2(a.X, a.Z);
            var along = new Vector2(b.X, b.Z) - from;
            var to = new Vector2(at.X, at.Z) - from;
            var share = Math.Clamp(Vector2.Dot(to, along) / MathF.Max(along.LengthSquared(), 1e-6f), 0.0f, 1.0f);
            return Vector2.Distance(to, along * share);
        }

        private static float Flat(Vector3 across) => new Vector2(across.X, across.Z).Length();

        private static (int, int) SquareOf(float x, float z) => ((int)MathF.Floor(x / Square), (int)MathF.Floor(z / Square));

        private static void File<T>(Dictionary<(int, int), List<T>> squares, Vector3 low, Vector3 high, float reach, T item)
        {
            var (firstX, firstZ) = SquareOf(low.X - reach, low.Z - reach);
            var (lastX, lastZ) = SquareOf(high.X + reach, high.Z + reach);
            for (var x = firstX; x <= lastX; x++)
            {
                for (var z = firstZ; z <= lastZ; z++)
                {
                    if (!squares.TryGetValue((x, z), out var items))
                    {
                        squares[(x, z)] = items = new List<T>();
                    }
                    items.Add(item);
                }
            }
        }
    }
}
