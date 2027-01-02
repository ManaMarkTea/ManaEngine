using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ManaGraphics.Code.Diagnostics;
using ManaGraphics.Code.Graphics.Bindings;
#if !MANA_BROWSER
#else
using ManaGraphics.Code.Graphics.Browser;
#endif
using Silk.NET.Windowing;

namespace ManaGraphics.Code.Graphics
{
    internal sealed class ManaWebGpuDeviceLostException(string message) : InvalidOperationException(message);

    /// <summary>
    /// The native WebGPU handles: instance, the window's surface, adapter, device and queue, made in that order and
    /// released in reverse. On desktop the adapter and device arrive synchronously in the constructor; in the browser they
    /// are promises, awaited by <see cref="CompleteAsync"/>. Borrows the API wrapper, which outlives every device.
    /// </summary>
    // Not unsafe at class level: the browser's bring-up awaits, so pointer members are marked unsafe one by one.
    internal sealed class ManaWebGpuNativeDevice : IDisposable
    {
        private readonly WebGPU _api;
        public void ThrowIfLost()
        {
#if !MANA_BROWSER
            if (_loss is { } message)
            {
                throw new ManaWebGpuDeviceLostException(message);
            }
#endif
        }
#if !MANA_BROWSER
        private volatile string? _loss;
        // Native callbacks may outlive a request or a device. Never dereference a retired GCHandle.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, ManaWebGpuNativeDevice> Live = new();
        private static int _nextToken;
        private nint _token;
        private string? _requestFailure;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe void OnLost(Device** device, DeviceLostReason reason, StringView message, void* userdata, void* unused)
        {
            if (Live.TryGetValue((nint)userdata, out var owner))
            {
                owner._loss = $"WebGPU device lost ({owner.InstanceBackend}, {reason}): {message}";
            }
        }
#endif

        public unsafe ManaWebGpuNativeDevice(WebGPU api, IWindow window, string? requestedBackend)
        {
            _api = api;
            try
            {
                ManaConsole.WriteDiagnostic("Creating WebGPU instance.");
#if MANA_BROWSER
                // A real null pointer: a pointer to a zeroed descriptor hangs Emscripten's wgpuCreateInstance.
                Instance = api.CreateInstance((InstanceDescriptor*)null);
#else
                ManaWgpuNativeTrace.EnableIfRequested();
                InstanceBackend = ParseInstanceBackend(requestedBackend);
                var instanceExtras = new InstanceExtras
                {
                    Chain = new ChainedStruct { SType = (SType)NativeSType.InstanceExtras },
                    Backends = InstanceBackend
                };
                var instanceDescriptor = new InstanceDescriptor { NextInChain = &instanceExtras.Chain };
                Instance = api.CreateInstance(&instanceDescriptor);
#endif
                if (Instance == null)
                {
                    throw new InvalidOperationException("Failed to create WebGPU instance.");
                }

                ManaConsole.WriteDiagnostic("Creating WebGPU surface.");
#if MANA_BROWSER
                Surface = ManaBrowserWebGpuSurface.CreateFromCanvas(window, api, Instance);
#else
                Surface = ManaWebGpuNativeHost.Current is { } host
                    ? host.CreateSurface(api, Instance)
                    : ManaWebGpuSurfaceSource.Create(window, api, Instance);
#endif
                if (Surface == null)
                {
                    throw new InvalidOperationException("Failed to create WebGPU surface.");
                }

#if !MANA_BROWSER
                ManaConsole.WriteDiagnosticElapsed("Requesting WebGPU adapter.");
                RequestAdapter();
                ManaConsole.WriteDiagnosticElapsed("Adapter granted; requesting WebGPU device.");
                RequestDevice();
                ManaConsole.WriteDiagnosticElapsed("Device granted.");
                CompleteDevice();
                DescribeAdapter();
#endif
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public unsafe Instance* Instance { get; private set; }
        public unsafe Surface* Surface { get; private set; }
        public unsafe Adapter* Adapter { get; private set; }
        public unsafe Device* Device { get; private set; }
        public unsafe Queue* Queue { get; private set; }

        /// <summary>The device samples BC1-BC7 blocks, so DDS textures upload as they are stored.</summary>
        public bool SupportsBlockCompression { get; private set; }

        /// <summary>The GPU can say how long a pass took (<see cref="Resources.ManaWebGpuPassTimer"/>).</summary>
        public bool SupportsTimestamps { get; private set; }

        /// <summary>Room for the point-light shadow map: one sampled texture a fragment shader more than WebGPU's default 16.</summary>
        public bool SupportsPointShadows { get; private set; }

#if !MANA_BROWSER
        public InstanceBackend InstanceBackend { get; }
#endif

        /// <summary>The window surface's preferred format, as the sRGB variant everything renders through.</summary>
#if !MANA_BROWSER
        /// <summary>Lets go of the surface and makes a new one on the platform's current view (see <see cref="ManaWebGpuNativeHost.SurfaceGeneration"/>).</summary>
        public unsafe Surface* ReplaceSurface()
        {
            if (ManaWebGpuNativeHost.Current is not { } host)
            {
                return Surface;
            }
            if (Surface != null)
            {
                _api.SurfaceRelease(Surface);
            }
            Surface = host.CreateSurface(_api, Instance);
            return Surface;
        }
#endif

        public unsafe TextureFormat PreferredSurfaceFormat()
        {
            var format = ManaWebGpuSurfaceSource.PreferredFormat(_api, Surface, Adapter);
#if MANA_BROWSER
            // The canvas is configured with the sRGB view format, matching desktop's sRGB surface.
            format = format switch
            {
                TextureFormat.BGRA8Unorm => TextureFormat.BGRA8UnormSrgb,
                TextureFormat.RGBA8Unorm => TextureFormat.RGBA8UnormSrgb,
                _ => format
            };
#endif
            return format;
        }

        /// <summary>Runs pending GPU callbacks (readbacks, which fire only from here) after letting the device poll.</summary>
        public unsafe void PumpCallbacks()
        {
            ThrowIfLost();
#if !MANA_BROWSER
            _api.DevicePoll(Device, false, null);
#endif
            _api.InstanceProcessEvents(Instance);
            ThrowIfLost();
        }

        private unsafe void CompleteDevice()
        {
            Queue = _api.DeviceGetQueue(Device);
        }

#if !MANA_BROWSER
        // Native callbacks are static [UnmanagedCallersOnly] methods, never delegates: iOS's ahead-of-time code cannot make
        // a native entry point for a delegate. The handle is freed once the callback has run (events pumped until it has).
        private unsafe void RequestAdapter()
        {
            var options = new RequestAdapterOptions
            {
                CompatibleSurface = Surface,
                PowerPreference = PowerPreference.HighPerformance
            };
            // MANA_GPU=integrated: a computer with two draws with its built-in one, to see and measure what a weak one will.
            if (Environment.GetEnvironmentVariable("MANA_GPU") == "integrated")
            {
                options.PowerPreference = PowerPreference.LowPower;
            }

            var self = GCHandle.Alloc(this);
            try
            {
                var callback = new RequestAdapterCallbackInfo
                {
                    Mode = CallbackMode.AllowProcessEvents,
                    Callback = &OnRequestAdapter,
                    Userdata1 = (void*)GCHandle.ToIntPtr(self)
                };
                _requestDone = false;
                _api.InstanceRequestAdapter(Instance, &options, callback);
                WaitForRequest();
            }
            finally
            {
                self.Free();
            }
            if (Adapter == null)
            {
                throw new InvalidOperationException($"Failed to request WebGPU adapter. {_requestFailure}");
            }
        }

        private unsafe void RequestDevice()
        {
            var descriptor = new DeviceDescriptor();
            var features = stackalloc FeatureName[2];
            var featureCount = 0;
            // MANA_NO_BC=1 decodes DDS to RGBA as a device without BC would: what a benchmark compares against.
            var blockCompression = _api.AdapterHasFeature(Adapter, FeatureName.TextureCompressionBC) && Environment.GetEnvironmentVariable("MANA_NO_BC") != "1";
            if (blockCompression)
            {
                features[featureCount++] = FeatureName.TextureCompressionBC;
            }
            var timestamps = _api.AdapterHasFeature(Adapter, FeatureName.TimestampQuery);
            if (timestamps)
            {
                features[featureCount++] = FeatureName.TimestampQuery;
            }
            descriptor.RequiredFeatureCount = (nuint)featureCount;
            descriptor.RequiredFeatures = features;
            // The PBR shader binds the default limit's 16 textures already; ask for what the adapter has when it is more.
#if !MANA_BROWSER
            var required = new Limits();
            var supported = new Limits();
            if (_api.AdapterGetLimits(Adapter, &supported) == Status.Success && supported.MaxSampledTexturesPerShaderStage >= 17)
            {
                required = supported;
                descriptor.RequiredLimits = &required;
            }
#endif
            _token = Interlocked.Increment(ref _nextToken);
            Live[_token] = this;
            descriptor.DeviceLostCallbackInfo = new DeviceLostCallbackInfo
            {
                Mode = CallbackMode.AllowSpontaneous,
                Callback = &OnLost,
                Userdata1 = (void*)_token
            };
            descriptor.UncapturedErrorCallbackInfo = new UncapturedErrorCallbackInfo { Callback = &OnError };
            var self = GCHandle.Alloc(this);
            try
            {
                var callback = new RequestDeviceCallbackInfo
                {
                    Mode = CallbackMode.AllowProcessEvents,
                    Callback = &OnRequestDevice,
                    Userdata1 = (void*)GCHandle.ToIntPtr(self)
                };
                _requestDone = false;
                _api.AdapterRequestDevice(Adapter, &descriptor, callback);
                WaitForRequest();
            }
            finally
            {
                self.Free();
            }
            if (Device == null)
            {
                throw new InvalidOperationException($"Failed to request WebGPU device. {_requestFailure}");
            }
            SupportsBlockCompression = blockCompression;
            SupportsTimestamps = timestamps;
            SupportsPointShadows = descriptor.RequiredLimits != null;
        }

        private bool _requestDone;

        private unsafe void WaitForRequest()
        {
            // wgpu-native answers at once; the events only have to be pumped for the callback to run.
            for (var attempt = 0; !_requestDone && attempt < 1000; attempt++)
            {
                _api.InstanceProcessEvents(Instance);
                if (!_requestDone)
                {
                    Thread.Sleep(1);
                }
            }
        }

#if !MANA_BROWSER
        // The GPU in words, for the editor's status bar: its name, the API it is driven through, and what kind it is.
        private unsafe void DescribeAdapter()
        {
            var properties = new AdapterInfo();
            _api.AdapterGetInfo(Adapter, &properties);
            var name = properties.Device.ToString();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "unknown GPU";
            }
            _api.AdapterInfoFreeMembers(properties);
            var kind = properties.AdapterType switch
            {
                AdapterType.DiscreteGPU => "discrete",
                AdapterType.IntegratedGPU => "integrated",
                AdapterType.CPU => "software, drawn on the CPU",
                _ => "unknown kind"
            };
            ManaCore.Diagnostics.ManaGpuInfo.Description = $"{name.Trim()} ({properties.BackendType}, {kind})";
            // A scripted run draws the same whatever it runs on, and a phone has its own profile.
            if (!ManaWebGpuDevice.DrawUnseen && !ManaWebGpuDevice.UseMobileRendering)
            {
                ManaCore.Graphics.ManaQuality.StartFor(ManaCore.Diagnostics.ManaGpuInfo.Description);
            }
        }
#endif

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe void OnRequestAdapter(RequestAdapterStatus status, Adapter* adapter, StringView message, void* userdata, void* unused)
        {
            var self = (ManaWebGpuNativeDevice)GCHandle.FromIntPtr((nint)userdata).Target!;
            self._requestDone = true;
            if (status == RequestAdapterStatus.Success)
            {
                self.Adapter = adapter;
                return;
            }
            self._requestFailure = $"{status} {message}";
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe void OnRequestDevice(RequestDeviceStatus status, Device* device, StringView message, void* userdata, void* unused)
        {
            var self = (ManaWebGpuNativeDevice)GCHandle.FromIntPtr((nint)userdata).Target!;
            self._requestDone = true;
            if (status == RequestDeviceStatus.Success)
            {
                self.Device = device;
                return;
            }
            self._requestFailure = $"{status} {message}";
        }


        private static InstanceBackend ParseInstanceBackend(string? requestedBackend)
        {
            if (!string.IsNullOrWhiteSpace(requestedBackend))
            {
                return requestedBackend.Trim().ToLowerInvariant() switch
                {
                    "d3d12" or "dx12" => InstanceBackend.DX12,
                    "metal" => InstanceBackend.Metal,
                    "vulkan" or "vk" => InstanceBackend.Vulkan,
                    "opengl" or "gl" => throw new ArgumentException("OpenGL support has been removed. Choose Vulkan, Metal or Direct3D."),
                    "all" => InstanceBackend.All,
                    "primary" => InstanceBackend.Primary,
                    "secondary" => InstanceBackend.Secondary,
                    _ => InstanceBackend.Primary
                };
            }

            // Every Apple platform has only Metal: a Vulkan instance cannot make a surface on the phone's CAMetalLayer.
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) || OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst())
            {
                return InstanceBackend.Metal;
            }

            return InstanceBackend.Vulkan;
        }
#else
        // The browser's adapter and device come through the same native requests as desktop's, answered when the
        // page's promises settle (AllowSpontaneous) while this awaits. The userdata is a request ID: a result that comes
        // after this device was cancelled finds no request, and the callback releases it.
        private TaskCompletionSource<bool>? _adapterRequest;
        private TaskCompletionSource<bool>? _deviceRequest;
        private int _adapterRequestId;
        private int _deviceRequestId;
        private bool _cancelled;

        /// <summary>
        /// Requests the adapter and device, then runs <paramref name="ready"/>. On failure or cancellation runs
        /// <paramref name="failed"/> and rethrows.
        /// </summary>
        public async Task CompleteAsync(Action ready, Action failed)
        {
            try
            {
                ThrowIfCancelled();
                _adapterRequest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _adapterRequestId = ManaWebGpuInitializationRequests.Register(OnAdapterResult);
                StartAdapterRequest(_adapterRequestId);
                await _adapterRequest.Task;
                ThrowIfCancelled();

                _deviceRequest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _deviceRequestId = ManaWebGpuInitializationRequests.Register(OnDeviceResult);
                StartDeviceRequest(_deviceRequestId);
                await _deviceRequest.Task;
                ThrowIfCancelled();

                CompleteDevice();
                ready();
            }
            catch
            {
                failed();
                throw;
            }
            finally
            {
                EndRequests();
            }
        }

        /// <summary>Stops a pending bring-up: late results find no request and are released.</summary>
        public void CancelInitialization()
        {
            _cancelled = true;
            EndRequests();
        }

        private unsafe void StartAdapterRequest(int requestId)
        {
            var options = new RequestAdapterOptions
            {
                CompatibleSurface = Surface,
                PowerPreference = PowerPreference.HighPerformance
            };
            var callback = new RequestAdapterCallbackInfo
            {
                Mode = CallbackMode.AllowSpontaneous,
                Callback = &OnBrowserAdapter,
                Userdata1 = (void*)(nint)requestId
            };
            _api.InstanceRequestAdapter(Instance, &options, callback);
        }

        // As desktop asks: BC blocks and the adapter's own limits (room for point shadows) where it has them.
        private unsafe void StartDeviceRequest(int requestId)
        {
            var descriptor = new DeviceDescriptor();
            var blockCompression = FeatureName.TextureCompressionBC;
            if (_api.AdapterHasFeature(Adapter, blockCompression))
            {
                descriptor.RequiredFeatureCount = 1;
                descriptor.RequiredFeatures = &blockCompression;
            }
            var required = new Limits();
            if (_api.AdapterGetLimits(Adapter, &required) == Status.Success && required.MaxSampledTexturesPerShaderStage >= 17)
            {
                descriptor.RequiredLimits = &required;
            }
            descriptor.UncapturedErrorCallbackInfo = new UncapturedErrorCallbackInfo { Callback = &OnError };
            var callback = new RequestDeviceCallbackInfo
            {
                Mode = CallbackMode.AllowSpontaneous,
                Callback = &OnBrowserDevice,
                Userdata1 = (void*)(nint)requestId
            };
            SupportsBlockCompression = descriptor.RequiredFeatureCount > 0;
            SupportsPointShadows = descriptor.RequiredLimits != null;
            _api.AdapterRequestDevice(Adapter, &descriptor, callback);
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe void OnBrowserAdapter(RequestAdapterStatus status, Adapter* adapter, StringView message, void* userdata, void* unused)
        {
            if (status != RequestAdapterStatus.Success)
            {
                ManaConsole.WriteDiagnostic($"[WebGPU] Adapter request failed: {status} {message}");
                adapter = null;
            }
            if (!ManaWebGpuInitializationRequests.Complete((int)(nint)userdata, (nint)adapter) && adapter != null)
            {
                WebGPU.GetApi().AdapterRelease(adapter);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe void OnBrowserDevice(RequestDeviceStatus status, Device* device, StringView message, void* userdata, void* unused)
        {
            if (status != RequestDeviceStatus.Success)
            {
                ManaConsole.WriteDiagnostic($"[WebGPU] Device request failed: {status} {message}");
                device = null;
            }
            if (!ManaWebGpuInitializationRequests.Complete((int)(nint)userdata, (nint)device) && device != null)
            {
                WebGPU.GetApi().DeviceRelease(device);
            }
        }

        private void ThrowIfCancelled()
        {
            if (_cancelled)
            {
                throw new ObjectDisposedException(nameof(ManaWebGpuContext));
            }
        }

        private void EndRequests()
        {
            ManaWebGpuInitializationRequests.Cancel(_adapterRequestId);
            ManaWebGpuInitializationRequests.Cancel(_deviceRequestId);
            _adapterRequestId = 0;
            _deviceRequestId = 0;
            _adapterRequest?.TrySetCanceled();
            _deviceRequest?.TrySetCanceled();
        }

        // The browser says no more than the maker and the family, unless it trusts the page; WebGL's name for the card
        // is fuller, and is used when it is the same maker's.
        private unsafe void DescribeAdapter()
        {
            var properties = new AdapterInfo();
            _api.AdapterGetInfo(Adapter, &properties);
            string[] words = [properties.Vendor.ToString(), properties.Architecture.ToString(), properties.Device.ToString(), properties.Description.ToString()];
            var software = properties.AdapterType == AdapterType.CPU;
            _api.AdapterInfoFreeMembers(properties);
            var name = string.Join(" ", words.Where(word => !string.IsNullOrWhiteSpace(word)));
            if (software)
            {
                name += " (software fallback)";
            }
            name = Browser.ManaBrowserInterop.NameGpu(name, words[0]);
            ManaCore.Diagnostics.ManaGpuInfo.Description = name;
            ManaConsole.WriteDiagnostic($"[WebGPU] adapter: {name}");
            if (!ManaWebGpuDevice.UseMobileRendering)
            {
                ManaCore.Graphics.ManaQuality.StartFor(name);
            }
        }

        private unsafe bool OnAdapterResult(nint adapter)
        {
            if (_cancelled)
            {
                return false;
            }
            if (adapter == 0)
            {
                _adapterRequest?.TrySetException(new InvalidOperationException("WebGPU adapter request failed (see the console)."));
                return true;
            }

            Adapter = (Adapter*)adapter;
            DescribeAdapter();
            _adapterRequest?.TrySetResult(true);
            return true;
        }

        private unsafe bool OnDeviceResult(nint device)
        {
            if (_cancelled)
            {
                return false;
            }
            if (device == 0)
            {
                _deviceRequest?.TrySetException(new InvalidOperationException("WebGPU device request failed (see the console)."));
                return true;
            }

            Device = (Device*)device;
            _deviceRequest?.TrySetResult(true);
            return true;
        }
#endif

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe void OnError(Device** device, ErrorType type, StringView message, void* userdata, void* unused)
        {
            ManaConsole.WriteDiagnostic($"[WebGPU] {type}: {message}");
        }

        public unsafe void Dispose()
        {
#if MANA_BROWSER
            CancelInitialization();
#else
            if (_token != 0)
            {
                Live.TryRemove(_token, out _);
                _token = 0;
            }
#endif
            if (Queue != null)
            {
                _api.QueueRelease(Queue);
                Queue = null;
            }

            if (Device != null)
            {
                _api.DeviceRelease(Device);
                Device = null;
            }

            if (Adapter != null)
            {
                _api.AdapterRelease(Adapter);
                Adapter = null;
            }

            if (Surface != null)
            {
                _api.SurfaceRelease(Surface);
                Surface = null;
            }

            if (Instance != null)
            {
                _api.InstanceRelease(Instance);
                Instance = null;
            }
        }
    }
}
