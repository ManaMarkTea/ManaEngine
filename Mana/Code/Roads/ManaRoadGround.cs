using Mana.Code.Nodes;

namespace Mana.Code.Roads
{
    /// <summary>The terrains roads lie on, and the other things in a level a road must find.</summary>
    internal static class ManaRoadGround
    {
        /// <summary>Every node of a kind in the level, or every component of it.</summary>
        public static List<T> All<T>(ManaContext context) where T : class
        {
            var found = new List<T>();
            void Walk(ManaSceneNode node)
            {
                if (node is T wanted)
                {
                    found.Add(wanted);
                }
                found.AddRange(node.Components.OfType<T>());
                foreach (var child in node.Children)
                {
                    Walk(child);
                }
            }
            lock (context.World.SceneLock)
            {
                foreach (var scene in context.World.Scenes)
                {
                    foreach (var node in scene.Children)
                    {
                        Walk(node);
                    }
                }
            }
            return found;
        }

        /// <summary>The highest terrain at an x, z of the frame <paramref name="world"/> places, in that frame; null where there is none.</summary>
        public static Func<float, float, float?> Under(IReadOnlyList<ManaTerrainNode> terrains, Matrix4x4 world)
        {
            if (!Matrix4x4.Invert(world, out var toRoad))
            {
                return (_, _) => null;
            }
            var under = new List<(ManaTerrainNode Terrain, Matrix4x4 To, Matrix4x4 Back)>();
            foreach (var terrain in terrains)
            {
                if (Matrix4x4.Invert(terrain.WorldTransform, out var toTerrain))
                {
                    under.Add((terrain, world * toTerrain, terrain.WorldTransform * toRoad));
                }
            }
            return (x, z) =>
            {
                float? highest = null;
                foreach (var (terrain, to, back) in under)
                {
                    var at = Vector3.Transform(new Vector3(x, 0.0f, z), to);
                    if (!terrain.Covers(at.X, at.Z))
                    {
                        continue;
                    }
                    var y = Vector3.Transform(new Vector3(at.X, terrain.HeightAt(at.X, at.Z), at.Z), back).Y;
                    if (highest == null || y > highest)
                    {
                        highest = y;
                    }
                }
                return highest;
            };
        }
    }
}
