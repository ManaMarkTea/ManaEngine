#if !MANA_BROWSER
using System.Text;
using ManaCore.Graphics;
using ManaGraphics.Code.Diagnostics;
using ManaGraphics.Code.Graphics.Resources;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using Silk.NET.Maths;
using Silk.NET.OpenXR;
using Gpu = ManaGraphics.Code.Graphics.Bindings;

namespace ManaGraphics.Code.Graphics.Xr
{
    /// <summary>Draws one eye: the scene from <paramref name="view"/> into <paramref name="colorView"/> (a
    /// <c>TextureView*</c>), submitted before it returns -- the image goes back to the runtime straight after.</summary>
    internal delegate void ManaXrEyeRenderer(int eye, ManaXrEyeView view, IManaWebGpuSceneTarget target, nint colorView);

    /// <summary>
    /// A PC VR headset through OpenXR (a Quest over Link or Air Link, or anything SteamVR drives) on wgpu's own Vulkan
    /// device (XR_KHR_vulkan_enable): <see cref="TryStart"/> finds the runtime and headset, <see cref="Attach"/> makes the
    /// session on the device and a swapchain per eye. The device must have the Vulkan extensions the runtime needs
    /// (<see cref="PrepareDeviceExtensions"/>, before it is made). Frames: <see cref="RenderFrame"/>, once a window frame.
    /// </summary>
    internal sealed unsafe class ManaXrSession : IDisposable
    {
        private const string VulkanExtension = "XR_KHR_vulkan_enable";
        private const ulong ApiVersion = 1UL << 48;

        private readonly XR _xr;
        private Instance _instance;
        private readonly ulong _systemId;
        private Session _session;
        private Space _space;
        private bool _running;
        private bool _ended;
        private Eye[] _eyes = Array.Empty<Eye>();
        private ManaWebGpuDevice? _gpu;

        private ManaXrSession(XR xr, Instance instance, ulong systemId)
        {
            _xr = xr;
            _instance = instance;
            _systemId = systemId;
        }

        /// <summary>Rendering to the headset: the session is running and its swapchains are made.</summary>
        public bool IsRunning => _running && _eyes.Length == 2;

        /// <summary>The eyes' render size, which the scene is drawn at while the session runs.</summary>
        public Vector2D<int> EyeSize { get; private set; }

        public string RuntimeName { get; private set; } = "";

        /// <summary>The controllers and hands, read each headset frame; null when the runtime gave no input.</summary>
        public ManaXrInput? Input { get; private set; }

        private bool _handTracking;

        private static bool RuntimeOffers(XR xr, string extension)
        {
            uint count = 0;
            if (xr.EnumerateInstanceExtensionProperties((byte*)null, 0, &count, null) != Result.Success || count == 0)
            {
                return false;
            }
            var properties = new ExtensionProperties[count];
            for (var i = 0; i < properties.Length; i++)
            {
                properties[i].Type = StructureType.ExtensionProperties;
            }
            fixed (ExtensionProperties* list = properties)
            {
                if (xr.EnumerateInstanceExtensionProperties((byte*)null, count, &count, list) != Result.Success)
                {
                    return false;
                }
                for (var i = 0; i < count; i++)
                {
                    if (SilkMarshal.PtrToString((nint)list[i].ExtensionName) == extension)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private bool SystemTracksHands()
        {
            var hands = new SystemHandTrackingPropertiesEXT { Type = StructureType.SystemHandTrackingPropertiesExt };
            var properties = new SystemProperties { Type = StructureType.SystemProperties, Next = &hands };
            return _xr.GetSystemProperties(_instance, _systemId, &properties) == Result.Success && hands.SupportsHandTracking != 0;
        }

        // What headset runtimes ask a Vulkan device for (Meta's and SteamVR's lists): sharing images, semaphores and
        // fences with the compositor's process. Every Windows device is made with them, so VR can start at any time.
        private const string CommonInstanceExtensions =
            "VK_KHR_surface VK_KHR_win32_surface " +
            "VK_KHR_external_memory_capabilities VK_KHR_external_semaphore_capabilities VK_KHR_external_fence_capabilities " +
            "VK_KHR_get_physical_device_properties2";
        private const string CommonDeviceExtensions =
            "VK_KHR_swapchain " +
            "VK_KHR_external_memory VK_KHR_external_memory_win32 VK_KHR_external_semaphore VK_KHR_external_semaphore_win32 " +
            "VK_KHR_external_fence VK_KHR_external_fence_win32 VK_KHR_get_memory_requirements2 VK_KHR_dedicated_allocation";

        private static readonly HashSet<string> PreparedExtensions = new(StringComparer.Ordinal);

        /// <summary>
        /// Names the Vulkan extensions the next device is made with (the patched wgpu-hal reads them): the common ones, and
        /// the runtime's own when a session was started before the device (<c>--vr</c>).
        /// </summary>
        public static void PrepareDeviceExtensions(ManaXrSession? started)
        {
            var instance = CommonInstanceExtensions;
            var device = CommonDeviceExtensions;
            if (started != null)
            {
                instance += " " + started.RuntimeInstanceExtensions;
                device += " " + started.RuntimeDeviceExtensions;
            }
            Environment.SetEnvironmentVariable("WGPU_MANA_VK_INSTANCE_EXTENSIONS", instance);
            Environment.SetEnvironmentVariable("WGPU_MANA_VK_DEVICE_EXTENSIONS", device);
            PreparedExtensions.Clear();
            PreparedExtensions.UnionWith(instance.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            PreparedExtensions.UnionWith(device.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        public string RuntimeInstanceExtensions { get; private set; } = "";

        public string RuntimeDeviceExtensions { get; private set; } = "";

        /// <summary>The runtime ended the session (it quit, or the headset went away): this one is done.</summary>
        public bool Ended => _ended;

        /// <summary>What the runtime asks for that the device was not made with: VR then needs a restart with --vr.</summary>
        public IReadOnlyList<string> MissingExtensions()
        {
            return (RuntimeInstanceExtensions + " " + RuntimeDeviceExtensions)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(name => !PreparedExtensions.Contains(name))
                .ToList();
        }

        /// <summary>The runtime and headset; null, with <paramref name="reason"/>, when either is missing.</summary>
        public static ManaXrSession? TryStart(out string reason)
        {
            reason = "";
            XR xr;
            try
            {
                xr = XR.GetApi();
            }
            catch (Exception ex)
            {
                reason = $"OpenXR loader unavailable: {ex.Message}";
                ManaConsole.WriteDiagnostic($"[XR] {reason}");
                return null;
            }

            var applicationInfo = new ApplicationInfo { ApplicationVersion = 1, EngineVersion = 1, ApiVersion = ApiVersion };
            WriteFixed(applicationInfo.ApplicationName, 128, "ManaEditor");
            WriteFixed(applicationInfo.EngineName, 128, "ManaEngine");
            // Bare-hand tracking where the runtime offers it (Quest over Link does, with hand tracking on).
            var handTracking = RuntimeOffers(xr, ManaXrInput.HandTrackingExtension);
            var extensions = stackalloc byte*[2];
            extensions[0] = (byte*)SilkMarshal.StringToPtr(VulkanExtension);
            extensions[1] = (byte*)SilkMarshal.StringToPtr(ManaXrInput.HandTrackingExtension);
            uint extensionCount = 1;
            if (handTracking)
            {
                extensionCount = 2;
            }
            Instance instance = default;
            try
            {
                var createInfo = new InstanceCreateInfo
                {
                    Type = StructureType.InstanceCreateInfo,
                    ApplicationInfo = applicationInfo,
                    EnabledExtensionCount = extensionCount,
                    EnabledExtensionNames = extensions
                };
                var created = xr.CreateInstance(&createInfo, &instance);
                if (created != Result.Success)
                {
                    reason = $"No OpenXR runtime ({created}): start Meta Horizon Link or SteamVR.";
                    ManaConsole.WriteDiagnostic($"[XR] xrCreateInstance failed ({created}): is a runtime active and does it offer {VulkanExtension}?");
                    return null;
                }
            }
            finally
            {
                SilkMarshal.Free((nint)extensions[0]);
                SilkMarshal.Free((nint)extensions[1]);
            }

            var getInfo = new SystemGetInfo { Type = StructureType.SystemGetInfo, FormFactor = FormFactor.HeadMountedDisplay };
            ulong systemId = 0;
            var system = xr.GetSystem(instance, &getInfo, &systemId);
            if (system != Result.Success)
            {
                reason = $"No headset ({system}): connect it with Link or Air Link.";
                ManaConsole.WriteDiagnostic($"[XR] {reason}");
                xr.DestroyInstance(instance);
                return null;
            }

            var session = new ManaXrSession(xr, instance, systemId);
            session._handTracking = handTracking && session.SystemTracksHands();
            ManaXr.HandTrackingAvailable = session._handTracking;
            session.RuntimeName = session.DescribeRuntime();
            session.RuntimeInstanceExtensions = session.ReadExtensionList("xrGetVulkanInstanceExtensionsKHR");
            session.RuntimeDeviceExtensions = session.ReadExtensionList("xrGetVulkanDeviceExtensionsKHR");
            ManaConsole.WriteDiagnostic($"[XR] {session.RuntimeName}; Vulkan instance extensions: {session.RuntimeInstanceExtensions}; device: {session.RuntimeDeviceExtensions}");
            return session;
        }

        /// <summary>The session on wgpu's device, and a swapchain per eye in <paramref name="format"/> (the format every
        /// tone-map pipeline is built for). False (logged) when the runtime will not take this device.</summary>
        public bool Attach(ManaXrNative native, ManaWebGpuDevice gpu, Gpu.Device* device, Gpu.TextureFormat format)
        {
            _gpu = gpu;
            if (!native.TryGetVulkanHandles(device, out var handles))
            {
                ManaConsole.WriteDiagnostic("[XR] The graphics device is not Vulkan: VR needs the Vulkan backend.");
                return false;
            }

            // The runtime insists on being asked for its requirements before a session, and says which GPU the headset is on.
            var requirements = new GraphicsRequirementsVulkanKHR { Type = StructureType.GraphicsRequirementsVulkanKhr };
            var getRequirements = (delegate* unmanaged[Cdecl]<ulong, ulong, GraphicsRequirementsVulkanKHR*, Result>)Function("xrGetVulkanGraphicsRequirementsKHR");
            Check(getRequirements(_instance.Handle, _systemId, &requirements), "xrGetVulkanGraphicsRequirementsKHR");
            var getDevice = (delegate* unmanaged[Cdecl]<ulong, ulong, nint, nint*, Result>)Function("xrGetVulkanGraphicsDeviceKHR");
            nint wanted = 0;
            Check(getDevice(_instance.Handle, _systemId, handles.Instance, &wanted), "xrGetVulkanGraphicsDeviceKHR");
            if (wanted != handles.PhysicalDevice)
            {
                ManaConsole.WriteDiagnostic("[XR] The headset is on another GPU than the one wgpu picked; the session will likely be refused.");
            }

            var binding = new GraphicsBindingVulkanKHR
            {
                Type = StructureType.GraphicsBindingVulkanKhr,
                Instance = new VkHandle(handles.Instance),
                PhysicalDevice = new VkHandle(handles.PhysicalDevice),
                Device = new VkHandle(handles.Device),
                QueueFamilyIndex = handles.QueueFamilyIndex,
                QueueIndex = handles.QueueIndex
            };
            var sessionInfo = new SessionCreateInfo { Type = StructureType.SessionCreateInfo, Next = &binding, SystemId = _systemId };
            Session session = default;
            var created = _xr.CreateSession(_instance, &sessionInfo, &session);
            if (created != Result.Success)
            {
                ManaConsole.WriteDiagnostic($"[XR] xrCreateSession failed ({created}).");
                return false;
            }
            _session = session;

            // Local space: its origin is where the head was when the session began, which the game's camera stands on.
            var spaceInfo = new ReferenceSpaceCreateInfo
            {
                Type = StructureType.ReferenceSpaceCreateInfo,
                ReferenceSpaceType = ReferenceSpaceType.Local,
                PoseInReferenceSpace = new Posef { Orientation = new Quaternionf(0, 0, 0, 1) }
            };
            Space space = default;
            Check(_xr.CreateReferenceSpace(_session, &spaceInfo, &space), "xrCreateReferenceSpace");
            _space = space;

            // Controllers and hands: VR without them still shows, so a failure here only costs the input.
            try
            {
                Input = new ManaXrInput(_xr, _instance, _session, _handTracking);
            }
            catch (Exception ex)
            {
                ManaConsole.WriteDiagnostic($"[XR] No controller input: {ex.Message}");
            }

            var vulkanFormat = VulkanFormat(format);
            if (!OffersFormat(vulkanFormat))
            {
                ManaConsole.WriteDiagnostic($"[XR] The runtime has no {format} swapchain; VR is off.");
                return false;
            }

            uint viewCount = 0;
            Check(_xr.EnumerateViewConfigurationView(_instance, _systemId, ViewConfigurationType.PrimaryStereo, 0, &viewCount, null), "xrEnumerateViewConfigurationViews");
            var configurations = new ViewConfigurationView[viewCount];
            for (var i = 0; i < configurations.Length; i++)
            {
                configurations[i].Type = StructureType.ViewConfigurationView;
            }
            fixed (ViewConfigurationView* views = configurations)
            {
                Check(_xr.EnumerateViewConfigurationView(_instance, _systemId, ViewConfigurationType.PrimaryStereo, viewCount, &viewCount, views), "xrEnumerateViewConfigurationViews");
            }
            if (viewCount != 2)
            {
                ManaConsole.WriteDiagnostic($"[XR] Expected two views, got {viewCount}; VR is off.");
                return false;
            }

            // Both eyes at the same size: one scene target size between them, so nothing reallocates mid-frame.
            var width = (int)Math.Max(configurations[0].RecommendedImageRectWidth, configurations[1].RecommendedImageRectWidth);
            var height = (int)Math.Max(configurations[0].RecommendedImageRectHeight, configurations[1].RecommendedImageRectHeight);
            var scale = ResolutionScale();
            width = Math.Max(16, (int)(width * scale));
            height = Math.Max(16, (int)(height * scale));
            EyeSize = new Vector2D<int>(width, height);
            _eyes = new[]
            {
                new Eye(this, native, gpu, device, vulkanFormat, format, width, height),
                new Eye(this, native, gpu, device, vulkanFormat, format, width, height)
            };
            ManaConsole.WriteDiagnostic($"[XR] Session made: eyes {width}x{height} ({format}); waiting for the headset to be ready.");
            return true;
        }

        /// <summary>
        /// One headset frame: waits for the runtime's slot (this paces the app in VR), then draws both eyes through
        /// <paramref name="renderEye"/> and hands them to the compositor. False when nothing was drawn (not running, or the
        /// runtime said not to), so the window draws the scene itself.
        /// </summary>
        public bool RenderFrame(ManaXrEyeRenderer renderEye)
        {
            PollEvents();
            if (!IsRunning)
            {
                // No headset frame to wait on: keep an idle session from spinning a core.
                Thread.Sleep(5);
                return false;
            }

            var waitInfo = new FrameWaitInfo { Type = StructureType.FrameWaitInfo };
            var frameState = new FrameState { Type = StructureType.FrameState };
            if (!Ok(_xr.WaitFrame(_session, &waitInfo, &frameState), "xrWaitFrame"))
            {
                return false;
            }
            var beginInfo = new FrameBeginInfo { Type = StructureType.FrameBeginInfo };
            if (!Ok(_xr.BeginFrame(_session, &beginInfo), "xrBeginFrame"))
            {
                return false;
            }
            // Controllers and hands where they will be when this frame is shown, before the eyes draw them.
            Input?.Update(_space, frameState.PredictedDisplayTime);

            var views = stackalloc View[2];
            var projectionViews = stackalloc CompositionLayerProjectionView[2];
            var layer = new CompositionLayerProjection { Type = StructureType.CompositionLayerProjection, Space = _space, ViewCount = 2, Views = projectionViews };
            var layerHeader = (CompositionLayerBaseHeader*)&layer;
            var layerCount = 0u;
            var drew = false;
            if (frameState.ShouldRender != 0 && LocateViews(frameState.PredictedDisplayTime, views))
            {
                drew = true;
                for (var i = 0; i < 2; i++)
                {
                    var eye = _eyes[i];
                    var view = views[i];
                    var image = eye.Acquire();
                    try
                    {
                        renderEye(i, ToEyeView(view), eye, (nint)eye.Views[image]);
                    }
                    finally
                    {
                        eye.Release();
                    }
                    projectionViews[i] = new CompositionLayerProjectionView
                    {
                        Type = StructureType.CompositionLayerProjectionView,
                        Pose = view.Pose,
                        Fov = view.Fov,
                        SubImage = new SwapchainSubImage
                        {
                            Swapchain = eye.Swapchain,
                            ImageRect = new Rect2Di(new Offset2Di(0, 0), new Extent2Di(EyeSize.X, EyeSize.Y)),
                            ImageArrayIndex = 0
                        }
                    };
                }
                layerCount = 1;
            }

            var endInfo = new FrameEndInfo
            {
                Type = StructureType.FrameEndInfo,
                DisplayTime = frameState.PredictedDisplayTime,
                EnvironmentBlendMode = EnvironmentBlendMode.Opaque,
                LayerCount = layerCount,
                Layers = &layerHeader
            };
            Ok(_xr.EndFrame(_session, &endInfo), "xrEndFrame");
            return drew;
        }

        private bool LocateViews(long displayTime, View* views)
        {
            var locateInfo = new ViewLocateInfo
            {
                Type = StructureType.ViewLocateInfo,
                ViewConfigurationType = ViewConfigurationType.PrimaryStereo,
                DisplayTime = displayTime,
                Space = _space
            };
            var state = new ViewState { Type = StructureType.ViewState };
            views[0] = new View { Type = StructureType.View };
            views[1] = new View { Type = StructureType.View };
            uint count = 0;
            if (!Ok(_xr.LocateView(_session, &locateInfo, &state, 2, &count, views), "xrLocateViews") || count != 2)
            {
                return false;
            }
            // Without a tracked head there is nothing to draw from; a lost position alone still draws (it holds still).
            return (state.ViewStateFlags & ViewStateFlags.OrientationValidBit) != 0;
        }

        private static ManaXrEyeView ToEyeView(View view)
        {
            var pose = view.Pose;
            return new ManaXrEyeView(
                new System.Numerics.Quaternion(pose.Orientation.X, pose.Orientation.Y, pose.Orientation.Z, pose.Orientation.W),
                new System.Numerics.Vector3(pose.Position.X, pose.Position.Y, pose.Position.Z),
                view.Fov.AngleLeft, view.Fov.AngleRight, view.Fov.AngleUp, view.Fov.AngleDown);
        }

        private void PollEvents()
        {
            if (_ended || _session.Handle == 0)
            {
                return;
            }
            var buffer = new EventDataBuffer { Type = StructureType.EventDataBuffer };
            while (_xr.PollEvent(_instance, &buffer) == Result.Success)
            {
                if (buffer.Type == StructureType.EventDataSessionStateChanged)
                {
                    var changed = (EventDataSessionStateChanged*)&buffer;
                    OnSessionState(changed->State);
                }
                else if (buffer.Type == StructureType.EventDataInstanceLossPending)
                {
                    ManaConsole.WriteDiagnostic("[XR] The runtime is going away; VR is off.");
                    _running = false;
                    _ended = true;
                }
                buffer = new EventDataBuffer { Type = StructureType.EventDataBuffer };
            }
        }

        private void OnSessionState(SessionState state)
        {
            ManaConsole.WriteDiagnostic($"[XR] Session {state}.");
            switch (state)
            {
                case SessionState.Ready:
                {
                    var beginInfo = new SessionBeginInfo { Type = StructureType.SessionBeginInfo, PrimaryViewConfigurationType = ViewConfigurationType.PrimaryStereo };
                    _running = Ok(_xr.BeginSession(_session, &beginInfo), "xrBeginSession");
                    break;
                }
                case SessionState.Stopping:
                    _running = false;
                    Ok(_xr.EndSession(_session), "xrEndSession");
                    break;
                case SessionState.Exiting:
                case SessionState.LossPending:
                    _running = false;
                    _ended = true;
                    break;
            }
        }

        private bool OffersFormat(long format)
        {
            uint count = 0;
            Check(_xr.EnumerateSwapchainFormats(_session, 0, &count, (long*)null), "xrEnumerateSwapchainFormats");
            var formats = new long[count];
            fixed (long* list = formats)
            {
                Check(_xr.EnumerateSwapchainFormats(_session, count, &count, list), "xrEnumerateSwapchainFormats");
            }
            return Array.IndexOf(formats, format) >= 0;
        }

        // The Vulkan format of each surface format the tone map can be built for.
        private static long VulkanFormat(Gpu.TextureFormat format)
        {
            switch (format)
            {
                case Gpu.TextureFormat.BGRA8UnormSrgb:
                    return 50;
                case Gpu.TextureFormat.RGBA8UnormSrgb:
                    return 43;
                case Gpu.TextureFormat.BGRA8Unorm:
                    return 44;
                case Gpu.TextureFormat.RGBA8Unorm:
                    return 37;
                default:
                    return 0;
            }
        }

        /// <summary>MANA_VR_SCALE: the share of the runtime's recommended size each eye renders at (0.5..2, 1 by default).</summary>
        private static float ResolutionScale()
        {
            if (float.TryParse(Environment.GetEnvironmentVariable("MANA_VR_SCALE"), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var scale))
            {
                return Math.Clamp(scale, 0.5f, 2.0f);
            }
            return 1.0f;
        }

        private string DescribeRuntime()
        {
            var properties = new InstanceProperties { Type = StructureType.InstanceProperties };
            if (_xr.GetInstanceProperties(_instance, &properties) != Result.Success)
            {
                return "OpenXR runtime";
            }
            var name = SilkMarshal.PtrToString((nint)properties.RuntimeName) ?? "OpenXR runtime";
            var version = properties.RuntimeVersion;
            return $"{name} {version >> 48}.{(version >> 32) & 0xffff}.{version & 0xffffffff}";
        }

        private string ReadExtensionList(string function)
        {
            var read = (delegate* unmanaged[Cdecl]<ulong, ulong, uint, uint*, byte*, Result>)Function(function);
            uint size = 0;
            Check(read(_instance.Handle, _systemId, 0, &size, null), function);
            var buffer = new byte[size];
            fixed (byte* text = buffer)
            {
                Check(read(_instance.Handle, _systemId, size, &size, text), function);
            }
            return Encoding.UTF8.GetString(buffer).TrimEnd('\0');
        }

        private void* Function(string name)
        {
            PfnVoidFunction function = default;
            Check(_xr.GetInstanceProcAddr(_instance, name, &function), $"xrGetInstanceProcAddr({name})");
            return (void*)function.Handle;
        }

        internal static void WriteFixed(byte* target, int capacity, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var count = Math.Min(bytes.Length, capacity - 1);
            for (var i = 0; i < count; i++)
            {
                target[i] = bytes[i];
            }
            target[count] = 0;
        }

        private static void Check(Result result, string call)
        {
            if (result != Result.Success)
            {
                throw new InvalidOperationException($"{call} failed: {result}");
            }
        }

        // Success codes other than Success (frame discarded, session not focused) are not failures.
        private static bool Ok(Result result, string call)
        {
            if ((int)result >= 0)
            {
                return true;
            }
            ManaConsole.WriteDiagnostic($"[XR] {call} failed: {result}");
            return false;
        }

        public void Dispose()
        {
            Input?.Dispose();
            Input = null;
            foreach (var eye in _eyes)
            {
                eye.Dispose();
            }
            _eyes = Array.Empty<Eye>();
            if (_space.Handle != 0)
            {
                _xr.DestroySpace(_space);
                _space = default;
            }
            if (_session.Handle != 0)
            {
                if (_running)
                {
                    _xr.EndSession(_session);
                    _running = false;
                }
                _xr.DestroySession(_session);
                _session = default;
            }
            if (_instance.Handle != 0)
            {
                _xr.DestroyInstance(_instance);
                _instance = default;
            }
        }

        /// <summary>One eye's swapchain, its images as wgpu textures, and the depth targets the scene draws against.</summary>
        private sealed class Eye : IManaWebGpuSceneTarget, IDisposable
        {
            private readonly ManaXrSession _owner;
            private readonly Gpu.WebGPU _api;
            private readonly Gpu.Texture*[] _textures;
            private readonly ManaWebGpuDepthTarget _depth;
            private readonly ManaWebGpuDepthTarget _handleDepth;

            public Eye(ManaXrSession owner, ManaXrNative native, ManaWebGpuDevice gpu, Gpu.Device* device, long vulkanFormat,
                Gpu.TextureFormat format, int width, int height)
            {
                _owner = owner;
                _api = gpu.Api;
                Size = new Vector2D<int>(width, height);
                var createInfo = new SwapchainCreateInfo
                {
                    Type = StructureType.SwapchainCreateInfo,
                    UsageFlags = SwapchainUsageFlags.ColorAttachmentBit | SwapchainUsageFlags.SampledBit,
                    Format = vulkanFormat,
                    SampleCount = 1,
                    Width = (uint)width,
                    Height = (uint)height,
                    FaceCount = 1,
                    ArraySize = 1,
                    MipCount = 1
                };
                Swapchain swapchain = default;
                Check(owner._xr.CreateSwapchain(owner._session, &createInfo, &swapchain), "xrCreateSwapchain");
                Swapchain = swapchain;

                uint count = 0;
                Check(owner._xr.EnumerateSwapchainImages(Swapchain, 0, &count, (SwapchainImageBaseHeader*)null), "xrEnumerateSwapchainImages");
                var images = new SwapchainImageVulkanKHR[count];
                for (var i = 0; i < images.Length; i++)
                {
                    images[i].Type = StructureType.SwapchainImageVulkanKhr;
                }
                fixed (SwapchainImageVulkanKHR* list = images)
                {
                    Check(owner._xr.EnumerateSwapchainImages(Swapchain, count, &count, (SwapchainImageBaseHeader*)list), "xrEnumerateSwapchainImages");
                }

                _textures = new Gpu.Texture*[count];
                Views = new Gpu.TextureView*[count];
                for (var i = 0; i < count; i++)
                {
                    var descriptor = new Gpu.TextureDescriptor
                    {
                        Usage = Gpu.TextureUsage.RenderAttachment,
                        Dimension = Gpu.TextureDimension.Dimension2D,
                        Size = new Gpu.Extent3D((uint)width, (uint)height, 1),
                        Format = format,
                        MipLevelCount = 1,
                        SampleCount = 1
                    };
                    _textures[i] = native.CreateTextureFromVulkanImage(device, images[i].Image, &descriptor);
                    if (_textures[i] == null)
                    {
                        throw new InvalidOperationException("wgpu would not wrap an OpenXR swapchain image.");
                    }
                    var viewDescriptor = new Gpu.TextureViewDescriptor
                    {
                        Format = format,
                        Dimension = Gpu.TextureViewDimension.Dimension2D,
                        MipLevelCount = 1,
                        ArrayLayerCount = 1,
                        Aspect = Gpu.TextureAspect.All
                    };
                    Views[i] = _api.TextureCreateView(_textures[i], &viewDescriptor);
                }
                _depth = new ManaWebGpuDepthTarget(gpu, (uint)width, (uint)height, "xr eye depth");
                _handleDepth = new ManaWebGpuDepthTarget(gpu, (uint)width, (uint)height, "xr eye handle depth");
            }

            public Swapchain Swapchain { get; private set; }

            public Gpu.TextureView*[] Views { get; }

            public Vector2D<int> Size { get; }

            public Gpu.TextureView* Depth => _depth.View;

            public Gpu.TextureView* HandleDepth => _handleDepth.View;

            /// <summary>The image to draw into this frame, once the compositor is done reading it.</summary>
            public int Acquire()
            {
                var acquireInfo = new SwapchainImageAcquireInfo { Type = StructureType.SwapchainImageAcquireInfo };
                uint index = 0;
                Check(_owner._xr.AcquireSwapchainImage(Swapchain, &acquireInfo, &index), "xrAcquireSwapchainImage");
                var waitInfo = new SwapchainImageWaitInfo { Type = StructureType.SwapchainImageWaitInfo, Timeout = long.MaxValue };
                Check(_owner._xr.WaitSwapchainImage(Swapchain, &waitInfo), "xrWaitSwapchainImage");
                return (int)index;
            }

            public void Release()
            {
                var releaseInfo = new SwapchainImageReleaseInfo { Type = StructureType.SwapchainImageReleaseInfo };
                Ok(_owner._xr.ReleaseSwapchainImage(Swapchain, &releaseInfo), "xrReleaseSwapchainImage");
            }

            public void Dispose()
            {
                for (var i = 0; i < _textures.Length; i++)
                {
                    if (Views[i] != null)
                    {
                        _api.TextureViewRelease(Views[i]);
                        Views[i] = null;
                    }
                    if (_textures[i] != null)
                    {
                        _api.TextureRelease(_textures[i]);
                        _textures[i] = null;
                    }
                }
                _depth.Dispose();
                _handleDepth.Dispose();
                if (Swapchain.Handle != 0)
                {
                    _owner._xr.DestroySwapchain(Swapchain);
                    Swapchain = default;
                }
            }
        }
    }
}
#endif
