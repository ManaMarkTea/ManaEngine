#if !MANA_BROWSER
using System.Numerics;
using ManaCore.Graphics;

namespace ManaGraphics.Code.Graphics.Xr
{
    /// <summary>
    /// What the player sees of their hands in VR: each held controller (a handle and head along the grip pose) with a
    /// short glowing ray from its tip, or -- with the controllers put down and hand tracking on -- a small sphere at
    /// every joint. Added to each frame's render scene from the last poses, then re-posed at eye time from the frame's
    /// own prediction (<see cref="Repose"/>), so they never trail the head.
    /// </summary>
    internal static class ManaXrControllerVisuals
    {
        private const float RayLength = 0.6f;

        private static readonly ManaMeshCpuData ControllerMesh = Merge(
            Box(new Vector3(0.0f, -0.005f, 0.035f), new Vector3(0.036f, 0.034f, 0.11f)),
            Box(new Vector3(0.0f, 0.012f, -0.035f), new Vector3(0.06f, 0.026f, 0.05f)));
        private static readonly ManaMeshCpuData RayMesh = Box(new Vector3(0.0f, 0.0f, -0.5f), new Vector3(0.003f, 0.003f, 1.0f));
        private static readonly ManaMeshCpuData JointMesh = Sphere(8, 12);

        private static readonly string[] Sides = { "left", "right" };

        /// <summary>The scene's meshes with the hands' added, where VR is drawing.</summary>
        public static IReadOnlyList<ManaRenderMeshInstance> Append(IReadOnlyList<ManaRenderMeshInstance> meshes)
        {
            var added = new List<ManaRenderMeshInstance>();
            for (var hand = 0; hand < 2; hand++)
            {
                var controller = Controller(hand);
                if (controller.Tracked)
                {
                    added.Add(Instance($"xr:controller:{Sides[hand]}", "xr:controller", ControllerMesh, GripMatrix(controller),
                        new Vector4(0.16f, 0.17f, 0.2f, 1.0f), emission: 0.0f));
                    added.Add(Instance($"xr:ray:{Sides[hand]}", "xr:ray", RayMesh, RayMatrix(controller),
                        new Vector4(0.45f, 0.8f, 1.0f, 1.0f), emission: 1.5f));
                    continue;
                }
                var tracked = Hand(hand);
                if (!tracked.Tracked)
                {
                    continue;
                }
                for (var joint = 0; joint < ManaXrHand.JointCount; joint++)
                {
                    if (tracked.JointValid[joint])
                    {
                        added.Add(Instance($"xr:joint:{Sides[hand]}:{joint}", "xr:joint", JointMesh, JointMatrix(tracked, joint),
                            new Vector4(0.85f, 0.72f, 0.62f, 1.0f), emission: 0.0f));
                    }
                }
            }
            if (added.Count == 0)
            {
                return meshes;
            }
            var all = new List<ManaRenderMeshInstance>(meshes.Count + added.Count);
            all.AddRange(meshes);
            all.AddRange(added);
            return all;
        }

        /// <summary>Moves the hands' resident meshes to their poses for the frame being drawn.</summary>
        public static void Repose(Action<string, Matrix4x4> repose)
        {
            for (var hand = 0; hand < 2; hand++)
            {
                var controller = Controller(hand);
                if (controller.Tracked)
                {
                    repose($"xr:controller:{Sides[hand]}", GripMatrix(controller));
                    repose($"xr:ray:{Sides[hand]}", RayMatrix(controller));
                }
                var tracked = Hand(hand);
                if (tracked.Tracked)
                {
                    for (var joint = 0; joint < ManaXrHand.JointCount; joint++)
                    {
                        repose($"xr:joint:{Sides[hand]}:{joint}", JointMatrix(tracked, joint));
                    }
                }
            }
        }

        private static ManaXrController Controller(int hand)
        {
            if (hand == 0)
            {
                return ManaXr.LeftController;
            }
            return ManaXr.RightController;
        }

        private static ManaXrHand Hand(int hand)
        {
            if (hand == 0)
            {
                return ManaXr.LeftHand;
            }
            return ManaXr.RightHand;
        }

        private static Matrix4x4 GripMatrix(ManaXrController controller) =>
            Matrix4x4.CreateFromQuaternion(controller.GripOrientation) * Matrix4x4.CreateTranslation(controller.GripPosition);

        private static Matrix4x4 RayMatrix(ManaXrController controller) =>
            Matrix4x4.CreateScale(1.0f, 1.0f, RayLength) * Matrix4x4.CreateFromQuaternion(controller.AimOrientation) *
            Matrix4x4.CreateTranslation(controller.AimPosition);

        private static Matrix4x4 JointMatrix(ManaXrHand hand, int joint) =>
            Matrix4x4.CreateScale(Math.Max(hand.JointRadii[joint], 0.004f)) * Matrix4x4.CreateTranslation(hand.JointPositions[joint]);

        private static ManaRenderMeshInstance Instance(string key, string meshKey, ManaMeshCpuData mesh, Matrix4x4 world, Vector4 colour, float emission)
        {
            return new ManaRenderMeshInstance
            {
                Name = key,
                InstanceKey = key,
                MeshKey = meshKey,
                MeshData = mesh,
                WorldTransform = world,
                Albedo = colour,
                Roughness = 0.45f,
                Emission = colour,
                EmissionStrength = emission,
                Unlit = emission > 0.0f,
                IncludeInEnvironmentCapture = false
            };
        }

        private static ManaMeshCpuData Box(Vector3 centre, Vector3 size)
        {
            var half = size * 0.5f;
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var indexes = new List<uint>();
            var faces = new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };
            foreach (var normal in faces)
            {
                // Two axes across the face, ordered so its corners wind counter-clockwise seen from outside.
                var u = new Vector3(normal.Y, normal.Z, normal.X);
                var v = Vector3.Cross(normal, u);
                var start = (uint)positions.Count;
                foreach (var (a, b) in new[] { (-1.0f, -1.0f), (1.0f, -1.0f), (1.0f, 1.0f), (-1.0f, 1.0f) })
                {
                    positions.Add(centre + (normal + u * a + v * b) * half);
                    normals.Add(normal);
                }
                indexes.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
            }
            return Mesh(positions, normals, indexes);
        }

        private static ManaMeshCpuData Sphere(int rings, int segments)
        {
            var positions = new List<Vector3>();
            var indexes = new List<uint>();
            for (var ring = 0; ring <= rings; ring++)
            {
                var polar = MathF.PI * ring / rings;
                for (var segment = 0; segment <= segments; segment++)
                {
                    var azimuth = 2.0f * MathF.PI * segment / segments;
                    positions.Add(new Vector3(MathF.Sin(polar) * MathF.Cos(azimuth), MathF.Cos(polar), MathF.Sin(polar) * MathF.Sin(azimuth)));
                }
            }
            var row = (uint)segments + 1;
            for (uint ring = 0; ring < rings; ring++)
            {
                for (uint segment = 0; segment < segments; segment++)
                {
                    var a = ring * row + segment;
                    var b = a + row;
                    indexes.AddRange(new[] { a, a + 1, b, b, a + 1, b + 1 });
                }
            }
            return Mesh(positions, positions, indexes);
        }

        private static ManaMeshCpuData Merge(ManaMeshCpuData first, ManaMeshCpuData second)
        {
            var offset = (uint)first.Positions.Length;
            return Mesh(first.Positions.Concat(second.Positions).ToList(), first.Normals.Concat(second.Normals).ToList(),
                first.Indexes.Concat(second.Indexes.Select(index => index + offset)).ToList());
        }

        private static ManaMeshCpuData Mesh(List<Vector3> positions, List<Vector3> normals, List<uint> indexes)
        {
            return new ManaMeshCpuData
            {
                Indexes = indexes.ToArray(),
                Positions = positions.ToArray(),
                Normals = normals.ToArray(),
                Colors = Enumerable.Repeat(Vector4.One, positions.Count).ToArray(),
                TextureCoordinates0 = new Vector2[positions.Count],
                TextureCoordinates1 = new Vector2[positions.Count]
            };
        }
    }
}
#endif
