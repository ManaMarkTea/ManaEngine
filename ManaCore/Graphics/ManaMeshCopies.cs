using System.Numerics;

namespace ManaCore.Graphics
{
    /// <summary>
    /// Copies of one mesh standing near each other: what the renderer keeps or leaves out together. Made once and kept
    /// while its copies stand still.
    /// </summary>
    public sealed class ManaMeshCluster
    {
        /// <summary>Where each copy stands in the world.</summary>
        public Matrix4x4[] Places { get; }

        /// <summary>Each copy's matrix for its normals.</summary>
        public Matrix4x4[] NormalPlaces { get; }

        /// <summary>Where the whole thing each copy is part of stands (xyz its foot, w how far it reaches round it); null when nobody asks.</summary>
        public Vector4[]? Stands { get; }

        /// <summary>The box round every copy of the mesh the cluster was made for.</summary>
        public (Vector3 Min, Vector3 Max) Bounds { get; }

        public ManaMeshCluster(ManaMeshCpuData mesh, Matrix4x4[] places, Vector4[]? stands = null)
        {
            Places = places;
            Stands = stands;
            NormalPlaces = new Matrix4x4[places.Length];
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            for (var i = 0; i < places.Length; i++)
            {
                if (!Matrix4x4.Invert(places[i], out var inverse))
                {
                    inverse = Matrix4x4.Identity;
                }
                NormalPlaces[i] = Matrix4x4.Transpose(inverse);
                var (low, high) = mesh.WorldBounds(places[i]);
                min = Vector3.Min(min, low);
                max = Vector3.Max(max, high);
            }
            Bounds = (min, max);
        }
    }

    /// <summary>
    /// Many copies of one mesh in a single render record (<see cref="ManaRenderMeshInstance.Copies"/>), in clusters: the
    /// renderer leaves out each cluster a view cannot see and draws the copies of the rest together, so a forest costs a
    /// draw or two for each different tree however many there are.
    /// </summary>
    public sealed class ManaMeshCopies
    {
        /// <summary>The clusters to draw and how much of each shows (<see cref="ManaRenderMeshInstance.Fade"/>).</summary>
        public IReadOnlyList<(ManaMeshCluster Cluster, float Fade)> Clusters { get; }

        public int Count { get; }

        public (Vector3 Min, Vector3 Max) Bounds { get; }

        public ManaMeshCopies(IReadOnlyList<(ManaMeshCluster Cluster, float Fade)> clusters)
        {
            Clusters = clusters;
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var (cluster, _) in clusters)
            {
                Count += cluster.Places.Length;
                min = Vector3.Min(min, cluster.Bounds.Min);
                max = Vector3.Max(max, cluster.Bounds.Max);
            }
            Bounds = (min, max);
        }
    }
}
