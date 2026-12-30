using ManaCore.Graphics;

namespace Mana.Code.Vegetation
{
    /// <summary>
    /// Joins a template's plain parts into one mesh: a planter of seventeen balls and boxes, a hundred times over, was
    /// seventeen lists of copies to cull and send for every view. Each part's colour goes in its vertices.
    /// </summary>
    internal static class ManaTemplateParts
    {
        public static ManaRenderMeshInstance[] Joined(ManaRenderMeshInstance[] parts)
        {
            var groups = new List<List<ManaRenderMeshInstance>>();
            foreach (var part in parts)
            {
                var into = groups.Find(group => CanJoin(part) && CanJoin(group[0]) && Surface(part) == Surface(group[0]));
                if (into != null)
                {
                    into.Add(part);
                }
                else
                {
                    groups.Add([part]);
                }
            }
            if (groups.Count == parts.Length)
            {
                return parts;
            }
            return [.. groups.Select(group =>
            {
                if (group.Count == 1)
                {
                    return group[0];
                }
                return Join(group);
            })];
        }

        // Pictures would need one atlas, and a mirrored part its triangles turned about: those stay as they are.
        private static bool CanJoin(ManaRenderMeshInstance part)
        {
            var data = part.MeshData;
            return part.OpacityMode == ManaOpacityMode.Opaque && !part.IsTransparent && !part.AlwaysOnTop && part.Copies == null
                && part.CustomShaderUniforms is not { Count: > 0 } && part.WorldTransform.GetDeterminant() > 0.0f
                && data.ViewId == null && data.ShaderColors == null && !data.Unshared && data.AlbedoFactor == null && data.AlbedoTexturePath == null
                && data.AlbedoTextureBytes == null && data.AlbedoDynamicTexture == null && data.NormalTexturePath == null
                && data.EmissionTexturePath == null && data.MetallicTexturePath == null && data.RoughnessTexturePath == null
                && data.OcclusionTexturePath == null && data.OpacityTexturePath == null
                && data.Normals.Length == data.Positions.Length;
        }

        private static readonly ManaMeshCpuData s_none = new()
        {
            Indexes = [], Positions = [], Normals = [], Colors = [], TextureCoordinates0 = [], TextureCoordinates1 = []
        };

        // The record with all that a joined mesh carries itself left out: what must be the same for two parts to join.
        private static ManaRenderMeshInstance Surface(ManaRenderMeshInstance part) => part with
        {
            Name = "", InstanceKey = null, MeshKey = null, MeshVersion = 0, HandoverGroup = null, StaticBatchKey = null, MeshData = s_none,
            WorldTransform = Matrix4x4.Identity, PrecisePosition = null, Albedo = Vector4.One, UvTransform = Vector4.Zero
        };

        private static ManaRenderMeshInstance Join(List<ManaRenderMeshInstance> group)
        {
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var colors = new List<Vector4>();
            var indexes = new List<uint>();
            foreach (var part in group)
            {
                var data = part.MeshData;
                var first = (uint)positions.Count;
                Matrix4x4.Invert(part.WorldTransform, out var inverse);
                var turn = Matrix4x4.Transpose(inverse);
                for (var i = 0; i < data.Positions.Length; i++)
                {
                    positions.Add(Vector3.Transform(data.Positions[i], part.WorldTransform));
                    normals.Add(Vector3.Normalize(Vector3.TransformNormal(data.Normals[i], turn)));
                    var color = part.Albedo;
                    // The shader raises both to the same power, so their product is the same made here.
                    if (i < data.Colors.Length)
                    {
                        color *= data.Colors[i];
                    }
                    colors.Add(color);
                }
                foreach (var index in data.Indexes)
                {
                    indexes.Add(first + index);
                }
            }
            return group[0] with
            {
                MeshKey = string.Join('+', group.Select(part => part.MeshKey)),
                MeshVersion = 0,
                WorldTransform = Matrix4x4.Identity,
                PrecisePosition = null,
                Albedo = Vector4.One,
                MeshData = new ManaMeshCpuData
                {
                    Indexes = [.. indexes], Positions = [.. positions], Normals = [.. normals], Colors = [.. colors],
                    TextureCoordinates0 = [], TextureCoordinates1 = []
                }
            };
        }
    }
}
