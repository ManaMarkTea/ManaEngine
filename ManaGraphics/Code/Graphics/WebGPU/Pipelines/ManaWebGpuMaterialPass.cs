using System.Numerics;
using ManaCore.Graphics;
using ManaGraphics.Code.Diagnostics;
using ManaGraphics.Code.Graphics.Bindings;
using ManaGraphics.Code.Graphics.Resources;

namespace ManaGraphics.Code.Graphics.Pipelines
{
    /// <summary>
    /// Draws every mesh with its material: opaque, then transparent back to front, then always-on-top handles against
    /// their own depth. One pipeline per shader and state combination, built on first use.
    /// </summary>
    internal sealed unsafe class ManaWebGpuMaterialPass : ManaWebGpuRenderPass
    {
        private readonly ManaWebGpuSceneBindings _bindings;
        private readonly TextureFormat _colorFormat;
        // Keyed by shader and state flags: a string key was built (and thrown away) for every mesh every frame.
        private readonly Dictionary<(string Shader, int Flags), nint> _pipelines = new();
        private readonly List<(nint Pipeline, ulong Batch, float Distance, ManaWebGpuSceneMesh Mesh)> _opaque = new();
        // Runs of _opaque to draw: one mesh alone (Offset Alone), or many alike as one instanced draw.
        private readonly List<(int Start, int Count, uint Offset, bool Solid)> _runs = new();
        private readonly ManaWebGpuObjectUniform[] _records = new ManaWebGpuObjectUniform[ManaWebGpuSceneBindings.InstancesPerDraw];
        private readonly ManaWebGpuInstanceBuffer _instances;
        private readonly List<(float Distance, ManaMeshCluster Cluster, float Fade)> _clusters = new();
        private readonly List<(ManaWebGpuSceneMesh Mesh, ManaMeshCluster Cluster, float Fade)> _fading = new();
        // Solid copies that stand in the way of what the camera follows, drawn with the build that can drop pixels.
        private readonly List<ManaWebGpuObjectUniform> _clearing = new();
        private RenderPipeline* _boundPipeline;
        private bool _customGroupBound;
        private long _frameNumber;
        private ManaCameraData _camera;
        private const uint Alone = uint.MaxValue;
        private readonly Dictionary<string, nint> _shaderModules = new();
        // The pass being drawn's samples a pixel: the scene pass's under MSAA, 1 for the always-on-top pass.
        private uint _sampleCount = 1;

        public ManaWebGpuMaterialPass(ManaWebGpuDevice gpu, ManaWebGpuSceneBindings bindings, TextureFormat colorFormat, ManaWebGpuSkyPass? sky = null)
            : base(gpu)
        {
            _sky = sky;
            _bindings = bindings;
            _colorFormat = colorFormat;
            _instances = new ManaWebGpuInstanceBuffer(gpu, sizeof(ManaWebGpuObjectUniform) * ManaWebGpuSceneBindings.InstancesPerDraw, "material");
            try
            {
                // The default material, compiled up front rather than on the first frame that draws a mesh.
                GetOrCreatePipeline("ManaPbrShader", solid: true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private readonly ManaWebGpuSkyPass? _sky;

        public override string ProfileName => "GPU: Material Pass";
        public override int PipelineCount => _pipelines.Count;
        public override int ShaderModuleCount => _shaderModules.Count;

        public override void DrawScene(ManaWebGpuFrame frame, RenderPassEncoder* pass)
        {
            _sampleCount = frame.SampleCount;
            _frameNumber = frame.Number;
            _camera = frame.Scene.Camera;
            _boundPipeline = null;

            // Opaque meshes grouped by pipeline (fewer state changes), then by what they look like -- meshes with the same
            // geometry and textures go out as one instanced draw -- and nearest first within each, so the depth test turns
            // away hidden pixels before their lighting runs rather than after.
            var eye = frame.Scene.Camera.Position;
            _opaque.Clear();
            foreach (var sceneMesh in frame.VisibleMeshes)
            {
                if (!sceneMesh.Instance.IsTransparent && !sceneMesh.Instance.AlwaysOnTop)
                {
                    _opaque.Add(((nint)PipelineFor(sceneMesh.Instance), BatchKey(sceneMesh),
                        Vector3.DistanceSquared(sceneMesh.Instance.WorldTransform.Translation, eye), sceneMesh));
                }
            }
            _opaque.Sort(static (a, b) =>
            {
                var byPipeline = a.Pipeline.CompareTo(b.Pipeline);
                if (byPipeline != 0)
                {
                    return byPipeline;
                }
                var byBatch = a.Batch.CompareTo(b.Batch);
                if (byBatch != 0)
                {
                    return byBatch;
                }
                return a.Distance.CompareTo(b.Distance);
            });

            // Gathered first and uploaded once, then drawn: the instance buffer may be remade larger while gathering,
            // and every draw has to bind the one that holds the data.
            _instances.Begin();
            _runs.Clear();
            var index = 0;
            while (index < _opaque.Count)
            {
                var (pipeline, batch, _, _) = _opaque[index];
                var end = index + 1;
                if (batch != 0)
                {
                    while (end < _opaque.Count && _opaque[end].Pipeline == pipeline && _opaque[end].Batch == batch)
                    {
                        end++;
                    }
                }

                if (end - index == 1 && _opaque[index].Mesh.Instance.Copies == null)
                {
                    _runs.Add((index, 1, Alone, true));
                    index = end;
                    continue;
                }

                // The batch's meshes are all solid or all not (their pipelines differ), but some of a mesh's copies can be fading.
                var solid = IsSolid(_opaque[index].Mesh.Instance);
                var count = 0;
                _fading.Clear();
                _clearing.Clear();
                for (var i = index; i < end; i++)
                {
                    var mesh = _opaque[i].Mesh;
                    if (mesh.Instance.Copies is { } copies)
                    {
                        GatherCopies(index, mesh, copies, solid, ref count);
                        continue;
                    }
                    AddRecord(index, mesh.ObjectUniform(_frameNumber, _camera), solid, ref count);
                }
                Flush(index, solid, ref count);
                foreach (var (mesh, cluster, fade) in _fading)
                {
                    AddCluster(index, mesh, cluster, fade, false, ref count);
                }
                foreach (var record in _clearing)
                {
                    AddRecord(index, record, false, ref count);
                }
                Flush(index, false, ref count);
                index = end;
            }
            _instances.Upload();

            foreach (var (start, count, offset, solid) in _runs)
            {
                if (offset == Alone)
                {
                    DrawMesh(pass, _opaque[start].Mesh);
                }
                else
                {
                    DrawInstanced(pass, _opaque[start].Mesh, (uint)count, offset, solid);
                }
            }

            // Behind what is opaque (only uncovered pixels pass its depth test), under what is not: water and glass
            // write no depth, so they must blend over a sky that is already there.
            if (_sky != null)
            {
                _sky.DrawSky(frame, pass);
                // Back on a material layout before the next draw: after the sky's pipeline (its own group 0), wgpu-native
                // checked a later water draw's group 2 against a stale binding ("bound with size 16 where the shader
                // expects 304") and threw away the whole pass.
                var pbr = GetOrCreatePipeline("ManaPbrShader");
                Api.RenderPassEncoderSetPipeline(pass, pbr);
                Api.RenderPassEncoderSetBindGroup(pass, 0, _bindings.FrameGroup, 0, null);
                _boundPipeline = pbr;
                _customGroupBound = false;
            }
            if (frame.VisibleMeshes.Count == 0)
            {
                return;
            }

            var cameraPosition = frame.Scene.Camera.Position;
            foreach (var sceneMesh in frame.VisibleMeshes
                .Where(mesh => mesh.Instance.IsTransparent && !mesh.Instance.AlwaysOnTop)
                .OrderByDescending(mesh => Vector3.DistanceSquared(mesh.Instance.WorldTransform.Translation, cameraPosition)))
            {
                DrawMesh(pass, sceneMesh);
            }
        }

        // Handles keep the scene's colour but depth-test against one another, not the scene.
        public override void AfterScene(ManaWebGpuFrame frame)
        {
            // Always-on-top meshes draw in a pass of their own over the resolved, single-sampled picture.
            _sampleCount = 1;
            if (frame.SceneSuspended || frame.HandleDepth == null || !frame.Meshes.Any(mesh => mesh.Instance.AlwaysOnTop))
            {
                return;
            }

            var colorAttachment = new RenderPassColorAttachment
            {
                View = frame.SceneTarget,
                LoadOp = LoadOp.Load,
                StoreOp = StoreOp.Store
            };
            var depthAttachment = new RenderPassDepthStencilAttachment
            {
                View = frame.HandleDepth,
                DepthLoadOp = LoadOp.Clear,
                DepthStoreOp = StoreOp.Store,
                DepthClearValue = 1.0f,
                DepthReadOnly = false,
                StencilLoadOp = LoadOp.Undefined,
                StencilStoreOp = StoreOp.Undefined,
                StencilClearValue = 0,
                StencilReadOnly = true
            };
            var descriptor = new RenderPassDescriptor
            {
                ColorAttachmentCount = 1,
                ColorAttachments = &colorAttachment,
                DepthStencilAttachment = &depthAttachment
            };

            Gpu.PassTimer.Time("Handles", &descriptor);
            var pass = Api.CommandEncoderBeginRenderPass(frame.Encoder, &descriptor);
            _boundPipeline = null;
            try
            {
                foreach (var sceneMesh in frame.Meshes)
                {
                    if (sceneMesh.Instance.AlwaysOnTop)
                    {
                        DrawMesh(pass, sceneMesh);
                    }
                }
                Api.RenderPassEncoderEnd(pass);
            }
            finally
            {
                Api.RenderPassEncoderRelease(pass);
            }
        }

        private void DrawMesh(RenderPassEncoder* pass, ManaWebGpuSceneMesh sceneMesh)
        {
            // Only reaches the GPU when the mesh's transform or material changed since last frame.
            sceneMesh.PrepareObjectUniform(_frameNumber, _camera);

            var layout = ManaWebGpuCustomUniforms.Layout(sceneMesh.Instance.ShaderName);
            var oldSize = sceneMesh.CustomUniformLayout.BufferSize;
            if (sceneMesh.EnsureCustomUniformLayout(layout, _bindings.CustomUniformGroupLayout))
            {
                ManaConsole.WriteDiagnostic($"[WebGPU] '{sceneMesh.Instance.Name}' ({sceneMesh.Instance.ShaderName}): material uniforms rebuilt, {oldSize} -> {layout.BufferSize} bytes.");
            }

            // Only a shader with custom uniforms reads its own group 2; any other just needs one bound for its layout.
            var ownCustomGroup = sceneMesh.HasCustomUniforms;
            if (sceneMesh.CustomUniformBuffer != null && ownCustomGroup)
            {
                ManaWebGpuCustomUniforms.Fill(sceneMesh.Instance, sceneMesh.CustomUniformLayout, sceneMesh.CustomUniformData);
                sceneMesh.TryUpdateCustomUniform(sceneMesh.CustomUniformData);
            }

            Bind(pass, PipelineFor(sceneMesh.Instance));

            if (sceneMesh.ObjectBindGroup != null)
            {
                Api.RenderPassEncoderSetBindGroup(pass, 1, sceneMesh.ObjectBindGroup, 0, null);
            }

            if (sceneMesh.CustomBindGroup != null && (ownCustomGroup || !_customGroupBound))
            {
                Api.RenderPassEncoderSetBindGroup(pass, 2, sceneMesh.CustomBindGroup, 0, null);
                _customGroupBound = true;
            }
            sceneMesh.Mesh.Draw(pass);
        }

        // One more copy for the draw being gathered, which goes out when it is full.
        private void AddRecord(int first, in ManaWebGpuObjectUniform record, bool solid, ref int count)
        {
            _records[count++] = record;
            if (count == _records.Length)
            {
                Flush(first, solid, ref count);
            }
        }

        private void Flush(int first, bool solid, ref int count)
        {
            if (count > 0)
            {
                _runs.Add((first, count, _instances.Append<ManaWebGpuObjectUniform>(_records.AsSpan(0, count)), solid));
                count = 0;
            }
        }

        // The clusters in view, nearest first; each copy is the mesh's own record moved to where the copy stands.
        private void GatherCopies(int first, ManaWebGpuSceneMesh mesh, ManaMeshCopies copies, bool solid, ref int count)
        {
            var view = _camera.View;
            view.Translation = Vector3.Zero;
            var viewProjection = view * _camera.Projection;
            var eye = _camera.Position;
            _clusters.Clear();
            foreach (var (cluster, fade) in copies.Clusters)
            {
                var centre = (cluster.Bounds.Min + cluster.Bounds.Max) * 0.5f - eye;
                if (ManaFrustumTest.SphereMeets(viewProjection, centre, (cluster.Bounds.Max - cluster.Bounds.Min).Length() * 0.5f))
                {
                    _clusters.Add((centre.LengthSquared(), cluster, fade));
                }
            }
            _clusters.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
            foreach (var (_, cluster, fade) in _clusters)
            {
                if (solid && fade < 1.0f)
                {
                    _fading.Add((mesh, cluster, fade));
                    continue;
                }
                AddCluster(first, mesh, cluster, fade, solid, ref count);
            }
        }

        private void AddCluster(int first, ManaWebGpuSceneMesh mesh, ManaMeshCluster cluster, float fade, bool solid, ref int count)
        {
            var record = mesh.ObjectUniform(_frameNumber, _camera);
            var hidden = 1.0f - Math.Clamp(fade, 0.0f, 1.0f);
            record.Parallax.Z = hidden;
            var above = mesh.Instance.ClearsViewAbove;
            Vector4[]? stands = null;
            // One already fading with distance is too far off to be in the way.
            if (above > 0.0f && hidden <= 0.0f && ManaViewClearing.Reaches(_camera, cluster.Bounds))
            {
                stands = cluster.Stands;
            }
            for (var i = 0; i < cluster.Places.Length; i++)
            {
                record.Model = cluster.Places[i];
                record.NormalMatrix = cluster.NormalPlaces[i];
                if (_camera.PrecisePosition is { } precise)
                {
                    record.RelativeModelOrigin = new Vector4((new ManaPosition(record.Model.Translation) - precise).ToVector3(), 1.0f);
                }
                if (stands != null)
                {
                    record.Parallax.Z = ManaViewClearing.Share(_camera, stands[i]);
                    record.FadeFrom = new Vector4(stands[i].Y + above, 1.0f, record.FadeFrom.Z, 0.0f);
                    if (solid && record.Parallax.Z > 0.0f)
                    {
                        _clearing.Add(record);
                        continue;
                    }
                }
                AddRecord(first, record, solid, ref count);
            }
        }

        // Group 0 is bound after every pipeline change, not once per pass: switching to a pipeline whose layout is
        // incompatible with the bound one (the skybox's group 0 is {uniform, sampler, cube}) unsets it.
        private void Bind(RenderPassEncoder* pass, RenderPipeline* pipeline)
        {
            if (pipeline == _boundPipeline)
            {
                return;
            }
            Api.RenderPassEncoderSetPipeline(pass, pipeline);
            Api.RenderPassEncoderSetBindGroup(pass, 0, _bindings.FrameGroup, 0, null);
            _boundPipeline = pipeline;
            _customGroupBound = false;
        }

        // Many meshes alike in one draw: the first one's geometry and textures, each one's own object uniform.
        private void DrawInstanced(RenderPassEncoder* pass, ManaWebGpuSceneMesh first, uint count, uint offset, bool solid)
        {
            Bind(pass, InstancedPipelineFor(first.Instance, solid));
            var group = first.InstancedBindGroup(_bindings.InstancedObjectLayout, _instances.Buffer, _instances.Generation);
            Api.RenderPassEncoderSetBindGroup(pass, 1, group, 1, &offset);
            first.Mesh.DrawInstanced(pass, count);
        }

        /// <summary>
        /// What a mesh can be batched by -- its geometry and its textures -- or 0 when it cannot: only the PBR shader has
        /// an instanced build, and a shader with custom uniforms has per-mesh data the instance array does not carry.
        /// </summary>
        private static ulong BatchKey(ManaWebGpuSceneMesh mesh)
        {
            var shader = mesh.Instance.ShaderName;
            if ((shader != null && shader != "ManaPbrShader") || mesh.HasCustomUniforms || mesh.ObjectEntries.Length == 0
                || mesh.Instance.TerrainLayers)
            {
                return 0;
            }
            var key = (mesh.Instance.MeshData.GeometryHash * 1099511628211UL) ^ mesh.TextureKey;
            if (key == 0)
            {
                key = 1;
            }
            return key;
        }

        private RenderPipeline* InstancedPipelineFor(ManaRenderMeshInstance instance, bool solid) =>
            GetOrCreatePipeline(
                instance.ShaderName,
                cullBackFaces: instance.OpacityMode is ManaOpacityMode.Blend or ManaOpacityMode.Additive,
                instanced: true,
                solid: solid);

        // Drops none of its pixels, so it draws with the build that has no discard: a tiled GPU (Apple's, a phone's) then
        // finds what is in front before it lights anything, however the meshes are ordered.
        private static bool IsSolid(ManaRenderMeshInstance instance) =>
            ManaWebGpuCustomUniformSchemaCache.IsPbr(instance.ShaderName) && !instance.IsTransparent && !instance.AlwaysOnTop
            && instance.OpacityMode == ManaOpacityMode.Opaque && instance.Fade >= 1.0f && instance.BuiltTo == null;

        private RenderPipeline* PipelineFor(ManaRenderMeshInstance instance) =>
            GetOrCreatePipeline(
                instance.ShaderName,
                instance.IsTransparent,
                instance.DisableDepthWrite,
                // Only blended materials cull; water, liquid and lightning want both faces.
                cullBackFaces: instance.OpacityMode is ManaOpacityMode.Blend or ManaOpacityMode.Additive,
                alwaysOnTop: instance.AlwaysOnTop,
                additiveBlend: instance.OpacityMode == ManaOpacityMode.Additive,
                terrain: instance.TerrainLayers,
                solid: IsSolid(instance));

        private RenderPipeline* GetOrCreatePipeline(
            string? shaderName, bool isTransparent = false, bool disableDepthWrite = false, bool cullBackFaces = false,
            bool alwaysOnTop = false, bool additiveBlend = false, bool instanced = false, bool terrain = false, bool solid = false)
        {
            shaderName ??= "ManaPbrShader";

            var flags = 0;
            if (isTransparent) { flags |= 1; }
            if (disableDepthWrite) { flags |= 2; }
            if (cullBackFaces) { flags |= 4; }
            if (alwaysOnTop) { flags |= 8; }
            if (additiveBlend) { flags |= 16; }
            if (instanced) { flags |= 32; }
            if (terrain) { flags |= 64; }
            if (_sampleCount > 1) { flags |= 128; }
            if (solid) { flags |= 256; }
            var pipelineKey = (shaderName, flags);
            if (_pipelines.TryGetValue(pipelineKey, out var cachedPipeline))
            {
                return (RenderPipeline*)cachedPipeline;
            }

            // Shared with the inspector's schema cache, so the shader drawn and the one parsed for its custom
            // uniforms never drift apart.
            var shaderFile = ManaWebGpuCustomUniformSchemaCache.ResolveShaderFileNameOrDefault(shaderName);
            // The instanced build is the same file with MANA_INSTANCED defined: a module of its own.
            var moduleKey = shaderName;
            string[] defines = [];
            if (instanced)
            {
                moduleKey = shaderName + "#instanced";
                defines = ["MANA_INSTANCED"];
            }
            // A textured terrain's build reads its layer atlas (pbr_irradiance.wgsl), never instanced.
            if (terrain)
            {
                moduleKey = shaderName + "#terrain";
                defines = ["MANA_TERRAIN"];
            }
            if (shaderName == ManaWebGpuCustomUniformSchemaCache.PaintedEarthShader)
            {
                defines = [.. defines, "MANA_PAINTED"];
            }
            if (solid)
            {
                moduleKey += "#solid";
                defines = [.. defines, "MANA_SOLID"];
            }
            if (!_shaderModules.TryGetValue(moduleKey, out var shaderModule))
            {
                try
                {
                    shaderModule = (nint)Gpu.CreateShaderModule(shaderFile, defines);
                }
                catch (Exception ex)
                {
                    ManaConsole.WriteDiagnostic($"Failed to load WGSL shader '{shaderFile}', falling back to default colored_mesh.wgsl. Error: {ex.Message}");
                    shaderFile = "colored_mesh.wgsl";
                    shaderModule = (nint)Gpu.CreateShaderModule(shaderFile);
                }

                _shaderModules[moduleKey] = shaderModule;
            }

            // Every material pipeline has group 2 (custom uniforms) available, whether or not its shader declares it;
            // an instanced one has its object group as an array instead, and no group 2.
            var layout = _bindings.MaterialLayout;
            if (instanced)
            {
                layout = _bindings.InstancedMaterialLayout;
            }
            var pipeline = ManaWebGpuMeshPipeline.Create(
                Gpu, (ShaderModule*)shaderModule, _colorFormat, layout, shaderName, isTransparent,
                alwaysOnTop ? false : disableDepthWrite,
                depthCompare: CompareFunction.Less,
                cullBackFaces: cullBackFaces,
                additiveBlend: additiveBlend,
                sampleCount: _sampleCount);
            _pipelines[pipelineKey] = (nint)pipeline;

            ManaConsole.WriteDiagnostic($"WebGPU render pipeline for '{shaderName}' created successfully using '{shaderFile}'.");
            return pipeline;
        }

        public override void Dispose()
        {
            _instances.Dispose();
            foreach (var pipeline in _pipelines.Values)
            {
                Api.RenderPipelineRelease((RenderPipeline*)pipeline);
            }
            _pipelines.Clear();

            foreach (var shaderModule in _shaderModules.Values)
            {
                Api.ShaderModuleRelease((ShaderModule*)shaderModule);
            }
            _shaderModules.Clear();
        }
    }
}
