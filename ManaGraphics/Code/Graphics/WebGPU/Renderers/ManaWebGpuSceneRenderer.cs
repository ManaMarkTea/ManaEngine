using System.Diagnostics;
using ManaCore.Diagnostics;
using ManaCore.Graphics;
using ManaGraphics.Code.Graphics.Pipelines;
using ManaGraphics.Code.Graphics.Pipelines.Overlays;
using ManaGraphics.Code.Graphics.Resources;
using Silk.NET.Maths;
using ManaGraphics.Code.Graphics.Bindings;

namespace ManaGraphics.Code.Graphics.Renderers
{
    /// <summary>
    /// Draws the scene: owns the shadow map, the shared scene bindings, HDR post-processing and the registered passes, and
    /// encodes the scene half of a frame -- passes' preparation, the scene pass, what runs after it, and HDR post. The
    /// context then tone-maps into the surface (<see cref="DrawToneMap"/>) and draws the UI over it.
    /// </summary>
    internal sealed unsafe class ManaWebGpuSceneRenderer : ManaWebGpuDeviceObject
    {
        private readonly ManaWebGpuEnvironment _environment;
        private readonly ManaWebGpuSceneMeshes _meshes;
        private readonly ManaWebGpuShadowMap _shadowMap;
        private readonly ManaWebGpuPointShadowMap? _pointShadowMap;
        // Made the first time MSAA is chosen; the anti-aliasing last drawn picks the tone map's FXAA.
        private ManaWebGpuMsaaTargets? _msaa;
        private ManaWebGpuSmaa? _smaa;
        private ManaAntiAliasing _antiAliasing = ManaAntiAliasing.Smaa;
        // Made the first time a RetroFilter script asks for it; while one does, it stands in for the tone map and anti-aliasing.
        private ManaWebGpuRetroFilter? _retro;
        private bool _retroActive;
        private ManaWebGpuLightClusters? _lights;
        private Vector2D<int> _size;
        // The main picture's HDR target, or an extra view's while EncodeView draws it.
        private ManaWebGpuHdrPostProcessor _hdr;
        private bool _drawingView;
        private bool _viewSkyOff;
        // An extra view's meshes: only those within its far clip, so a close-up skips the rest of the level.
        private readonly List<ManaWebGpuSceneMesh> _viewMeshes = new();
        private readonly List<ManaWebGpuSceneMesh> _visibleMeshes = new();
        private readonly ManaWebGpuParticlePass _particles;
        // In frame order; each owns its pipelines (see ManaWebGpuRenderPass).
        private readonly List<ManaWebGpuRenderPass> _passes = new();
        private readonly ManaWebGpuFrame _frame = new();
        private ManaWebGpuSceneBindings? _bindings;

        private readonly ManaWebGpuProbeVolumePass _probes = null!;
        private readonly ManaWebGpuAmbientOcclusionPass _ambientOcclusion = null!;
        private readonly ManaWebGpuPostEffectMaskPass _postEffectMasks = null!;

        public ManaWebGpuSceneRenderer(
            ManaWebGpuDevice gpu, ManaWebGpuEnvironment environment, ManaWebGpuSceneMeshes meshes, Vector2D<int> size,
            Func<bool> sceneCaptureEnabled)
            : base(gpu)
        {
            _environment = environment;
            _meshes = meshes;
            ManaWebGpuShadowMap? shadowMap = null;
            ManaWebGpuPointShadowMap? pointShadowMap = null;
            ManaWebGpuHdrPostProcessor? hdr = null;
            try
            {
                // The frame group binds the shadow map, so the map comes first.
                shadowMap = new ManaWebGpuShadowMap(gpu);
                if (gpu.SupportsPointShadows)
                {
                    pointShadowMap = new ManaWebGpuPointShadowMap(gpu);
                }
                _lights = new ManaWebGpuLightClusters(gpu);
                _bindings = new ManaWebGpuSceneBindings(gpu, shadowMap.ArrayView, shadowMap.Sampler, _lights, pointShadowMap);
                _size = size;
                hdr = new ManaWebGpuHdrPostProcessor(gpu, gpu.SurfaceFormat,
                    ManaWebGpuDevice.ResolveAssetPath(ManaWebGpuDevice.ShaderPath("hdr_tonemap.wgsl")));
                hdr.Resize(size);
                var sceneColor = hdr.SceneFormat;

                // Before the shadows, as before anything samples the reflection cubes.
                AddPass(new ManaWebGpuEnvironmentCapturePass(gpu, environment, sceneCaptureEnabled));
                // After the capture, whose sky the probes see; before anything shades with them.
                _probes = AddPass(new ManaWebGpuProbeVolumePass(gpu, _bindings));
                AddPass(new ManaWebGpuShadowPass(gpu, _bindings, shadowMap));
                if (pointShadowMap != null)
                {
                    AddPass(new ManaWebGpuPointShadowPass(gpu, _bindings, pointShadowMap));
                }
                // Before the scene pass, whose PBR shader reads the occlusion back.
                _ambientOcclusion = AddPass(new ManaWebGpuAmbientOcclusionPass(gpu, _bindings));
                // The material pass draws the sky between its opaque and transparent meshes, where the depth test skips every
                // pixel already covered: the full atmosphere is costly per pixel, and a board seen from above hides nearly all of it.
                var sky = AddPass(new ManaWebGpuSkyPass(gpu));
                AddPass(new ManaWebGpuMaterialPass(gpu, _bindings, sceneColor, sky));
                _particles = AddPass(new ManaWebGpuParticlePass(gpu, sceneColor));
                AddPass(new ManaWebGpuWireframeOverlay(gpu, _bindings, sceneColor));
                AddPass(new ManaWebGpuSelectionWireframeOverlay(gpu, _bindings, sceneColor));
                AddPass(new ManaWebGpuNormalLinesOverlay(gpu, _bindings, sceneColor));
                AddPass(new ManaWebGpuOutlinePass(gpu, _bindings));
                _postEffectMasks = AddPass(new ManaWebGpuPostEffectMaskPass(gpu, _bindings));
            }
            catch
            {
                _shadowMap = shadowMap!;
                _pointShadowMap = pointShadowMap;
                _hdr = hdr!;
                Dispose();
                throw;
            }
            _shadowMap = shadowMap;
            _pointShadowMap = pointShadowMap;
            _hdr = hdr;
        }

        /// <summary>Whether the scene pipelines run on <paramref name="requestedBackend"/>: Vulkan (Windows' default), Metal,
        /// and Direct3D 12 when asked for -- wgpu 29's D3D12 draws everything (0.19's crashed on our compute shaders).
        /// Direct3D 11 is gone from wgpu.</summary>
        public static bool SupportsBackend(string? requestedBackend)
        {
            return !System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)
                || string.IsNullOrWhiteSpace(requestedBackend)
                || requestedBackend.Trim().ToLowerInvariant() is "vulkan" or "vk" or "dx12" or "d3d12";
        }

        /// <summary>MANA_WEBGPU_DEMO_MESH=1: build the scene pipelines over a demo mesh when the app supplies no scene.</summary>
        public static bool DemoRequested
        {
            get
            {
                var value = Environment.GetEnvironmentVariable("MANA_WEBGPU_DEMO_MESH") ??
                    Environment.GetEnvironmentVariable("MANA_WEBGPU_UNSAFE_DEMO_MESH");
                return value == "1" ||
                    value?.Equals("true", StringComparison.OrdinalIgnoreCase) == true ||
                    value?.Equals("yes", StringComparison.OrdinalIgnoreCase) == true;
            }
        }

        public ManaWebGpuSceneBindings Bindings => _bindings!;

        /// <summary>The size the scene draws at: the window's, or a VR eye's.</summary>
        public Vector2D<int> Size => _size;

        /// <summary>The last scene drawn is held in the HDR target, which a later tone map can draw again (the VR mirror).</summary>
        public bool HoldsScene => _hdr.SceneTextureView != null;
        public TextureFormat SceneColorFormat => _hdr.SceneFormat;
        public long ParticlesDrawn => _particles.Drawn;
        public long ParticlesRequested => _particles.Requested;
        public int PipelineCount => _passes.Sum(pass => pass.PipelineCount);
        public int ShaderModuleCount => _passes.Sum(pass => pass.ShaderModuleCount);

        /// <summary>CPU time spent encoding the scene pass and what follows it, last frame.</summary>
        public double LastDrawMs { get; private set; }

        private T AddPass<T>(T pass) where T : ManaWebGpuRenderPass
        {
            _passes.Add(pass);
            return pass;
        }

        public void Resize(Vector2D<int> size)
        {
            _size = size;
            _hdr.Resize(size);
        }

        /// <summary>Fits the shadow cascades to the camera and writes the frame uniform every pass binds.</summary>
        public void UpdateFrame(ManaRenderScene scene, float seconds)
        {
            if (!_drawingView)
            {
                using (ManaFrameProfiler.Measure("Shadow: Fit Cascades"))
                {
                    _shadowMap.UpdateCascades(scene);
                }
            }
            // The scene draws at the framebuffer's size, so that is what a pixel's cell is worked out against.
            using (ManaFrameProfiler.Measure("GPU: Light Clusters"))
            {
                _lights!.Update(scene, new System.Numerics.Vector2(_size.X, _size.Y));
            }
            var uniform = ManaWebGpuFrameUniform.For(scene, _shadowMap, _lights.Clusters, seconds);
            // Extra views draw without occlusion: its history is the main picture's.
            uniform.ProbeVolumeMin = _probes.Volume.FrameMin;
            uniform.ProbeVolumeExtent = _probes.Volume.FrameExtent;
            // x on when the occlusion is drawn this frame (the pass decides the same way); zw the viewport to read it by.
            var occlusion = 0.0f;
            if (scene.IrradianceSettings.AmbientOcclusion > 0.0f && ManaWebGpuDevice.FullEffects && !_drawingView)
            {
                occlusion = 1.0f;
            }
            uniform.AmbientOcclusion = new System.Numerics.Vector4(occlusion, 0.0f, _size.X, _size.Y);
            _bindings!.WriteFrame(Queue, uniform);
        }

        /// <summary>
        /// One extra view: the scene from <paramref name="scene"/>'s camera (the view's) into <paramref name="target"/>'s
        /// own HDR target, ready for <see cref="DrawView"/>. Call before the main picture's <see cref="UpdateFrame"/> and
        /// submit it on its own: the two share the frame uniform, which a queue write updates between submits.
        /// </summary>
        public void EncodeView(CommandEncoder* encoder, ManaRenderScene scene, ManaWebGpuViewTarget target, Color clearColor, float seconds,
            bool skyOff = false)
        {
            _viewSkyOff = skyOff;
            var mainHdr = _hdr;
            var mainSize = _size;
            _hdr = target.Hdr;
            _size = target.Size;
            _drawingView = true;
            try
            {
                UpdateFrame(scene, seconds);
                Encode(encoder, scene, target, null, clearColor, false, seconds);
            }
            finally
            {
                _hdr = mainHdr;
                _size = mainSize;
                _drawingView = false;
                _viewSkyOff = false;
            }
        }

        /// <summary>Tone-maps an extra view drawn by <see cref="EncodeView"/> into the pass, at whatever viewport is set.</summary>
        public void DrawView(RenderPassEncoder* pass, ManaWebGpuViewTarget target)
        {
            target.Hdr.Draw(pass, fxaa: true);
        }

        /// <summary>
        /// Encodes the scene into the HDR target, or straight into <paramref name="surfaceView"/> when HDR has no target
        /// yet. Returns true when it drew into the surface, so the tone map must load rather than clear it. While
        /// <paramref name="suspended"/> (loading) the scene pass only clears.
        /// </summary>
        public bool Encode(
            CommandEncoder* encoder, ManaRenderScene scene, IManaWebGpuSceneTarget surface, TextureView* surfaceView,
            Color clearColor, bool suspended, float seconds)
        {
            var hdrView = _hdr.SceneTextureView;
            var useHdr = hdrView != null;
            var sceneTarget = useHdr ? hdrView : surfaceView;
            var frame = FillFrame(encoder, scene, surface, sceneTarget, useHdr, suspended, seconds);
            // An extra view keeps out of the main picture's anti-aliasing and filter state, and its sized targets.
            if (!_drawingView)
            {
                _antiAliasing = scene.IrradianceSettings.AntiAliasing;
                // SMAA is three more full-screen passes; on a phone's GPU, or a slow one, FXAA, inside the tone map, costs nothing extra.
                if (_antiAliasing == ManaAntiAliasing.Smaa && !ManaWebGpuDevice.FullEffects)
                {
                    _antiAliasing = ManaAntiAliasing.Fxaa;
                }
            }
            var msaa = useHdr && !suspended && !_drawingView && _antiAliasing == ManaAntiAliasing.Msaa && frame.Width > 0 && frame.Height > 0;
            frame.SampleCount = 1;
            if (msaa)
            {
                _msaa ??= new ManaWebGpuMsaaTargets(Gpu, _hdr.SceneFormat, Gpu.DepthFormat);
                _msaa.Ensure(frame.Width, frame.Height);
                frame.SampleCount = ManaWebGpuMsaaTargets.SampleCount;
            }

            if (!suspended)
            {
                // The lights' cells first: every pass after reads them.
                _lights!.Encode(encoder);
                foreach (var pass in _passes)
                {
                    using (ManaFrameProfiler.Measure(pass.ProfileName))
                    {
                        pass.Prepare(frame);
                    }
                }
            }

            var colorAttachment = new RenderPassColorAttachment
            {
                View = sceneTarget,
                LoadOp = LoadOp.Clear,
                StoreOp = StoreOp.Store,
                ClearValue = clearColor
            };
            if (msaa)
            {
                // Four samples a pixel, resolved into the HDR target as the pass ends.
                colorAttachment.View = _msaa!.Color;
                colorAttachment.ResolveTarget = sceneTarget;
                colorAttachment.StoreOp = StoreOp.Discard;
            }
            var depthView = surface.Depth;
            if (msaa)
            {
                depthView = _msaa!.Depth;
            }
            var depthAttachment = new RenderPassDepthStencilAttachment
            {
                View = depthView,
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

            var drawStopwatch = Stopwatch.StartNew();
            Gpu.PassTimer.Time("Scene", &descriptor);
            var scenePass = Api.CommandEncoderBeginRenderPass(encoder, &descriptor);
            try
            {
                if (!suspended)
                {
                    foreach (var pass in _passes)
                    {
                        pass.DrawScene(frame, scenePass);
                    }
                }

                Api.RenderPassEncoderEnd(scenePass);
            }
            finally
            {
                Api.RenderPassEncoderRelease(scenePass);
            }
            if (msaa)
            {
                _msaa!.ResolveDepth(encoder, surface.Depth);
            }

            foreach (var pass in _passes)
            {
                pass.AfterScene(frame);
            }
            LastDrawMs = drawStopwatch.Elapsed.TotalMilliseconds;

            if (_drawingView)
            {
                if (useHdr)
                {
                    _hdr.Process(encoder, scene.ColorGrade);
                }
                return !useHdr;
            }

            _retroActive = false;
            _enlarging = false;
            _smoothing = false;
            if (useHdr)
            {
                // Two full-screen passes of many reads: more than a phone's GPU has to spare.
                if (scene.DepthOfField is { Blur: > 0.0f } lens && !suspended && ManaWebGpuDevice.FullEffects)
                {
                    using (ManaFrameProfiler.Measure("GPU: Depth of Field"))
                    {
                        _depthOfField ??= new ManaWebGpuDepthOfField(Gpu, _hdr.SceneFormat);
                        _depthOfField.Encode(encoder, lens, scene.Camera, hdrView, surface.Depth, frame.Width, frame.Height);
                    }
                }
                using (ManaFrameProfiler.Measure("GPU: Outline + HDR Post"))
                {
                    _hdr.Process(encoder, scene.ColorGrade);
                }
                _retroActive = scene.RetroFilter != null && !suspended;
                if (_retroActive)
                {
                    using (ManaFrameProfiler.Measure("GPU: Retro Filter"))
                    {
                        _retro ??= new ManaWebGpuRetroFilter(Gpu, Gpu.SurfaceFormat);
                        _retro.Encode(encoder, _hdr, scene.RetroFilter!, _postEffectMasks.MaskView(ManaPostEffects.Retro), frame.Width, frame.Height, seconds);
                    }
                }
                // Big pixels make smoothed edges pointless, so SMAA sits out under the retro filter.
                else if (_antiAliasing == ManaAntiAliasing.Smaa && !suspended)
                {
                    using (ManaFrameProfiler.Measure("GPU: SMAA"))
                    {
                        _smaa ??= new ManaWebGpuSmaa(Gpu, Gpu.SurfaceFormat);
                        _smaa.Encode(encoder, _hdr, frame.Width, frame.Height);
                    }
                }
                else if (ManaSceneScale.Effective != 1.0f)
                {
                    _hdr.EncodeFinished(encoder, _antiAliasing == ManaAntiAliasing.Fxaa);
                    _enlarging = true;
                }
                else if (_antiAliasing == ManaAntiAliasing.Fxaa)
                {
                    _hdr.EncodeMapped(encoder);
                    _smoothing = true;
                }
            }

            return !useHdr;
        }

        private ManaWebGpuDepthOfField? _depthOfField;
        private ManaWebGpuTargetPreview? _preview;

        /// <summary>
        /// Draws this frame's targets small into the Render Targets picture (<see cref="ManaWebGpuTargetPreview"/>) and
        /// returns it; null without an HDR target to show. Call after <see cref="Encode"/>.
        /// </summary>
        public TextureView* EncodePreview(CommandEncoder* encoder, ManaRenderScene scene, IManaWebGpuSceneTarget surface)
        {
            var sceneColor = _hdr.SceneTextureView;
            if (sceneColor == null || surface.Depth == null || _lights == null)
            {
                return null;
            }

            _preview ??= new ManaWebGpuTargetPreview(Gpu);
            using (ManaFrameProfiler.Measure("GPU: Render Target Preview"))
            {
                _preview.Encode(encoder, scene, sceneColor, surface.Depth, _shadowMap.ArrayView,
                    _lights.CellBuffer, _lights.CellBufferSize, _lights.Clusters.LightCount);
            }
            return _preview.View;
        }

        /// <summary>The scene is not the window's size: its picture is finished already, at its own size.</summary>
        private bool _enlarging;

        /// <summary>FXAA at the window's own size: the scene is tone-mapped already, and smoothed on its way to the window.</summary>
        private bool _smoothing;

        /// <summary>Tone-maps the HDR scene into the surface pass the UI then draws over.</summary>
        public void DrawToneMap(RenderPassEncoder* pass)
        {
            if (_retroActive && _retro is { Ready: true })
            {
                _retro.DrawPresent(pass);
                return;
            }
            // SMAA's last pass is the tone map's stand-in: its blend, with the outline drawn over it.
            if (_antiAliasing == ManaAntiAliasing.Smaa && _smaa is { Ready: true })
            {
                _smaa.DrawPresent(pass);
                return;
            }
            if (_enlarging)
            {
                _hdr.DrawEnlarged(pass);
                return;
            }
            if (_smoothing)
            {
                _hdr.DrawSmoothed(pass);
                return;
            }
            _hdr.Draw(pass, _antiAliasing == ManaAntiAliasing.Fxaa);
        }

        private ManaWebGpuFrame FillFrame(
            CommandEncoder* encoder, ManaRenderScene scene, IManaWebGpuSceneTarget surface, TextureView* sceneTarget,
            bool useHdr, bool suspended, float seconds)
        {
            _frame.Number++;
            _frame.Encoder = encoder;
            _frame.Scene = scene;
            _frame.Meshes = _meshes.Meshes;
            if (_drawingView)
            {
                _frame.Meshes = WithinReach(_meshes.Meshes, scene.Camera);
            }
            using (ManaFrameProfiler.Measure("Scene: Leave Out Unseen"))
            {
                _frame.VisibleMeshes = InView(_frame.Meshes, scene.Camera);
            }
            _frame.Bindings = _bindings!;
            _frame.SceneColorFormat = _hdr.SceneFormat;
            _frame.Depth = surface.Depth;
            _frame.HandleDepth = surface.HandleDepth;
            _frame.Projection = scene.Camera.Projection;
            _frame.Time = seconds;
            _frame.SceneTarget = sceneTarget;
            _frame.OutlineMask = useHdr ? _hdr.OutlineMaskView : null;
            var environment = _environment.Map;
            _frame.EnvironmentMap = environment == null ? null : environment.EnvironmentMapResource.TextureView;
            _frame.SceneSuspended = suspended;
            _frame.ExtraView = _drawingView;
            _frame.SkyOff = _viewSkyOff;
            _frame.Width = (uint)Math.Max(surface.Size.X, 0);
            _frame.Height = (uint)Math.Max(surface.Size.Y, 0);
            return _frame;
        }

        /// <summary>
        /// The meshes whose bounding sphere meets the camera's frustum, tested relative to the camera (exact at planet
        /// scale). Handles drawn on top always stay.
        /// </summary>
        private List<ManaWebGpuSceneMesh> InView(IReadOnlyList<ManaWebGpuSceneMesh> meshes, ManaCameraData camera)
        {
            _visibleMeshes.Clear();
            var rotation = camera.View;
            rotation.M41 = 0.0f;
            rotation.M42 = 0.0f;
            rotation.M43 = 0.0f;
            var viewProjection = rotation * camera.Projection;
            foreach (var mesh in meshes)
            {
                var instance = mesh.Instance;
                if (instance.MeshData.ViewId is { } id && id != camera.ViewId)
                {
                    continue;
                }
                // Copies are left out cluster by cluster, as they are gathered (ManaWebGpuMaterialPass).
                if (instance.AlwaysOnTop || instance.Copies != null)
                {
                    _visibleMeshes.Add(mesh);
                    continue;
                }
                var (min, max) = instance.MeshData.Bounds;
                var world = instance.WorldTransform;
                var centre = System.Numerics.Vector3.TransformNormal((min + max) * 0.5f, world) + instance.PositionRelativeTo(camera);
                var scale = MathF.Max(new System.Numerics.Vector3(world.M11, world.M12, world.M13).Length(),
                    MathF.Max(new System.Numerics.Vector3(world.M21, world.M22, world.M23).Length(), new System.Numerics.Vector3(world.M31, world.M32, world.M33).Length()));
                var radius = (max - min).Length() * 0.5f * scale;
                if (ManaFrustumTest.SphereMeets(viewProjection, centre, radius))
                {
                    _visibleMeshes.Add(mesh);
                }
            }
            return _visibleMeshes;
        }

        private List<ManaWebGpuSceneMesh> WithinReach(IReadOnlyList<ManaWebGpuSceneMesh> meshes, ManaCameraData camera)
        {
            _viewMeshes.Clear();
            var eye = camera.Position;
            var reach = camera.FarClipPlane;
            var reachSquared = reach * reach;
            foreach (var mesh in meshes)
            {
                var instance = mesh.Instance;
                var (min, max) = instance.WorldBounds();
                var nearest = System.Numerics.Vector3.Clamp(eye, min, max);
                if (System.Numerics.Vector3.DistanceSquared(nearest, eye) <= reachSquared)
                {
                    _viewMeshes.Add(mesh);
                }
            }
            return _viewMeshes;
        }

        public override void Dispose()
        {
            // Passes build over the shared bindings, and the frame group binds the shadow map.
            for (var i = _passes.Count - 1; i >= 0; i--)
            {
                _passes[i].Dispose();
            }
            _passes.Clear();
            _preview?.Dispose();
            _preview = null;
            _depthOfField?.Dispose();
            _hdr?.Dispose();
            _bindings?.Dispose();
            _bindings = null;
            _lights?.Dispose();
            _lights = null;
            _shadowMap?.Dispose();
            _pointShadowMap?.Dispose();
            _msaa?.Dispose();
            _msaa = null;
            _smaa?.Dispose();
            _smaa = null;
            _retro?.Dispose();
            _retro = null;
        }
    }
}
