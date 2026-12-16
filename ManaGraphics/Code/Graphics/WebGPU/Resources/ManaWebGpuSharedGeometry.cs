using ManaCore.Graphics;

namespace ManaGraphics.Code.Graphics.Resources
{
    /// <summary>
    /// GPU vertex and index buffers shared by every scene mesh drawn from the same CPU mesh data -- the copies a
    /// scatter, a prefab or a model library places -- and released when the last of them goes. Mesh data marked
    /// <see cref="ManaMeshCpuData.Unshared"/> (rewritten in place each frame) always gets buffers of its own.
    /// </summary>
    internal sealed class ManaWebGpuSharedGeometry
    {
        private sealed class Entry
        {
            public required ManaWebGpuMesh Mesh;
            public required ManaMeshCpuData Data;
            public int Users;
        }

        private readonly ManaWebGpuDevice _gpu;
        private readonly Dictionary<ManaMeshCpuData, Entry> _byData = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<ManaWebGpuMesh, Entry> _byMesh = new(ReferenceEqualityComparer.Instance);

        public ManaWebGpuSharedGeometry(ManaWebGpuDevice gpu)
        {
            _gpu = gpu;
        }

        /// <summary>Meshes with buffers at the moment, and the scene meshes drawing them.</summary>
        public int Count => _byData.Count;

        public int Users => _byData.Values.Sum(entry => entry.Users);

        public ManaWebGpuMesh Acquire(ManaMeshCpuData data, string name)
        {
            if (data.Unshared)
            {
                return ManaWebGpuMesh.CreateFromMeshData(_gpu, data, name);
            }
            if (!_byData.TryGetValue(data, out var entry))
            {
                entry = new Entry { Mesh = ManaWebGpuMesh.CreateFromMeshData(_gpu, data, name), Data = data };
                _byData[data] = entry;
                _byMesh[entry.Mesh] = entry;
            }
            entry.Users++;
            return entry.Mesh;
        }

        public void Release(ManaWebGpuMesh mesh)
        {
            if (!_byMesh.TryGetValue(mesh, out var entry))
            {
                mesh.Dispose();
                return;
            }
            entry.Users--;
            if (entry.Users > 0)
            {
                return;
            }
            _byMesh.Remove(mesh);
            _byData.Remove(entry.Data);
            mesh.Dispose();
        }

        /// <summary>Whether a scene mesh may rewrite these buffers in place for new data: only when nothing else draws them.</summary>
        public bool CanRewrite(ManaWebGpuMesh mesh, ManaMeshCpuData incoming)
        {
            if (!_byMesh.TryGetValue(mesh, out var entry))
            {
                return true;
            }
            if (entry.Users > 1)
            {
                return false;
            }
            return !_byData.TryGetValue(incoming, out var other) || other == entry;
        }

        /// <summary>The buffers were rewritten with <paramref name="incoming"/>: they belong to that data now.</summary>
        public void Rewritten(ManaWebGpuMesh mesh, ManaMeshCpuData incoming)
        {
            if (!_byMesh.TryGetValue(mesh, out var entry))
            {
                return;
            }
            _byData.Remove(entry.Data);
            entry.Data = incoming;
            if (incoming.Unshared)
            {
                // Rewritten every frame from now on: its own buffers, out of the shared table.
                _byMesh.Remove(mesh);
                return;
            }
            _byData[incoming] = entry;
        }
    }
}
