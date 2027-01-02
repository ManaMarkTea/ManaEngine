using ManaCore.Loading;
using System.Text;
using ManaCore.Diagnostics;
using ManaCore.Graphics;
using ManaGraphics.Code.Diagnostics;

namespace ManaGraphics.Code.Graphics.Resources
{
    /// <summary>
    /// The scene meshes resident on the GPU, keyed by instance. A replaced or removed mesh is disposed a fixed number of
    /// frames later, once nothing in flight can still draw it.
    /// </summary>
    internal sealed unsafe class ManaWebGpuSceneMeshes : ManaWebGpuDeviceObject
    {
        private readonly ManaWebGpuMeshTextureCache _textures;
        private readonly ManaWebGpuEnvironment _environment;
        private readonly List<ManaWebGpuSceneMesh> _sceneMeshes = new();
        private readonly Dictionary<string, ManaWebGpuSceneMesh> _sceneMeshMap = new();
        private ManaWebGpuSharedGeometry? _sharedGeometry;
        // Copies of one mesh share its buffers (created with the first scene mesh: the device is ready by then).
        private ManaWebGpuSharedGeometry SharedGeometry => _sharedGeometry ??= new ManaWebGpuSharedGeometry(Gpu);
        private readonly Queue<DeferredSceneMeshDisposal> _deferredSceneMeshDisposals = new();
        private ulong _frameSerial;

        private readonly record struct DeferredSceneMeshDisposal(ulong DisposeAfterFrame, ManaWebGpuSceneMesh SceneMesh);

        public ManaWebGpuSceneMeshes(ManaWebGpuDevice gpu, ManaWebGpuMeshTextureCache textures, ManaWebGpuEnvironment environment)
            : base(gpu)
        {
            _textures = textures;
            _environment = environment;
        }

        public IReadOnlyList<ManaWebGpuSceneMesh> Meshes => _sceneMeshes;

        /// <summary>Start of a frame: advances the retirement clock and disposes what has aged out.</summary>
        public void BeginFrame()
        {
            _frameSerial++;
            DrainDeferred();
        }

        private ManaWebGpuSceneMesh Create(ManaRenderMeshInstance instance, ManaRenderScene scene, ManaWebGpuSceneBindings bindings)
        {
            try
            {
                return ManaWebGpuSceneMesh.Create(Gpu, _textures, bindings, _environment.EnsureMap(scene), instance, SharedGeometry);
            }
            catch (OutOfMemoryException)
            {
                // Says which mesh and how full the heap was: an iPhone threw this on the rally stage.
                var data = instance.MeshData;
                var gc = GC.GetGCMemoryInfo();
                Console.WriteLine($"[WebGPU] Out of memory uploading '{instance.Name}': {data.Positions.Length} vertices, {data.Indexes.Length} indexes, " +
                    $"albedo {data.AlbedoTexturePath}; heap {GC.GetTotalMemory(false) / 1048576} MB, committed {gc.TotalCommittedBytes / 1048576} MB, " +
                    $"available {gc.TotalAvailableMemoryBytes / 1048576} MB, resident meshes {_sceneMeshMap.Count}");
                throw;
            }
        }

        private const ulong SceneMeshDeferredDisposeFrameDelay = 6;

        // Ceilings on mesh creation per frame; what does not fit waits a frame, a replaced mesh drawing its old geometry
        // meanwhile, and at least one always uploads. Time: a small mesh costs well under a tenth of a millisecond, so
        // a count cap left scenes of many small meshes appearing a handful a frame.
        private const double MaxSceneMeshUploadMillisecondsPerFrame = 4.0;

        // Indexes, for the size-proportional cost of a burst of large terrain patches.
        private const ulong MaxSceneMeshIndexUploadsPerFrame = 4_000_000;

        // The same while filming, which waits for every mesh: still bounded, so the driver keeps up.
        private const double MaxSceneMeshUploadMillisecondsPerFrameFilming = 60.0;
        private const ulong MaxSceneMeshIndexUploadsPerFrameFilming = 24_000_000;

        // In-place rewrites at least this big wait for budget like new meshes do.
        private const ulong BudgetedInPlaceIndexes = 60_000;

        // Frames a departed mesh may keep drawing while its handover group's newcomers wait for upload budget.
        private const ulong MaxLingerFrames = 60;
        private readonly Dictionary<string, ulong> _lingeringSince = new(StringComparer.Ordinal);

        /// <summary>Retires every resident mesh: after the in-flight frames by default, now when <paramref name="immediate"/>.</summary>
        public void ReleaseAll(bool immediate = false)
        {
            foreach (var sceneMesh in _sceneMeshes)
            {
                if (immediate)
                {
                    sceneMesh.Dispose();
                }
                else
                {
                    Defer(sceneMesh);
                }
            }

            _sceneMeshes.Clear();
            _sceneMeshMap.Clear();

            if (immediate)
            {
                DrainDeferred(force: true);
            }
        }

        private void Defer(ManaWebGpuSceneMesh sceneMesh)
        {
            _deferredSceneMeshDisposals.Enqueue(new DeferredSceneMeshDisposal(
                _frameSerial + SceneMeshDeferredDisposeFrameDelay,
                sceneMesh));
        }

        /// <summary>Disposes retired meshes whose frames have finished; all of them when <paramref name="force"/>.</summary>
        public void DrainDeferred(bool force = false)
        {
            while (_deferredSceneMeshDisposals.Count > 0)
            {
                var next = _deferredSceneMeshDisposals.Peek();
                if (!force && next.DisposeAfterFrame > _frameSerial)
                {
                    break;
                }

                _deferredSceneMeshDisposals.Dequeue();
                next.SceneMesh.Dispose();
            }
        }

        /// <summary>Replaces the resident set with every renderable mesh of <paramref name="renderScene"/> at once.</summary>
        public void Upload(ManaRenderScene renderScene, ManaWebGpuSceneBindings bindings)
        {
            ReleaseAll();

            var renderableMeshes = GetRenderableMeshes(renderScene);
            for (var i = 0; i < renderableMeshes.Count; i++)
            {
                var instance = renderableMeshes[i];
                var sceneMesh = Create(instance, renderScene, bindings);
                _sceneMeshes.Add(sceneMesh);
                _sceneMeshMap[GetSceneMeshKey(instance, i)] = sceneMesh;

                ManaConsole.WriteDiagnostic($"WebGPU scene mesh uploaded: {instance.WorldTransform.Translation.ToString()}: {instance.MeshData.Positions.Length} vertices, {instance.MeshData.Indexes.Length} indexes from render packet '{instance.Name}'.");
            }

            if (renderableMeshes.Count > 4)
            {
                var instance = renderableMeshes[3];
                var meshData = instance.MeshData;
                ManaConsole.WriteDiagnostic($"WebGPU scene mesh uploaded: {instance.WorldTransform.Translation.ToString()}: {meshData.Positions.Length} vertices, {meshData.Indexes.Length} indexes from render packet '{instance.Name}'.");
            }                        

            var totalIndexes = _sceneMeshes.Sum(mesh => mesh.Mesh.IndexCount);
            ManaConsole.WriteDiagnostic($"WebGPU scene upload complete: meshes={_sceneMeshes.Count}, indexes={totalIndexes}.");
        }

        // Kept from frame to frame: a scene has thousands of meshes, and these are filled for every one of them.
        private readonly List<ManaWebGpuSceneMesh> _nextSceneMeshes = new();
        private readonly HashSet<string> _activeKeys = new(StringComparer.Ordinal);
        private readonly List<string> _staleKeys = new();

        /// <summary>Matches the resident set to this frame's renderables within the upload budget.</summary>
        public void Reconcile(IReadOnlyList<ManaRenderMeshInstance> renderableMeshes, ManaRenderScene scene, ManaWebGpuSceneBindings bindings)
        {
            var nextSceneMeshes = _nextSceneMeshes;
            nextSceneMeshes.Clear();
            var activeKeys = _activeKeys;
            activeKeys.Clear();
            var uploadedCount = 0;
            var removedCount = 0;
            var deferredCount = 0;
            // In-place rewrites (aircraft markers ten times a second, skinned characters every frame) count toward the
            // budget but are not news on their own, so they alone do not log a delta.
            var rewrittenCount = 0;
            ulong uploadedIndexes = 0;
            ulong removedIndexes = 0;
            List<string>? changedMeshSummaries = null;
            var uploadClock = System.Diagnostics.Stopwatch.StartNew();

            // First-time uploads take the budget first: they have nothing on screen yet, while a changed mesh keeps
            // drawing its old self. Groups with one still waiting keep their departed meshes drawn (see below).
            HashSet<string>? waitingNew = null;
            HashSet<string>? waitingGroups = null;
            for (var i = 0; i < renderableMeshes.Count; i++)
            {
                var instance = renderableMeshes[i];
                var key = GetSceneMeshKey(instance, i);
                if (_sceneMeshMap.ContainsKey(key))
                {
                    continue;
                }
                if (IsUploadBudgetSpent(uploadedCount, uploadedIndexes, uploadClock))
                {
                    deferredCount++;
                    (waitingNew ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
                    if (instance.HandoverGroup != null)
                    {
                        (waitingGroups ??= new HashSet<string>(StringComparer.Ordinal)).Add(instance.HandoverGroup);
                    }
                    continue;
                }
                ManaWebGpuSceneMesh fresh;
                using (ManaFrameProfiler.Measure("GPU: Mesh Buffer Upload"))
                {
                    fresh = Create(instance, scene, bindings);
                }
                _sceneMeshMap[key] = fresh;
                uploadedCount++;
                uploadedIndexes += fresh.Mesh.IndexCount;
            }

            for (var i = 0; i < renderableMeshes.Count; i++)
            {
                var instance = renderableMeshes[i];
                var key = GetSceneMeshKey(instance, i);
                activeKeys.Add(key);
                if (waitingNew != null && waitingNew.Contains(key))
                {
                    continue;
                }

                if (_sceneMeshMap.TryGetValue(key, out var existing))
                {
                    if (CanReuseSceneMesh(existing.Instance, instance))
                    {
                        existing.Instance = instance;
                        nextSceneMeshes.Add(existing);
                        continue;
                    }

                    // Same mesh with new vertices (skinned characters, every frame): rewrite geometry, keep the bindings.
                    // Under the same budget as new meshes: streamed terrain rewrites dozens of patches in place at once.
                    if (CanUpdateSceneMeshGeometryInPlace(existing.Instance, instance)
                        && SharedGeometry.CanRewrite(existing.Mesh, instance.MeshData))
                    {
                        // Small ones (a character's skin) always go, or animation would stutter a frame behind.
                        if ((ulong)instance.MeshData.Indexes.Length >= BudgetedInPlaceIndexes
                            && IsUploadBudgetSpent(uploadedCount, uploadedIndexes, uploadClock))
                        {
                            deferredCount++;
                            nextSceneMeshes.Add(existing);
                            continue;
                        }

                        bool updated;
                        using (ManaFrameProfiler.Measure("GPU: Mesh Buffer Upload"))
                        {
                            updated = existing.Mesh.TryUpdateGeometryInPlace(Queue, instance.MeshData);
                        }
                        if (updated)
                        {
                            SharedGeometry.Rewritten(existing.Mesh, instance.MeshData);
                            existing.Instance = instance;
                            existing.InvalidateDerivedGeometry();
                            nextSceneMeshes.Add(existing);
                            uploadedCount++;
                            rewrittenCount++;
                            uploadedIndexes += existing.Mesh.IndexCount;
                            continue;
                        }
                    }

                    // Over budget: keep drawing the old mesh; the swap retries next frame.
                    if (IsUploadBudgetSpent(uploadedCount, uploadedIndexes, uploadClock))
                    {
                        deferredCount++;
                        nextSceneMeshes.Add(existing);
                        continue;
                    }

                    removedCount++;
                    removedIndexes += existing.Mesh.IndexCount;
                    Defer(existing);
                    _sceneMeshMap.Remove(key);
                }
                else if (IsUploadBudgetSpent(uploadedCount, uploadedIndexes, uploadClock))
                {
                    // Nothing to fall back on for a first-time upload, so this mesh simply isn't drawn
                    // until a later frame has room for it.
                    deferredCount++;
                    continue;
                }

                // Measured apart from the reconcile: uploads are what spike.
                ManaWebGpuSceneMesh created;
                using (ManaFrameProfiler.Measure("GPU: Mesh Buffer Upload"))
                {
                    created = Create(instance, scene, bindings);
                }

                _sceneMeshMap[key] = created;
                nextSceneMeshes.Add(created);
                uploadedCount++;
                uploadedIndexes += created.Mesh.IndexCount;
                changedMeshSummaries ??= new List<string>();
                //changedMeshSummaries.Add(FormatSceneMeshDelta(instance, key, existing?.Mesh.IndexCount, created.Mesh.IndexCount));
            }

            _staleKeys.Clear();
            foreach (var key in _sceneMeshMap.Keys)
            {
                if (!activeKeys.Contains(key))
                {
                    _staleKeys.Add(key);
                }
            }
            foreach (var staleKey in _staleKeys)
            {
                // A patch split away keeps drawing until its replacements are up, so the swap leaves no hole; never for long.
                if (_sceneMeshMap.TryGetValue(staleKey, out var lingering) && lingering.Instance.HandoverGroup is { } group
                    && waitingGroups != null && waitingGroups.Contains(group))
                {
                    if (!_lingeringSince.TryGetValue(staleKey, out var since))
                    {
                        since = _frameSerial;
                        _lingeringSince[staleKey] = since;
                    }
                    if (_frameSerial - since < MaxLingerFrames)
                    {
                        nextSceneMeshes.Add(lingering);
                        continue;
                    }
                }
                _lingeringSince.Remove(staleKey);
                if (_sceneMeshMap.Remove(staleKey, out var staleMesh))
                {
                    removedCount++;
                    removedIndexes += staleMesh.Mesh.IndexCount;
                    Defer(staleMesh);
                    changedMeshSummaries ??= new List<string>();
                    //changedMeshSummaries.Add(FormatSceneMeshDelta(staleMesh.Instance, staleKey, staleMesh.Mesh.IndexCount, null));
                }
            }

            _sceneMeshes.Clear();
            _sceneMeshes.AddRange(nextSceneMeshes);
            // Not held on to: a mesh let go of here is let go of.
            nextSceneMeshes.Clear();

            if (deferredCount > 0)
            {
                ManaFilmWait.Hold("meshes on their way to the GPU");
            }

            if (uploadedCount > rewrittenCount || removedCount > 0 || deferredCount > 0)
            {
                var residentIndexes = _sceneMeshes.Sum(mesh => mesh.Mesh.IndexCount);
                ManaConsole.WriteDiagnostic(
                    $"WebGPU scene mesh delta: uploaded={uploadedCount} (indexes={uploadedIndexes}, {rewrittenCount} rewritten in place), " +
                    $"removed={removedCount} (indexes={removedIndexes}), deferred={deferredCount}, " +
                    $"residentMeshes={_sceneMeshes.Count}, residentIndexes={residentIndexes}, ms={uploadClock.Elapsed.TotalMilliseconds:0.00}.");

                if (changedMeshSummaries is { Count: > 0 })
                {
                    ManaConsole.WriteDiagnostic($"WebGPU changed meshes: {string.Join("; ", changedMeshSummaries)}.");
                }
            }
        }

        // Either ceiling closes the budget. Never true with nothing uploaded yet, so a mesh bigger than the
        // whole per-frame allowance still gets created rather than being deferred forever.
        private static bool IsUploadBudgetSpent(int uploadedCount, ulong uploadedIndexes, System.Diagnostics.Stopwatch uploadClock)
        {
            if (uploadedCount == 0)
            {
                return false;
            }

            var milliseconds = MaxSceneMeshUploadMillisecondsPerFrame;
            var indexes = MaxSceneMeshIndexUploadsPerFrame;
            if (ManaFilmWait.Active)
            {
                milliseconds = MaxSceneMeshUploadMillisecondsPerFrameFilming;
                indexes = MaxSceneMeshIndexUploadsPerFrameFilming;
            }
            return uploadClock.Elapsed.TotalMilliseconds >= milliseconds || uploadedIndexes >= indexes;
        }

        private static string FormatSceneMeshDelta(ManaRenderMeshInstance instance, string key, uint? oldIndexes, uint? newIndexes)
        {
            var builder = new StringBuilder();
            builder.Append('\'');
            builder.Append(string.IsNullOrWhiteSpace(instance.Name) ? "<unnamed>" : instance.Name);
            builder.Append("' key=");
            builder.Append(key);

            if (oldIndexes.HasValue)
            {
                builder.Append(" oldIndexes=");
                builder.Append(oldIndexes.Value);
            }

            if (newIndexes.HasValue)
            {
                builder.Append(" newIndexes=");
                builder.Append(newIndexes.Value);
            }

            return builder.ToString();
        }

        /// <summary>Whether two meshes wear the same maps; textures are baked into the bind group, so any change rebuilds.</summary>
        private static bool SameMaterialMaps(ManaMeshCpuData current, ManaMeshCpuData incoming)
        {
            return string.Equals(current.AlbedoTexturePath, incoming.AlbedoTexturePath, StringComparison.Ordinal)
                && ReferenceEquals(current.AlbedoDynamicTexture, incoming.AlbedoDynamicTexture)
                && string.Equals(current.NormalTexturePath, incoming.NormalTexturePath, StringComparison.Ordinal)
                && string.Equals(current.EmissionTexturePath, incoming.EmissionTexturePath, StringComparison.Ordinal)
                && string.Equals(current.MetallicTexturePath, incoming.MetallicTexturePath, StringComparison.Ordinal)
                && string.Equals(current.RoughnessTexturePath, incoming.RoughnessTexturePath, StringComparison.Ordinal)
                && string.Equals(current.OcclusionTexturePath, incoming.OcclusionTexturePath, StringComparison.Ordinal)
                && string.Equals(current.OpacityTexturePath, incoming.OpacityTexturePath, StringComparison.Ordinal)
                && current.NearestFiltering == incoming.NearestFiltering;
        }

        private static bool CanReuseSceneMesh(ManaRenderMeshInstance current, ManaRenderMeshInstance incoming)
        {
            if (!string.Equals(current.Name, incoming.Name, StringComparison.Ordinal) ||
                !string.Equals(current.MeshKey, incoming.MeshKey, StringComparison.Ordinal) ||
                current.MeshData.Indexes.Length != incoming.MeshData.Indexes.Length ||
                current.MeshData.Positions.Length != incoming.MeshData.Positions.Length ||
                !SameMaterialMaps(current.MeshData, incoming.MeshData))
            {
                return false;
            }

            if (current.MeshVersion != 0 || incoming.MeshVersion != 0)
            {
                return current.MeshVersion == incoming.MeshVersion;
            }

            return ReferenceEquals(current.MeshData, incoming.MeshData);
        }

        // Same bindings, new vertex bytes. Requires the same MeshKey: another mesh would need other textures.
        private static bool CanUpdateSceneMeshGeometryInPlace(ManaRenderMeshInstance current, ManaRenderMeshInstance incoming)
        {
            return string.Equals(current.MeshKey, incoming.MeshKey, StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(current.MeshKey) &&
                string.Equals(current.Name, incoming.Name, StringComparison.Ordinal) &&
                SameMaterialMaps(current.MeshData, incoming.MeshData) &&
                current.MeshData.Positions.Length == incoming.MeshData.Positions.Length &&
                current.MeshData.Indexes.Length == incoming.MeshData.Indexes.Length;
        }

        /// <summary>Moves a resident mesh (by its instance key) without a reconcile: VR's hands, posed at eye time.</summary>
        public void Repose(string instanceKey, System.Numerics.Matrix4x4 world)
        {
            if (_sceneMeshMap.TryGetValue(instanceKey, out var mesh))
            {
                mesh.Instance = mesh.Instance with { WorldTransform = world };
            }
        }

        private static string GetSceneMeshKey(ManaRenderMeshInstance instance, int index)
        {
            if (!string.IsNullOrWhiteSpace(instance.InstanceKey))
            {
                return instance.InstanceKey;
            }

            if (!string.IsNullOrWhiteSpace(instance.MeshKey))
            {
                return $"{instance.MeshKey}:{index}";
            }

            return $"{instance.Name}:{index}";
        }

        private readonly ManaStaticMeshBatcher _batcher = new();

        public List<ManaRenderMeshInstance> GetRenderableMeshes(ManaRenderScene renderScene)
        {
            return _batcher.Build(renderScene.Meshes);
        }

        public override void Dispose()
        {
            _batcher.Clear();
            ReleaseAll(immediate: true);
        }
    }
}
