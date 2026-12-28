using Mana.Code.Animation;
using ManaCore.Graphics;

namespace Mana.Code.Nodes
{
    // Root of an imported rigged model. Exists to own the per-frame ordering that skinning needs and
    // that the plain component tick can't express: a component on a bone node would run after that
    // node's world transform was already computed, and a component on the root would run after the
    // whole subtree had. So the actor drives all three phases itself.
    public class ManaSkeletalActorNode : ManaSceneNode
    {
        private readonly List<ManaSkinnedMeshComponent> skinnedMeshes = new();

        public ManaSkeletalAnimationComponent Animation { get; }
        public ManaSkeleton? Skeleton { get; set; }
        public IReadOnlyList<ManaSkinnedMeshComponent> SkinnedMeshes => skinnedMeshes;

        // Skinning rewrites vertex buffers every frame the pose changes; off by default the actor is
        // a plain static model frozen in its bind pose.
        public bool SkinningEnabled { get; set; } = true;

        public ManaSkeletalActorNode(ManaContext context, Matrix4x4 localTransform) : base(context, localTransform)
        {
            Animation = new ManaSkeletalAnimationComponent(this);
            Components.Add(Animation);
        }

        // The model's own nodes, told apart from whatever a game hangs on the actor (a cape, a name tag).
        private List<ManaSceneNode>? rig;

        /// <summary>Says that everything under the actor now is its model, which <see cref="TakeRig"/> replaces.</summary>
        public void MarkRig() => rig = Children.ToList();

        /// <summary>
        /// Becomes another model in place: <paramref name="from"/>'s nodes, skin and clips move here and the old ones go,
        /// so whatever holds this actor goes on holding it. Needs <see cref="MarkRig"/> once first.
        /// </summary>
        public void TakeRig(ManaSkeletalActorNode from)
        {
            foreach (var node in rig ?? [])
            {
                RemoveChild(node);
            }
            var taken = from.Children.ToList();
            foreach (var node in taken)
            {
                from.RemoveChild(node);
                AddChild(node);
            }
            rig = taken;
            Skeleton = from.Skeleton;
            skinnedMeshes.Clear();
            skinnedMeshes.AddRange(from.skinnedMeshes);
            Animation.ChangeRig(from.Animation.Clips);
        }

        public void RegisterSkinnedMesh(ManaSkinnedMeshComponent skinnedMesh)
        {
            skinnedMeshes.Add(skinnedMesh);
        }

        // True for a rig that animates by moving whole meshes around the node tree rather than by
        // deforming vertices -- the Kenney blocky characters are built this way, one mesh per body
        // part parented to the node the animation drives. Such a rig has no skeleton and no skin
        // bindings, so anything that reads those has to have a path for it.
        public bool IsRigidRig => Skeleton == null || SkinnedMeshes.Count == 0;

        // Composes a descendant's local transforms up to (but not including) this actor. The actor's
        // own transform is excluded so the result is in the actor's own space, independent of where it
        // has been placed in the world.
        public Matrix4x4 GetNodeToActorTransform(ManaSceneNode node)
        {
            var result = Matrix4x4.Identity;
            for (var current = node; current != null && !ReferenceEquals(current, this); current = current.Parent)
            {
                result *= current.LocalTransform;
            }

            return result;
        }

        // Bounds of the model in this actor's own space, ignoring the actor's own transform. Uses the
        // untouched bind pose for a skinned rig so an in-progress animation cannot skew the result,
        // and the mesh geometry in place for a rigid one.
        public bool TryGetLocalBounds(out Vector3 min, out Vector3 max)
        {
            min = new Vector3(float.MaxValue);
            max = new Vector3(float.MinValue);

            foreach (var skinnedMesh in skinnedMeshes)
            {
                Accumulate(skinnedMesh.Binding.BindPositions, GetNodeToActorTransform(skinnedMesh.Owner), ref min, ref max);
            }

            if (skinnedMeshes.Count == 0)
            {
                AccumulateRigidBounds(this, ref min, ref max);
            }

            return min.X <= max.X;
        }

        // Plain floats, not Vector3 maths over the array: the phones' ahead-of-time code has misread vector arrays,
        // and this measure sets the player's size, speed and camera.
        private static void Accumulate(Vector3[] positions, Matrix4x4 m, ref Vector3 min, ref Vector3 max)
        {
            var xyz = System.Runtime.InteropServices.MemoryMarshal.Cast<Vector3, float>(positions.AsSpan());
            float minX = min.X, minY = min.Y, minZ = min.Z, maxX = max.X, maxY = max.Y, maxZ = max.Z;
            for (var i = 0; i + 2 < xyz.Length; i += 3)
            {
                float x = xyz[i], y = xyz[i + 1], z = xyz[i + 2];
                var tx = x * m.M11 + y * m.M21 + z * m.M31 + m.M41;
                var ty = x * m.M12 + y * m.M22 + z * m.M32 + m.M42;
                var tz = x * m.M13 + y * m.M23 + z * m.M33 + m.M43;
                minX = MathF.Min(minX, tx);
                minY = MathF.Min(minY, ty);
                minZ = MathF.Min(minZ, tz);
                maxX = MathF.Max(maxX, tx);
                maxY = MathF.Max(maxY, ty);
                maxZ = MathF.Max(maxZ, tz);
            }
            min = new Vector3(minX, minY, minZ);
            max = new Vector3(maxX, maxY, maxZ);
        }

        private void AccumulateRigidBounds(ManaSceneNode node, ref Vector3 min, ref Vector3 max)
        {
            foreach (var renderer in node.GetComponents<MeshRendererComponent>())
            {
                if (renderer.Mesh == null)
                {
                    continue;
                }

                ManaMeshCpuData cpuData;
                try
                {
                    cpuData = renderer.Mesh.CpuData ?? renderer.Mesh.GetOrCreateCpuData();
                }
                catch (InvalidOperationException)
                {
                    continue;
                }

                Accumulate(cpuData.Positions, GetNodeToActorTransform(node), ref min, ref max);
            }

            foreach (var child in node.Children)
            {
                AccumulateRigidBounds(child, ref min, ref max);
            }
        }

        public override void UpdateTransform()
        {
            // 1. Pose the bones (writes bone LocalTransforms).
            Animation.Advance(ManaTime.GlobalTime.DeltaTime);

            // 2. Propagate to world space, and tick every component as usual.
            base.UpdateTransform();

            // 3. Skin against the world transforms step 2 just produced.
            if (!SkinningEnabled || Skeleton == null || skinnedMeshes.Count == 0)
            {
                return;
            }

            var poseChanged = Skeleton.UpdateBindSpaceToWorld();
            foreach (var skinnedMesh in skinnedMeshes)
            {
                skinnedMesh.ApplySkinning(poseChanged);
            }
        }
    }
}
