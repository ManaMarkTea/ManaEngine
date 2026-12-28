using System.Numerics;


namespace ManaGraphics.Code.Graphics
{
    /// <summary>
    /// Which of the catalogue's stars and lines can show in each patch of sky, so a pixel looks at the few near it and not
    /// at all of them. The patches are a cube's faces cut into squares; include/star_catalogue.wgsl finds a direction's
    /// patch the same way.
    /// </summary>
    internal static class ManaConstellationCells
    {
        /// <summary>How far from a star and from a line the shader still draws something, radians, with room for rounding.</summary>
        public const double StarReach = 0.0147;
        public const double LineReach = 0.0016;

        /// <summary>Eight words a patch: a bit for each star, then one for each segment.</summary>
        public static uint[] Build()
        {
            const int cells = ManaConstellationTable.Cells;
            var words = new uint[6 * cells * cells * 8];
            for (var cell = 0; cell < 6 * cells * cells; cell++)
            {
                var center = Direction(cell, 0.5f, 0.5f);
                var radius = 0.0;
                foreach (var (u, v) in new[] { (0.0f, 0.0f), (1.0f, 0.0f), (0.0f, 1.0f), (1.0f, 1.0f) })
                {
                    radius = Math.Max(radius, Angle(center, Direction(cell, u, v)));
                }
                for (var star = 0; star < ManaConstellationTable.Stars.Length / 4; star++)
                {
                    if (Angle(center, Star(star)) <= radius + StarReach)
                    {
                        words[cell * 8 + star / 32] |= 1u << (star % 32);
                    }
                }
                for (var segment = 0; segment < ManaConstellationTable.Segments.Length / 4; segment++)
                {
                    var a = Star((int)ManaConstellationTable.Segments[segment * 4]);
                    var b = Star((int)ManaConstellationTable.Segments[segment * 4 + 1]);
                    if (AngleToArc(center, a, b) <= radius + LineReach)
                    {
                        words[cell * 8 + 4 + segment / 32] |= 1u << (segment % 32);
                    }
                }
            }
            return words;
        }

        /// <summary>The patch a direction is in, as the shader works it out.</summary>
        public static int CellOf(Vector3 direction)
        {
            const int cells = ManaConstellationTable.Cells;
            var size = Vector3.Abs(direction);
            var face = 4;
            var across = new Vector2(direction.X, direction.Y) / size.Z;
            var along = direction.Z;
            if (size.X >= size.Y && size.X >= size.Z)
            {
                face = 0;
                across = new Vector2(direction.Y, direction.Z) / size.X;
                along = direction.X;
            }
            else if (size.Y >= size.Z)
            {
                face = 2;
                across = new Vector2(direction.X, direction.Z) / size.Y;
                along = direction.Y;
            }
            if (along < 0.0f)
            {
                face++;
            }
            var x = Math.Clamp((int)((across.X * 0.5f + 0.5f) * cells), 0, cells - 1);
            var y = Math.Clamp((int)((across.Y * 0.5f + 0.5f) * cells), 0, cells - 1);
            return (face * cells + y) * cells + x;
        }

        // A direction in a patch, at a share of the way across it each way: CellOf turned round.
        private static Vector3 Direction(int cell, float u, float v)
        {
            const int cells = ManaConstellationTable.Cells;
            var face = cell / (cells * cells);
            var p = (cell % cells + u) / cells * 2.0f - 1.0f;
            var q = (cell / cells % cells + v) / cells * 2.0f - 1.0f;
            var side = 1.0f - 2.0f * (face % 2);
            return Vector3.Normalize((face / 2) switch
            {
                0 => new Vector3(side, p, q),
                1 => new Vector3(p, side, q),
                _ => new Vector3(p, q, side)
            });
        }

        internal static Vector3 Star(int star) =>
            Vector3.Normalize(new Vector3(ManaConstellationTable.Stars[star * 4], ManaConstellationTable.Stars[star * 4 + 1], ManaConstellationTable.Stars[star * 4 + 2]));

        private static double Angle(Vector3 a, Vector3 b) => 2.0 * Math.Asin(Math.Min(1.0, Vector3.Distance(a, b) * 0.5));

        private static double AngleToArc(Vector3 point, Vector3 a, Vector3 b)
        {
            var normal = Vector3.Normalize(Vector3.Cross(a, b));
            if (Vector3.Dot(Vector3.Cross(a, point), normal) > 0.0f && Vector3.Dot(Vector3.Cross(point, b), normal) > 0.0f)
            {
                return Math.Asin(Math.Min(1.0, Math.Abs(Vector3.Dot(point, normal))));
            }
            return Math.Min(Angle(point, a), Angle(point, b));
        }
    }
}
