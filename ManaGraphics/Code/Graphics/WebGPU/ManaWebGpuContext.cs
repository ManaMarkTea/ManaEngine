using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Numerics;
using System.Text;
using ManaGraphics.Code.Diagnostics;
using ManaCore.Graphics;
using Silk.NET.Maths;
using ManaGraphics.Code.Graphics.Pipelines.Overlays;
using ManaGraphics.Code.Graphics.Bindings;
#if !MANA_BROWSER
#endif
using Silk.NET.Windowing;
using Silk.NET.Input;
using WebGpuBuffer = ManaGraphics.Code.Graphics.Bindings.Buffer;
using ManaCore.Diagnostics;
using ManaGraphics.Code.Graphics.Pipelines;
using ManaGraphics.Code.Graphics.Renderers;
using ManaGraphics.Code.Graphics.Resources;
#if !MANA_BROWSER
using ManaGraphics.Code.Graphics.Xr;
#endif
#if MANA_BROWSER
using ManaGraphics.Code.Graphics.Browser;
#endif

namespace ManaGraphics.Code.Graphics
{
    public unsafe sealed class ManaWebGpuContext : ManaGraphicsDiagnosticsProvider, IDisposable
    {
        public bool UseSceneCapture = false;

        // Never disposed: that would free wgpu_native, which other contexts and the iOS framework still use.
        private readonly WebGPU _api;
        private readonly IWindow _window;
        private readonly IInputContext? _input;
        private readonly Func<ManaRenderScene>? _renderSceneProvider;
        private readonly string? _requestedBackend;
        // Made first and released last; null only if its own construction failed.
        private ManaWebGpuNativeDevice? _native;
        private ManaWebGpuDiagnostics? _diagnostics;
#if !MANA_BROWSER
        private int _surfaceGeneration;
        private ManaWebGpuResourceReport? _resourceReport;
#endif
        private readonly ManaWebGpuReadbackRegistry _readbackRegistry = new();
        private volatile bool _disposed;
        private TextureFormat _surfaceFormat;
        private readonly TextureFormat _depthFormat = TextureFormat.Depth24Plus;
        // Made with the device; meshes are only uploaded once the scene bindings exist.
        private ManaWebGpuSceneMeshes? _meshes;
        private readonly ManaWebGpuRenderThreadQueue _renderThread = new();
        // Set in FinishInitialization, which in the browser runs after the constructor.
        private ManaWebGpuMeshTextureCache _meshTextures = null!;
        private ManaRenderScene? _activeRenderScene;
        // Set in FinishInitialization; borrowed by every pass.
        private ManaWebGpuDevice _gpu = null!;
        // Set in FinishInitialization: the window's swap chain and depth targets.
        private ManaWebGpuWindowSurface? _windowSurface;
        // The scene pipelines and passes; null while the renderer is clear-only.
        private ManaWebGpuSceneRenderer? _scene;
        private ManaWebGpuThumbnailRenderer? _thumbnails;
        private ManaWebGpuFrameCapture? _frameCapture;
#if !MANA_BROWSER
        // PC VR (--vr): the headset session, and the wgpu build that can share its device; null without a headset.
        private ManaXrNative? _xrNative;
        private ManaXrSession? _xr;
#endif
#if !MANA_BROWSER
        private readonly List<ManaWebGpuPanelSurface> _panelSurfaces = new();
#endif
        public long LastGpuParticleCount => _scene?.ParticlesDrawn ?? 0;
        public long RequestedGpuParticleCount => _scene?.ParticlesRequested ?? 0;
        // Set in FinishInitialization; ManaWebGpuGraphicsDevice forwards planet height requests to it.
        internal ManaWebGpuHeightSampleCompute? HeightSampler { get; private set; }
        // Made with the device; outlives pipeline failures, since loading waits on it either way.
        private ManaWebGpuEnvironment? _environment;
        public ManaCore.Loading.ManaLoadingViewModel EnvironmentLoading { get; } = new();
        public bool IsEnvironmentInitializationPending => _environment?.IsInitializationPending ?? true;
        private ManaWebGpuUiCompositor? _ui;
        private ManaWebGpuUiSurfaces? _uiSurfaces;
        private ManaWebGpuUiCompositor? _overlayUi;

        /// <summary>
        /// The ManaUI tree to draw over the scene, or null. The app records its draw list; this only submits it, so a UI
        /// bug cannot stall the GPU timeline.
        /// </summary>
        public ManaUI.UiRoot? UiRoot { get; set; }

        /// <summary>
        /// A second tree drawn over everything, clean captures included: a story's captions and cards, sharp above the
        /// retro filter. Laid out here at <see cref="OverlaySize"/> (the story's frame, in its own pixels) and scaled to
        /// fit the window; drawn by a compositor of its own, as two trees cannot share one's buffers in a frame.
        /// </summary>
        public ManaUI.UiRoot? OverlayRoot { get; set; }

        /// <summary>The frame <see cref="OverlayRoot"/> is laid out in, in its own pixels.</summary>
        public Vector2 OverlaySize { get; set; } = new(1080, 1920);

        /// <summary>
        /// Skips refreshing and drawing the scene this frame (clear, tone map and UI still run). The app sets it while
        /// loading, so the first frames show the loading screen instead of uploading meshes nobody can see yet.
        /// </summary>
        public bool SuspendSceneWork { get; set; }

        // CPU timings of the last frame, in milliseconds, read by the app's perf HUD.
        public double LastCollectMs { get; private set; }
        public double LastDrawMs { get; private set; }
        public double LastSubmitMs { get; private set; }
        public double LastFrameTotalMs { get; private set; }


        public ManaWebGpuContext(IWindow window, IInputContext? input, string? requestedBackend, Func<ManaRenderScene>? renderSceneProvider = null) 
        {
            _window = window;
            _input = input;
            _renderSceneProvider = renderSceneProvider;
            _requestedBackend = requestedBackend;

            ManaConsole.WriteDiagnostic("Creating Silk WebGPU API.");
#if MANA_BROWSER
            _api = WebGPU.GetApi();
#else
            StartXr(requestedBackend);
            _api = ManaWebGpuNativeHost.Current?.CreateApi() ?? WebGPU.GetApi();
#endif

            try
            {
                _native = new ManaWebGpuNativeDevice(_api, window, requestedBackend);
#if !MANA_BROWSER
                FinishInitialization(requestedBackend, window);
#endif
                // MANA_BROWSER: the adapter and device arrive asynchronously; callers await
                // CompleteBrowserInitializationAsync before using the context.
            }
            catch
            {
                Dispose();
                throw;
            }
        }

#if MANA_BROWSER
        /// <summary>Awaited once after constructing a browser context, before anything else uses it.</summary>
        public Task CompleteBrowserInitializationAsync()
        {
            ObjectDisposedException.ThrowIf(_disposed || _native == null, this);
            return _native.CompleteAsync(() => FinishInitialization(_requestedBackend, _window), Dispose);
        }
#endif

        private void FinishInitialization(string? requestedBackend, IWindow window)
        {
            ManaConsole.WriteDiagnostic("Configuring WebGPU queue and surface.");
            var native = _native!;
#if !MANA_BROWSER
            _resourceReport = new ManaWebGpuResourceReport(native);
#endif
            _diagnostics = new ManaWebGpuDiagnostics(_api, native);
            _surfaceFormat = native.PreferredSurfaceFormat();
            _gpu = new ManaWebGpuDevice(_api, native, _surfaceFormat, _depthFormat)
            {
                SupportsBlockCompression = native.SupportsBlockCompression,
                SupportsPointShadows = native.SupportsPointShadows,
                PassTimer = new ManaWebGpuPassTimer(_api, native, _readbackRegistry)
            };
            ManaConsole.WriteDiagnostic($"WebGPU block-compressed textures: {native.SupportsBlockCompression}; point-light shadows: {native.SupportsPointShadows}.");
            _ui = new ManaWebGpuUiCompositor(_gpu);
            _overlayUi = new ManaWebGpuUiCompositor(_gpu);
            _meshTextures = new ManaWebGpuMeshTextureCache(_gpu, _ui);
            _environment = new ManaWebGpuEnvironment(_gpu, EnvironmentLoading);
            _meshes = new ManaWebGpuSceneMeshes(_gpu, _meshTextures, _environment);
            _frameCapture = new ManaWebGpuFrameCapture(_gpu, _readbackRegistry);
            _uiSurfaces = new ManaWebGpuUiSurfaces(_gpu, _ui);
            HeightSampler = new ManaWebGpuHeightSampleCompute(_gpu, _readbackRegistry, _renderThread);
            _windowSurface = new ManaWebGpuWindowSurface(_gpu, native.Surface);
            _windowSurface.Configure(window.FramebufferSize);
            if (_renderSceneProvider != null || ManaWebGpuSceneRenderer.DemoRequested)
            {
                if (ManaWebGpuSceneRenderer.SupportsBackend(requestedBackend))
                {
                    try
                    {
                        // Synchronous shader compilation, before the first frame can present.
                        ManaConsole.WriteDiagnosticElapsed("Creating scene mesh pipeline (shader compile).");
                        CreateScenePipelines();
                        ManaConsole.WriteDiagnosticElapsed("Scene mesh pipeline ready.");
                    }
                    catch (Exception ex)
                    {
                        ManaConsole.WriteDiagnostic("WebGPU mesh pipeline failed; continuing with clear-only renderer.");
                        ManaConsole.WriteDiagnostic(ex);
                        ReleaseScenePipelines();
                    }
                }
                else
                {
                    ManaConsole.WriteDiagnostic($"WebGPU mesh pipeline disabled on the {requestedBackend} backend: Windows draws the scene on Vulkan (the default) or Direct3D 12.");
                }
            }
            else
            {
                ManaConsole.WriteDiagnostic("WebGPU mesh pipeline disabled. Set MANA_WEBGPU_DEMO_MESH=1 to test the fallback demo pipeline on the current backend.");
            }
            ManaConsole.WriteDiagnostic($"WebGPU surface configured: {window.FramebufferSize.X}x{window.FramebufferSize.Y}, format={_surfaceFormat}.");
#if !MANA_BROWSER
            if (OperatingSystem.IsWindows() && ManaWebGpuNativeHost.Current == null && _windowSurface.IsConfigured)
            {
                _windowSurface.AcquireFirstImage();
            }
            AttachXr(native);
            _diagnostics.LogStartup(DiagnosticsState());
#endif
            CaptureInitializationSnapshot();
        }

        public void Resize(Vector2D<int> framebufferSize)
        {
            if (_windowSurface?.Configure(framebufferSize) == true && !XrRunning)
            {
                FitSceneTo(_windowSurface.SceneSize);
            }
        }

        /// <summary>The headset is being drawn to: the scene is sized for its eyes and the window mirrors them.</summary>
        public bool XrRunning
        {
            get
            {
#if MANA_BROWSER
                return false;
#else
                return _xr?.IsRunning == true;
#endif
            }
        }

        private void FitSceneTo(Vector2D<int> size)
        {
            if (_scene != null && _scene.Size != size && size.X > 0 && size.Y > 0)
            {
                _scene.Resize(size);
            }
        }

#if !MANA_BROWSER
        // Before the device: VR is possible when the wgpu-native beside the app has the exports (Windows) and the device
        // is Vulkan; the device is then made with the extensions headset runtimes need, so a session can start any time.
        private void StartXr(string? requestedBackend)
        {
            if (ManaLaunchOptions.VirtualReality)
            {
                ManaXr.Requested = true;
            }
            if (ManaWebGpuNativeHost.Current != null || !OperatingSystem.IsWindows())
            {
                return;
            }
            if (!string.IsNullOrWhiteSpace(requestedBackend) && requestedBackend.Trim().ToLowerInvariant() is not ("vulkan" or "vk"))
            {
                FailXr($"VR needs the Vulkan backend, not {requestedBackend}.");
                return;
            }
            _xrNative = ManaXrNative.TryLoad();
            ManaXr.Supported = _xrNative != null;
            if (_xrNative == null)
            {
                FailXr("This wgpu-native has no VR exports.");
                return;
            }
            // Asked for at launch: the runtime's own extension list goes into the device as well.
            ManaXrSession? started = null;
            if (ManaXr.Requested)
            {
                started = ManaXrSession.TryStart(out var reason);
                if (started == null)
                {
                    FailXr(reason);
                }
            }
            ManaXrSession.PrepareDeviceExtensions(started);
            _xr = started;
        }

        /// <summary>Starts or ends the session as <see cref="ManaXr.Requested"/> says; once a frame, before drawing.</summary>
        private void UpdateXr()
        {
            if (_xrNative == null || _scene == null)
            {
                return;
            }
            if (_xr is { Ended: true })
            {
                StopXr("The headset's runtime ended the session.");
                ManaXr.Requested = false;
            }
            if (ManaXr.Requested && _xr == null && ManaXr.Status != ManaXrStatus.Unavailable)
            {
                var started = ManaXrSession.TryStart(out var reason);
                if (started == null)
                {
                    FailXr(reason);
                    return;
                }
                var missing = started.MissingExtensions();
                if (missing.Count > 0)
                {
                    started.Dispose();
                    FailXr($"The runtime needs Vulkan extensions this device was made without ({string.Join(", ", missing)}): start with --vr.");
                    return;
                }
                _xr = started;
                AttachXr(_native!);
            }
            else if (!ManaXr.Requested && _xr != null)
            {
                StopXr("Switched off.");
            }

            var running = _xr?.IsRunning == true;
            if (!running)
            {
                ReleaseXrInput();
            }
            if (_xr == null)
            {
                if (ManaXr.Status != ManaXrStatus.Unavailable)
                {
                    ManaXr.Status = ManaXrStatus.Off;
                }
            }
            else if (running)
            {
                ManaXr.Status = ManaXrStatus.Running;
            }
            else
            {
                ManaXr.Status = ManaXrStatus.Waiting;
            }
            // The headset paces frames while it runs (xrWaitFrame); the monitor's vsync would hold them to its rate.
            if (_windowSurface != null && _windowSurface.Unpaced != running)
            {
                _windowSurface.Unpaced = running;
                _windowSurface.Configure(_window.FramebufferSize);
            }
        }

        private void AttachXr(ManaWebGpuNativeDevice native)
        {
            if (_xr == null || _xrNative == null)
            {
                return;
            }
            var attached = false;
            try
            {
                attached = _scene != null && _xr.Attach(_xrNative, _gpu, native.Device, _surfaceFormat);
            }
            catch (Exception ex)
            {
                ManaConsole.WriteDiagnostic($"[XR] {ex.Message}");
            }
            if (!attached)
            {
                _xr.Dispose();
                _xr = null;
                FailXr("The runtime would not take this graphics device (see the log).");
                return;
            }
            ManaXr.Message = _xr.RuntimeName;
        }

        private void StopXr(string why)
        {
            if (_xr == null)
            {
                return;
            }
            ReleaseXrInput();
            // The runtime destroys its images at once: let the GPU finish with them first.
            _api.DevicePoll(_native!.Device, true, null);
            _xr.Dispose();
            _xrPanel?.Dispose();
            _xrPanel = null;
            _xr = null;
            ManaConsole.WriteDiagnostic($"[XR] Session closed: {why}");
            if (_windowSurface != null)
            {
                FitSceneTo(_windowSurface.SceneSize);
            }
        }

        private static void FailXr(string why)
        {
            ManaConsole.WriteDiagnostic($"[XR] VR is off: {why}");
            ManaXr.Requested = false;
            ManaXr.Status = ManaXrStatus.Unavailable;
            ManaXr.Message = why;
        }
#endif

        /// <summary>
        /// Both eyes, each encoded and submitted on its own -- they share the frame uniform, which a queue write updates
        /// between submits. False when the headset took no frame, and the window draws the scene itself.
        /// </summary>
        private bool RenderXrEyes(Color clearColor, float seconds)
        {
#if MANA_BROWSER
            return false;
#else
            if (_xr == null || _scene is not { } renderer || _activeRenderScene is not { } scene)
            {
                return false;
            }
            var head = scene.Camera;
            // The camera's heading, plus however far the player has snap-turned.
            var yaw = ManaXrEyes.Yaw(head) + ManaXr.TurnYaw;
            var stopwatch = Stopwatch.StartNew();
            var showPanel = ManaXr.ShowPanel && _xr.IsRunning && UiRoot != null && _ui != null && _windowSurface != null;
            if (showPanel)
            {
                // The window's UI into the panel's texture first: the eyes sample it.
                _xrPanel ??= new ManaXrPanel(_gpu);
                _xrPanel.DrawUi(_ui!, UiRoot!, _windowSurface!.Size);
            }
            try
            {
                return _xr.RenderFrame((eye, view, target, colorView) =>
                {
                    if (eye == 0)
                    {
                        // The controllers were just read for this frame: into the world, onto the keys, into the picture.
                        PublishXrInput(head, yaw, view);
                    }
                    FitSceneTo(target.Size);
                    scene.Camera = ManaXrEyes.EyeCamera(head, yaw, view);
                    renderer.UpdateFrame(scene, seconds);
                    Matrix4x4? panelClip = null;
                    if (showPanel && _xrPanel != null)
                    {
                        panelClip = PanelClip(head, yaw, scene.Camera);
                    }
                    EncodeEye(renderer, scene, target, (TextureView*)colorView, clearColor, seconds, panelClip);
                });
            }
            finally
            {
                scene.Camera = head;
                ManaFrameProfiler.Record("GPU: XR Eyes", stopwatch.Elapsed.TotalMilliseconds);
            }
#endif
        }

#if !MANA_BROWSER
        private readonly ManaXrControllerKeys _xrKeys = new();
        private ManaXrPanel? _xrPanel;
        private bool _panelToggleHeld;

        // The headset's controllers and hands, read in its local space, placed in the world as the eyes are (on the
        // camera, turned by its heading); their sticks and buttons pressed as keys; their meshes moved to match.
        private void PublishXrInput(ManaCameraData head, float yaw, ManaXrEyeView eye)
        {
            var input = _xr?.Input;
            if (input == null)
            {
                return;
            }
            var heading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            for (var hand = 0; hand < 2; hand++)
            {
                var local = input.Controllers[hand];
                var controller = ManaXr.LeftController;
                var tracked = ManaXr.LeftHand;
                if (hand == 1)
                {
                    controller = ManaXr.RightController;
                    tracked = ManaXr.RightHand;
                }
                controller.Tracked = local.Tracked;
                controller.GripPosition = head.Position + Vector3.Transform(local.GripPosition, heading);
                controller.GripOrientation = Quaternion.Normalize(heading * local.GripOrientation);
                controller.AimPosition = head.Position + Vector3.Transform(local.AimPosition, heading);
                controller.AimOrientation = Quaternion.Normalize(heading * local.AimOrientation);
                controller.Thumbstick = local.Thumbstick;
                controller.Trigger = local.Trigger;
                controller.Squeeze = local.Squeeze;
                controller.Primary = local.Primary;
                controller.Secondary = local.Secondary;
                controller.ThumbstickClick = local.ThumbstickClick;
                controller.Menu = local.Menu;

                tracked.Tracked = input.HandTracked[hand];
                for (var joint = 0; joint < ManaXrHand.JointCount; joint++)
                {
                    tracked.JointValid[joint] = input.HandJointValid[hand][joint];
                    tracked.JointPositions[joint] = head.Position + Vector3.Transform(input.HandJoints[hand][joint], heading);
                    tracked.JointRadii[joint] = input.HandRadii[hand][joint];
                }
            }

            var press = _xrKeys.Update(ManaXr.LeftController, ManaXr.RightController,
                ManaXr.TurnYaw + ManaXrControllerKeys.YawOf(eye.Orientation), out var snap);
            if (snap != 0.0f)
            {
                ManaXr.TurnYaw += snap;
                ManaXr.RightController.Vibrate(0.25f, 0.02f);
            }
            if (!ManaXr.ControllersPressKeys)
            {
                press = ManaXrPress.None;
            }
            PressXrKeys(press);

            if (ManaXr.ShowControllers)
            {
                ManaXrControllerVisuals.Repose(_meshes!.Repose);
            }

            // Y shows or hides the UI panel; the right ray on it is the mouse.
            var toggle = input.Controllers[0].Secondary;
            if (toggle && !_panelToggleHeld)
            {
                ManaXr.ShowPanel = !ManaXr.ShowPanel;
            }
            _panelToggleHeld = toggle;
            if (_xrPanel != null && ManaXr.ShowPanel)
            {
                var aim = input.Controllers[1];
                _xrPanel.Place(eye.Position, ManaXrControllerKeys.YawOf(eye.Orientation), aim.AimPosition,
                    Vector3.Transform(-Vector3.UnitZ, aim.AimOrientation), aim.Tracked);
                if (_xrPanel.Pointer is { } at && ManaXrInputContext.Current?.Mouse is { } mouse)
                {
                    mouse.Position = new Vector2(at.X * _window.Size.X, at.Y * _window.Size.Y);
                }
            }
        }

        // The headset's local space to an eye's clip space, relative to the eye so planet-sized coordinates lose nothing.
        private static Matrix4x4 PanelClip(ManaCameraData head, float yaw, ManaCameraData eye)
        {
            var rotation = eye.View;
            rotation.Translation = Vector3.Zero;
            return Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(head.Position - eye.Position) * rotation * eye.Projection;
        }

        private static void PressXrKeys(ManaXrPress press)
        {
            if (ManaXrInputContext.Current is not { } context)
            {
                return;
            }
            if (context.Keyboard is { } keyboard)
            {
                keyboard.SetVirtual(Silk.NET.Input.Key.W, (press & ManaXrPress.Forward) != 0);
                keyboard.SetVirtual(Silk.NET.Input.Key.S, (press & ManaXrPress.Back) != 0);
                keyboard.SetVirtual(Silk.NET.Input.Key.A, (press & ManaXrPress.Left) != 0);
                keyboard.SetVirtual(Silk.NET.Input.Key.D, (press & ManaXrPress.Right) != 0);
                keyboard.SetVirtual(Silk.NET.Input.Key.ShiftLeft, (press & ManaXrPress.Run) != 0);
                keyboard.SetVirtual(Silk.NET.Input.Key.E, (press & ManaXrPress.Up) != 0);
                keyboard.SetVirtual(Silk.NET.Input.Key.Q, (press & ManaXrPress.Down) != 0);
                keyboard.SetVirtual(Silk.NET.Input.Key.Space, (press & ManaXrPress.Jump) != 0);
                keyboard.SetVirtual(Silk.NET.Input.Key.F, (press & ManaXrPress.Draw) != 0);
                keyboard.SetVirtual(Silk.NET.Input.Key.Escape, (press & ManaXrPress.Menu) != 0);
            }
            context.Mouse?.SetVirtual(Silk.NET.Input.MouseButton.Left, (press & ManaXrPress.Fire) != 0);
        }

        // Nothing held once the headset stops drawing: no key left down, no controller left in the scene.
        private static void ReleaseXrInput()
        {
            ManaXrInputContext.Current?.ReleaseVirtual();
            ManaXr.LeftController.Clear();
            ManaXr.RightController.Clear();
            ManaXr.LeftHand.Tracked = false;
            ManaXr.RightHand.Tracked = false;
        }
#endif

        private void EncodeEye(ManaWebGpuSceneRenderer renderer, ManaRenderScene scene, IManaWebGpuSceneTarget target,
            TextureView* colorView, Color clearColor, float seconds, Matrix4x4? panelClip = null)
        {
            CommandEncoder* encoder = null;
            RenderPassEncoder* pass = null;
            CommandBuffer* commands = null;
            try
            {
                var encoderDescriptor = new CommandEncoderDescriptor();
                encoder = _api.DeviceCreateCommandEncoder(_native!.Device, &encoderDescriptor);
                var drewToTarget = renderer.Encode(encoder, scene, target, colorView, clearColor, SuspendSceneWork, seconds);
                var attachment = new RenderPassColorAttachment
                {
                    View = colorView,
                    LoadOp = LoadOp.Clear,
                    StoreOp = StoreOp.Store,
                    ClearValue = clearColor
                };
                if (drewToTarget)
                {
                    attachment.LoadOp = LoadOp.Load;
                }
                var descriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
                pass = _api.CommandEncoderBeginRenderPass(encoder, &descriptor);
                if (!drewToTarget)
                {
                    renderer.DrawToneMap(pass);
                }
#if !MANA_BROWSER
                if (panelClip is { } clip)
                {
                    _xrPanel?.Draw(pass, clip);
                }
#endif
                _api.RenderPassEncoderEnd(pass);
                var bufferDescriptor = new CommandBufferDescriptor();
                commands = _api.CommandEncoderFinish(encoder, &bufferDescriptor);
                _api.QueueSubmit(_native.Queue, 1, &commands);
            }
            finally
            {
                if (commands != null)
                {
                    _api.CommandBufferRelease(commands);
                }
                if (pass != null)
                {
                    _api.RenderPassEncoderRelease(pass);
                }
                if (encoder != null)
                {
                    _api.CommandEncoderRelease(encoder);
                }
            }
        }

        // One target per extra view, kept at its size from frame to frame.
        private readonly List<ManaWebGpuViewTarget> _views = new();

        /// <summary>The render scene's extra views, each into its own target and submitted on its own. Returns how many.</summary>
        private int RenderViews(Color clearColor, float seconds, Vector2D<int> window)
        {
            if (_scene is not { HoldsScene: true } renderer || _activeRenderScene is not { } scene || SuspendSceneWork
                || window.X <= 0 || window.Y <= 0)
            {
                TrimViews(0);
                return 0;
            }
            var views = scene.Views;
            if (views.Count == 0)
            {
                TrimViews(0);
                return 0;
            }
            var main = scene.Camera;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                for (var i = 0; i < views.Count; i++)
                {
                    var pixels = views[i].Pixels(window.X, window.Y);
                    if (_views.Count <= i)
                    {
                        _views.Add(new ManaWebGpuViewTarget(_gpu));
                    }
                    var target = _views[i];
                    target.Ensure(new Vector2D<int>(pixels.Width, pixels.Height));
                    scene.Camera = views[i].Camera;
                    var clear = clearColor;
                    if (views[i].Background is { } background)
                    {
                        clear = new Color { R = background.X, G = background.Y, B = background.Z, A = 1.0 };
                    }
                    EncodeView(renderer, scene, target, clear, seconds, views[i].Background != null);
                }
            }
            finally
            {
                scene.Camera = main;
                ManaFrameProfiler.Record("GPU: Extra Views", stopwatch.Elapsed.TotalMilliseconds);
            }
            TrimViews(views.Count);
            return views.Count;
        }

        private void EncodeView(ManaWebGpuSceneRenderer renderer, ManaRenderScene scene, ManaWebGpuViewTarget target, Color clearColor, float seconds,
            bool skyOff)
        {
            CommandEncoder* encoder = null;
            CommandBuffer* commands = null;
            try
            {
                var encoderDescriptor = new CommandEncoderDescriptor();
                encoder = _api.DeviceCreateCommandEncoder(_native!.Device, &encoderDescriptor);
                renderer.EncodeView(encoder, scene, target, clearColor, seconds, skyOff);
                var bufferDescriptor = new CommandBufferDescriptor();
                commands = _api.CommandEncoderFinish(encoder, &bufferDescriptor);
                _api.QueueSubmit(_native.Queue, 1, &commands);
            }
            finally
            {
                if (commands != null)
                {
                    _api.CommandBufferRelease(commands);
                }
                if (encoder != null)
                {
                    _api.CommandEncoderRelease(encoder);
                }
            }
        }

        // Each view tone-mapped into its rectangle: the viewport places the full-screen triangle there and clips it.
        private void DrawViews(RenderPassEncoder* pass, Vector2D<int> window, int count)
        {
            if (count == 0 || _scene == null || _activeRenderScene is not { } scene)
            {
                return;
            }
            for (var i = 0; i < count && i < _views.Count && i < scene.Views.Count; i++)
            {
                var pixels = scene.Views[i].Pixels(window.X, window.Y);
                _api.RenderPassEncoderSetViewport(pass, pixels.X, pixels.Y, pixels.Width, pixels.Height, 0, 1);
                _scene.DrawView(pass, _views[i]);
            }
            _api.RenderPassEncoderSetViewport(pass, 0, 0, window.X, window.Y, 0, 1);
        }

        private void TrimViews(int keep)
        {
            for (var i = _views.Count - 1; i >= keep; i--)
            {
                _views[i].Dispose();
                _views.RemoveAt(i);
            }
        }

        // The scene's share of a frame before anything draws: the render scene refreshed, dynamic pictures uploaded.
        private float PrepareScene()
        {
            // See SuspendSceneWork: during a fast load this is where the frame would stall uploading.
            if (!SuspendSceneWork)
            {
                if (!_loggedFirstSceneWork)
                {
                    _loggedFirstSceneWork = true;
                    // Marks when the scene starts uploading behind the loading screen.
                    ManaConsole.WriteDiagnosticElapsed("First unsuspended RefreshRenderScene (scene upload resumes).");
                }

                RefreshRenderScene();
            }
            _meshTextures?.UploadDynamic();
            // The frame's time, as the scene's own animation and a water ripple's start are stamped with.
            return (float)ManaCore.Runtime.ManaFrameClock.Seconds;
        }

        // The eyes keep their aspect in the window: letterboxed, the rest left black.
        private void SetMirrorViewport(RenderPassEncoder* pass, Vector2D<int> window)
        {
            var eye = _scene!.Size;
            var scale = Math.Min(window.X / (float)eye.X, window.Y / (float)eye.Y);
            var width = eye.X * scale;
            var height = eye.Y * scale;
            _api.RenderPassEncoderSetViewport(pass, (window.X - width) * 0.5f, (window.Y - height) * 0.5f, width, height, 0, 1);
        }

        private void CreateScenePipelines()
        {
            ManaConsole.WriteDiagnostic("Creating WebGPU mesh pipeline.");
            var renderScene = _renderSceneProvider?.Invoke() ?? ManaWebGpuDemoScene.Create();
            _activeRenderScene = renderScene;
            _scene = new ManaWebGpuSceneRenderer(_gpu, _environment!, _meshes!, _windowSurface!.SceneSize, () => UseSceneCapture);
            ManaConsole.WriteDiagnostic("WebGPU mesh pipeline ready.");
            if (renderScene.Meshes.Count > 0)
            {
                _meshes!.Upload(renderScene, _scene.Bindings);
            }
        }

        // Shutdown and failed pipeline initialization both come through here; anything may still be null.
        private void ReleaseScenePipelines()
        {
            _thumbnails?.Dispose();
            _thumbnails = null;
            TrimViews(0);
            // Meshes first: they bind the environment and shadow views the owners below release.
            _meshes?.ReleaseAll(immediate: true);
            _scene?.Dispose();
            _scene = null;
            _environment?.Release();
        }

        /// <summary>
        /// Activates a loaded environment map at the frame boundary. Meshes bound to the old map are rebuilt: a provider's
        /// scene on its next refresh, a provider-less demo scene here.
        /// </summary>
        public void CheckPendingEnvironmentMap()
        {
            if (_disposed || _environment == null || !_environment.ActivatePending(_activeRenderScene))
            {
                return;
            }

            _meshes?.ReleaseAll();
            if (_renderSceneProvider == null && _activeRenderScene != null && _scene != null)
            {
                _meshes!.Upload(_activeRenderScene, _scene.Bindings);
            }
        }

        // Also while scene work is suspended: the loading screen waits on the environment map.
        private void EnsureEnvironmentInitializationStarted()
        {
            _activeRenderScene ??= _renderSceneProvider?.Invoke();
            if (_activeRenderScene != null)
            {
                _environment?.EnsureMap(_activeRenderScene);
            }
        }

        private void RefreshRenderScene()
        {
            var renderScene = _renderSceneProvider?.Invoke();
            // Without scene pipelines there is nothing to draw meshes with, or to build their bindings from.
            if (renderScene == null || _scene == null)
            {
                return;
            }

            IReadOnlyList<ManaRenderMeshInstance> renderableMeshes;
            using (ManaFrameProfiler.Measure("GPU: Gather Renderables"))
            {
                renderableMeshes = _meshes!.GetRenderableMeshes(renderScene);
            }

#if !MANA_BROWSER
            // The VR controllers drawn along with the scene (only what is drawn: the scene's own list stays as handed).
            if (XrRunning && ManaXr.ShowControllers)
            {
                renderableMeshes = ManaXrControllerVisuals.Append(renderableMeshes);
            }
#endif
            _activeRenderScene = renderScene;
            using (ManaFrameProfiler.Measure("GPU: Reconcile Scene Meshes"))
            {
                _meshes!.Reconcile(renderableMeshes, renderScene, _scene.Bindings);
            }
        }

        /// <summary>
        /// Renders <paramref name="instances"/> to a square straight-alpha RGBA buffer, or null when there is nothing to
        /// draw. Callable from any thread.
        /// </summary>
        public Task<byte[]?> RenderThumbnailAsync(IReadOnlyList<ManaRenderMeshInstance> instances, int thumbnailSize)
        {
            if (_disposed || thumbnailSize <= 0)
            {
                return Task.FromResult<byte[]?>(null);
            }

            var completion = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _renderThread.Enqueue(() =>
            {
                if (_disposed)
                {
                    completion.TrySetResult(null);
                    return;
                }

                if (_scene == null)
                {
                    completion.TrySetException(new InvalidOperationException("WebGPU scene pipelines are unavailable for thumbnails."));
                    return;
                }

                _thumbnails ??= new ManaWebGpuThumbnailRenderer(_gpu, _readbackRegistry, _meshTextures);
                _thumbnails.EncodeAndSubmit(instances, (uint)thumbnailSize, _scene.Bindings, completion);
            });
            return completion.Task;
        }

        /// <summary>Saves the next frame as a PNG; <paramref name="withoutUi"/> leaves ManaUI out. One at a time.</summary>
        public Task CaptureFrameAsync(string path, bool withoutUi = false)
        {
            return _disposed || _frameCapture == null
                ? Task.FromCanceled(new CancellationToken(true))
                : _frameCapture.CaptureFrameAsync(path, withoutUi);
        }

        /// <summary>Writes the reflection cube's faces to <c>{prefix}.face{0-5}.png</c> after the next frame.</summary>
        public void DumpEnvironmentFaces(string prefix)
        {
            if (!_disposed)
            {
                _frameCapture?.DumpEnvironmentFaces(prefix);
            }
        }

#if !MANA_BROWSER
        /// <summary>A UI-only presentation surface for a native panel window, sharing this device and queue.</summary>
        public ManaUI.IUiWindowRenderer CreateUiSurface(IWindow window)
        {
            var surface = new ManaWebGpuPanelSurface(_gpu, _native!.Instance, _native.Adapter, window, closed => _panelSurfaces.Remove(closed));
            _panelSurfaces.Add(surface);
            return surface;
        }
#endif

        private bool _loggedFirstPresent;
        private bool _loggedFirstSceneWork;

        protected override ManaGraphicsDiagnosticsSnapshot CaptureSnapshotCore()
        {
            return _diagnostics?.Capture(DiagnosticsState()) ?? ManaGraphicsDiagnosticsSnapshot.Empty;
        }

        private ManaWebGpuDiagnosticsState DiagnosticsState()
        {
            return new ManaWebGpuDiagnosticsState(
                _requestedBackend,
                _window.Size,
                _window.FramesPerSecond,
                _window.UpdatesPerSecond,
                _input,
                _windowSurface?.Size ?? default,
                _surfaceFormat,
                _depthFormat,
                _scene?.SceneColorFormat ?? _surfaceFormat,
                _scene != null,
                _renderSceneProvider != null,
                _windowSurface?.IsConfigured == true,
                UseSceneCapture,
                _activeRenderScene?.EnvironmentReflectionSource,
                _environment?.Map != null,
                RequestedGpuParticleCount,
                LastGpuParticleCount,
                _meshes?.Meshes ?? [],
                _meshTextures?.Count ?? 0,
                (_thumbnails?.ShaderModuleCount ?? 0) + (_scene?.ShaderModuleCount ?? 0),
                (_thumbnails?.PipelineCount ?? 0) + (_scene?.PipelineCount ?? 0));
        }

        public void ClearFrame(Color clearColor)
        {
            // Before the early returns, so a minimized window never stalls a readback.
            _native!.PumpCallbacks();
#if !MANA_BROWSER
            if (_surfaceGeneration != ManaWebGpuNativeHost.SurfaceGeneration && _windowSurface != null)
            {
                _surfaceGeneration = ManaWebGpuNativeHost.SurfaceGeneration;
                _windowSurface.Replace(_native.ReplaceSurface());
                _windowSurface.Configure(_window.FramebufferSize);
            }
#endif
            _meshes?.BeginFrame();

            // Before the early return, so deferred work progresses while minimized; before this frame's submit, so it never races it.
            _renderThread.Drain();
#if !MANA_BROWSER
            UpdateXr();
#endif

            if (_windowSurface is not { IsConfigured: true } surface)
            {
                return;
            }

            CheckPendingEnvironmentMap();

            // The quality was changed, by the player or by slow frames: the window is as it was, the scene another size.
            if (surface.SceneSize != ManaSceneScale.Of(surface.Size))
            {
                Resize(surface.Size);
            }

            // With the display's frames all in use this waits for one: time the frame spends doing nothing.
            var acquire = Stopwatch.StartNew();
            var acquired = surface.TryAcquire(out var surfaceTexture, out var surfaceView);
            ManaFrameProfiler.Record(ManaCore.Diagnostics.ManaProfileCapture.AcquireScope, acquire.Elapsed.TotalMilliseconds);
            if (!acquired)
            {
                // A minimized window has no image, but the headset still wants its frames.
                if (XrRunning)
                {
                    RenderXrEyes(clearColor, PrepareScene());
                }
                Resize(_window.FramebufferSize);
                return;
            }

            var size = surface.Size;
            CommandEncoder* encoder = null;
            RenderPassEncoder* toneMapPass = null;
            CommandBuffer* commandBuffer = null;
            ManaWebGpuFrameCapture.EncodedCopies? copies = null;
            try
            {
                var frameStopwatch = Stopwatch.StartNew();
                var encoderDescriptor = new CommandEncoderDescriptor();
                encoder = _api.DeviceCreateCommandEncoder(_native!.Device, &encoderDescriptor);

                var collectStopwatch = Stopwatch.StartNew();
                var seconds = PrepareScene();
                LastCollectMs = collectStopwatch.Elapsed.TotalMilliseconds;

                // Not gated on SuspendSceneWork: loading waits on the environment map, so it must start meanwhile.
                EnsureEnvironmentInitializationStarted();

                // VR: the eyes first (each submitted on its own), then the window mirrors the last one from the HDR target.
                var drewEyes = RenderXrEyes(clearColor, seconds);
                // Extra views next, each submitted before the main picture writes the frame uniform they share.
                var drewViews = 0;
                if (!drewEyes)
                {
                    drewViews = RenderViews(clearColor, seconds, surface.SceneSize);
                }

                // Without a scene the tone-map pass clears the surface itself.
                var drewToSurface = false;
                var drewScene = _scene != null && _activeRenderScene != null;
                if (drewEyes)
                {
                    drewScene = _scene!.HoldsScene;
                }
                else if (drewScene)
                {
                    FitSceneTo(surface.SceneSize);
                    _scene!.UpdateFrame(_activeRenderScene!, seconds);
                    drewToSurface = _scene.Encode(encoder, _activeRenderScene!, surface, surfaceView, clearColor, SuspendSceneWork, seconds);
                }
                LastDrawMs = _scene?.LastDrawMs ?? 0;

                // The Render Targets viewer: only on frames whose UI draws from its picture.
                if (drewScene && !drewEyes && !SuspendSceneWork && UiRoot is { } previewRoot
                    && previewRoot.DrawList.DrawsTexture(ManaRenderTargetPreview.TextureId))
                {
                    var preview = _scene!.EncodePreview(encoder, _activeRenderScene!, surface);
                    if (preview != null)
                    {
                        _ui!.SetTexture(ManaRenderTargetPreview.TextureId, preview);
                    }
                }

                // Pictures the application owns (a canvas): uploaded only when drawn and changed.
                if (UiRoot is { } surfaceRoot)
                {
                    _uiSurfaces?.Sync(surfaceRoot);
                }

                var surfaceAttachment = new RenderPassColorAttachment
                {
                    View = surfaceView,
                    LoadOp = drewToSurface ? LoadOp.Load : LoadOp.Clear,
                    StoreOp = StoreOp.Store,
                    ClearValue = clearColor
                };
                if (drewEyes)
                {
                    surfaceAttachment.ClearValue = new Color { A = 1 };
                }
                var toneMapDescriptor = new RenderPassDescriptor
                {
                    ColorAttachmentCount = 1,
                    ColorAttachments = &surfaceAttachment
                };

                _gpu!.PassTimer.Time("Tone Map + UI", &toneMapDescriptor);
                toneMapPass = _api.CommandEncoderBeginRenderPass(encoder, &toneMapDescriptor);
                if (drewScene && !drewToSurface)
                {
                    using (ManaFrameProfiler.Measure("GPU: Tone Map"))
                    {
                        if (drewEyes)
                        {
                            SetMirrorViewport(toneMapPass, size);
                        }
                        _scene!.DrawToneMap(toneMapPass);
                        if (drewEyes)
                        {
                            _api.RenderPassEncoderSetViewport(toneMapPass, 0, 0, size.X, size.Y, 0, 1);
                        }
                        DrawViews(toneMapPass, size, drewViews);
                    }
                }

                // Blur needs the finished frame, which the pass is writing: end it, copy and reduce the frame, then draw
                // the UI in a second pass. Only when something asked for blur.
                if (ManaWebGpuUiCompositor.WantsBackdrop(UiRoot))
                {
                    _api.RenderPassEncoderEnd(toneMapPass);
                    _api.RenderPassEncoderRelease(toneMapPass);
                    toneMapPass = null;
                    _ui!.CaptureBackdrop(encoder, surfaceTexture, size);

                    surfaceAttachment.LoadOp = LoadOp.Load;
                    _gpu.PassTimer.Time("Tone Map + UI", &toneMapDescriptor);
                    toneMapPass = _api.CommandEncoderBeginRenderPass(encoder, &toneMapDescriptor);
                }

                // A clean screenshot is copied here, before the UI goes on top, so the window never loses its UI. A story
                // overlay belongs in the picture and draws last, so with one the UI is left out of the frame instead.
                var leaveUiOut = false;
                if (_frameCapture is { WithoutUi: true } capture)
                {
                    if (OverlayRoot != null)
                    {
                        leaveUiOut = true;
                    }
                    else
                    {
                        _api.RenderPassEncoderEnd(toneMapPass);
                        _api.RenderPassEncoderRelease(toneMapPass);
                        toneMapPass = null;
                        copies = capture.Encode(encoder, surfaceTexture, size, _environment?.Map);

                        surfaceAttachment.LoadOp = LoadOp.Load;
                        _gpu.PassTimer.Time("Tone Map + UI", &toneMapDescriptor);
                        toneMapPass = _api.CommandEncoderBeginRenderPass(encoder, &toneMapDescriptor);
                    }
                }

                using (ManaFrameProfiler.Measure("GPU: Draw ManaUI"))
                {
                    if (UiRoot is { } root && !leaveUiOut && !_ui!.Draw(toneMapPass, root, size))
                    {
                        UiRoot = null;
                    }
                }

                if (OverlayRoot is { } overlay && size.X > 0 && size.Y > 0)
                {
                    using (ManaFrameProfiler.Measure("GPU: Draw story overlay"))
                    {
                        // The story's frame fitted to the window: it fills a capture of the same shape.
                        var fit = MathF.Min(size.X / OverlaySize.X, size.Y / OverlaySize.Y);
                        overlay.SetScale(fit);
                        overlay.UpdateLayout(new Vector2(size.X, size.Y) / fit);
                        overlay.Render();
                        if (!_overlayUi!.Draw(toneMapPass, overlay, size))
                        {
                            OverlayRoot = null;
                        }
                    }
                }

                _api.RenderPassEncoderEnd(toneMapPass);
                copies ??= _frameCapture?.Encode(encoder, surfaceTexture, size, _environment?.Map);
                _gpu.PassTimer.Resolve(encoder);

                var submitStopwatch = Stopwatch.StartNew();
                var commandBufferDescriptor = new CommandBufferDescriptor();
                commandBuffer = _api.CommandEncoderFinish(encoder, &commandBufferDescriptor);
                _api.QueueSubmit(_native.Queue, 1, &commandBuffer);
                _gpu.PassTimer.Submitted();
                var present = Stopwatch.StartNew();
                surface.Present();
                ManaFrameProfiler.Record(ManaCore.Diagnostics.ManaProfileCapture.PresentScope, present.Elapsed.TotalMilliseconds);

                // Submitted: each staging buffer now belongs to its readback.
                if (copies is { } submitted)
                {
                    copies = null;
                    _frameCapture!.Finish(submitted);
                }

                if (!_loggedFirstPresent)
                {
                    _loggedFirstPresent = true;
                    ManaConsole.WriteDiagnosticElapsed("First frame presented to the window.");
                }

                _native!.PumpCallbacks();
                LastSubmitMs = submitStopwatch.Elapsed.TotalMilliseconds;
                LastFrameTotalMs = frameStopwatch.Elapsed.TotalMilliseconds;
            }
            finally
            {
                // A frame that throws mid-encode is abandoned, never submitted: its copies settle here.
                if (copies is { } unsubmitted)
                {
                    _frameCapture!.Abandon(unsubmitted);
                }
                _gpu!.PassTimer.Abandon();
                if (commandBuffer != null)
                {
                    _api.CommandBufferRelease(commandBuffer);
                }
                if (toneMapPass != null)
                {
                    _api.RenderPassEncoderRelease(toneMapPass);
                }
                if (encoder != null)
                {
                    _api.CommandEncoderRelease(encoder);
                }
                _api.TextureViewRelease(surfaceView);
                _api.TextureRelease(surfaceTexture);
            }

            // The profiler keeps the peak, where a hitch shows.
            ManaFrameProfiler.Record("GPU: Scene Collect", LastCollectMs);
            ManaFrameProfiler.Record("GPU: Draw Meshes", LastDrawMs);
            ManaFrameProfiler.Record("GPU: Submit + Present", LastSubmitMs);
            ManaFrameProfiler.Record("GPU: ClearFrame Total", LastFrameTotalMs);
        }

        public void Dispose()
        {
            if (_disposed) return;
#if !MANA_BROWSER
            foreach (var surface in _panelSurfaces.ToArray())
            {
                surface.Dispose();
            }
#endif
            // Retire readbacks while the device is live; late native callbacks see no registered request.
            _disposed = true;
#if !MANA_BROWSER
            _resourceReport?.Dispose();
            _resourceReport = null;
#endif
            _frameCapture?.Close();
#if MANA_BROWSER
            _native?.CancelInitialization();
#endif
            _environment?.Retire();
            // Before FaultAllPending: an item that slipped through can still register a readback.
            _renderThread.Close();
            _readbackRegistry.FaultAllPending();
            HeightSampler?.Dispose();

            _meshes?.DrainDeferred(force: true);

            UiRoot = null;
            OverlayRoot = null;
            _uiSurfaces?.Dispose();
            _ui?.Dispose();
            _overlayUi?.Dispose();

#if !MANA_BROWSER
            StopXr("The app is closing.");
#endif
            ReleaseScenePipelines();
            // After every mesh and thumbnail has returned its references.
            _meshTextures?.Dispose();

            _windowSurface?.Dispose();
            _gpu?.PassTimer.Dispose();

            _native?.Dispose();
            _native = null;

            // _api stays: the native library outlives the context.
        }
    }
}
