using System.Numerics;

namespace ManaCore.Graphics
{
    /// <summary>Whether something is in front of a camera, from its view-projection (row vectors, as System.Numerics builds them).</summary>
    public static class ManaFrustumTest
    {
        /// <summary>
        /// True when a world-space sphere meets the view: inside the four side planes and in front of the near one.
        /// The far plane is left out, so a reversed or infinite depth range answers the same.
        /// </summary>
        public static bool SphereMeets(Matrix4x4 viewProjection, Vector3 centre, float radius)
        {
            var m = viewProjection;
            var x = new Vector4(m.M11, m.M21, m.M31, m.M41);
            var y = new Vector4(m.M12, m.M22, m.M32, m.M42);
            var z = new Vector4(m.M13, m.M23, m.M33, m.M43);
            var w = new Vector4(m.M14, m.M24, m.M34, m.M44);
            return Meets(w + x, centre, radius)
                && Meets(w - x, centre, radius)
                && Meets(w + y, centre, radius)
                && Meets(w - y, centre, radius)
                && Meets(z, centre, radius);
        }

        private static bool Meets(Vector4 plane, Vector3 centre, float radius)
        {
            var normal = new Vector3(plane.X, plane.Y, plane.Z);
            var length = normal.Length();
            if (length < 1e-12f)
            {
                return true;
            }
            return (Vector3.Dot(normal, centre) + plane.W) / length >= -radius;
        }
    }
}
