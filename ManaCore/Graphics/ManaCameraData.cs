using System.Numerics;

namespace ManaCore.Graphics
{
    public readonly record struct ManaCameraData(
        Matrix4x4 View,
        Matrix4x4 Projection,
        Vector3 Position,
        float NearClipPlane,
        float FarClipPlane)
    {
        /// <summary>Player view for camera-specific meshes. The main camera uses zero.</summary>
        public int ViewId { get; init; }

        public ManaPosition? PrecisePosition { get; init; }

        /// <summary>What the camera follows, to be kept in sight: see <see cref="ManaRenderMeshInstance.ClearsViewAbove"/>. Null for nothing.</summary>
        public Vector3? Subject { get; init; }
    }
}
