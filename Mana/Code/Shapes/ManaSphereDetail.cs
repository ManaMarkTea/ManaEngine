using Mana.Code.Components;

namespace Mana.Code.Shapes
{
    /// <summary>
    /// How finely the Icospheres of a prefab are cut, by how large each one stands: 1,280 triangles suit a hill of snow,
    /// not a flower. They are smooth shaded, so only the outline tells.
    /// </summary>
    public static class ManaSphereDetail
    {
        // ---- Tuning ----
        /// <summary>Up to this wide, metres, 80 triangles close by.</summary>
        private const float Tiny = 0.3f;
        /// <summary>Up to this wide, metres, 320 triangles close by and 80 far off; above it 1,280 and 320.</summary>
        private const float Large = 4.0f;

        /// <summary>Cuts every Icosphere under <paramref name="root"/> to its size, coarser when <paramref name="far"/>. True if there was one.</summary>
        public static bool Fit(ManaSceneNode root, bool far)
        {
            root.UpdateTransform();
            var found = false;
            var stack = new Stack<ManaSceneNode>([root]);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                foreach (var renderer in node.GetComponents<MeshRendererComponent>())
                {
                    if (renderer.Mesh is not ManaIsoSphere sphere || !renderer.TryGetWorldBounds(out var min, out var max))
                    {
                        continue;
                    }
                    found = true;
                    var size = max - min;
                    var level = LevelFor(MathF.Max(size.X, MathF.Max(size.Y, size.Z)), far);
                    if (sphere.RecursionLevel > level)
                    {
                        sphere.RecursionLevel = level;
                        sphere.RebuildGeometry();
                    }
                }
                foreach (var child in node.Children)
                {
                    stack.Push(child);
                }
            }
            return found;
        }

        internal static int LevelFor(float width, bool far)
        {
            if (width <= Tiny)
            {
                return 1;
            }
            var level = 3;
            if (width <= Large)
            {
                level = 2;
            }
            if (far)
            {
                level--;
            }
            return level;
        }
    }
}
