using System.Runtime.InteropServices;
using ManaGraphics.Code.Graphics.Bindings;
#if MANA_BROWSER
using ManaGraphics.Code.Graphics.Browser;
#endif

namespace ManaGraphics.Code.Graphics
{
    /// <summary>What every pass borrows from the context: API, device, queue, formats and shader loading.</summary>
    internal sealed unsafe class ManaWebGpuDevice
    {
        public ManaWebGpuDevice(WebGPU api, ManaWebGpuNativeDevice native, TextureFormat surfaceFormat, TextureFormat depthFormat)
        {
            Api = api;
            Native = native;
            Device = native.Device;
            Queue = native.Queue;
            SurfaceFormat = surfaceFormat;
            DepthFormat = depthFormat;
        }

        public WebGPU Api { get; }
        public ManaWebGpuNativeDevice Native { get; }
        public Device* Device { get; }
        public Queue* Queue { get; }
        public TextureFormat SurfaceFormat { get; }
        public TextureFormat DepthFormat { get; }

        /// <summary>BC textures sample directly (DDS uploads as stored); otherwise they are decoded to RGBA first.</summary>
        public bool SupportsBlockCompression { get; init; }

        /// <summary>Point lights can cast shadows: the device allows the extra texture, and shaders build with MANA_POINT_SHADOWS.</summary>
        public bool SupportsPointShadows { get; init; }

        /// <summary>Times each pass while a profile is being captured.</summary>
        public required Resources.ManaWebGpuPassTimer PassTimer { get; init; }

        /// <summary>The phone profile (native phones, or the browser's choice): smaller reflection cubes and shadows, no AO, a particle budget.</summary>
        public static bool UseMobileRendering
        {
            get
            {
#if MANA_BROWSER
                return Browser.ManaBrowserInterop.IsMobileRendering();
#else
                return OperatingSystem.IsIOS() || OperatingSystem.IsAndroid() || AsPhone;
#endif
            }
        }

        /// <summary>Ambient occlusion, SMAA and depth of field are drawn: neither a phone nor a lower quality (<see cref="ManaCore.Graphics.ManaQuality"/>).</summary>
        public static bool FullEffects => !UseMobileRendering && ManaCore.Graphics.ManaQuality.FullEffects;

        // MANA_PHONE=1: a computer draws with the phone profile, to see and measure what a phone will before it is on one.
        private static readonly bool AsPhone = Environment.GetEnvironmentVariable("MANA_PHONE") == "1";

        /// <summary>MANA_UNCAPPED=1: no frame limiter and no vsync, so a benchmark measures the frame rather than the display.</summary>
        public static bool Uncapped { get; } = Environment.GetEnvironmentVariable("MANA_UNCAPPED") == "1";

        /// <summary>Frames are drawn even while the window has no image to give (covered, or the screen locked), so that a scripted run
        /// goes on and takes its pictures. Otherwise such frames are skipped.</summary>
        public static bool DrawUnseen { get; } = Environment.GetCommandLineArgs().Any(argument => argument.StartsWith("--command-file", StringComparison.Ordinal));

        /// <summary>Texture-to-buffer copies need each row padded to a multiple of 256 bytes.</summary>
        public static uint AlignCopyRow(uint rowBytes) => (rowBytes + 255u) / 256u * 256u;

        public static string ShaderPath(string fileName) => Path.Combine("Assets", "Shaders", "WebGpu", fileName);

        public static string ResolveAssetPath(string relativePath)
        {
            return TryResolveAssetPath(relativePath)
                ?? throw new FileNotFoundException($"Could not locate asset file '{relativePath}'.");
        }

        /// <summary>The file, or null -- for one that may legitimately be absent, like the web build's environment photo.</summary>
        public static string? TryResolveAssetPath(string relativePath)
        {
            string[] candidates =
            {
                Path.Combine(Environment.CurrentDirectory, relativePath),
                Path.Combine(Environment.CurrentDirectory, "..", relativePath),
                Path.Combine(AppContext.BaseDirectory, relativePath),
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", relativePath)
            };

            foreach (var candidate in candidates)
            {
                var fullPath = Path.GetFullPath(candidate);
                if (File.Exists(fullPath))
                {
                    return fullPath;
                }
            }

            return null;
        }

        /// <summary>Compiles a WGSL file under Assets/Shaders/WebGpu (includes resolved). The caller owns the module.</summary>
        /// <param name="defines">Names #if blocks in the shader test for, to build a variant of it (MANA_INSTANCED).</param>
#if MANA_BROWSER
        // Which file a compilation report is about: the callback gets an ID, not managed state.
        private static class ShaderNames
        {
            private static int _next;
            private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, string> Pending = new();

            public static nint Add(string name)
            {
                var id = (nint)Interlocked.Increment(ref _next);
                Pending[id] = name;
                return id;
            }

            public static string Take(nint id)
            {
                if (Pending.TryRemove(id, out var name))
                {
                    return name;
                }
                return "shader";
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
        private static void OnCompilationInfo(CompilationInfoRequestStatus status, CompilationInfo* info, void* userdata, void* unused)
        {
            var name = ShaderNames.Take((nint)userdata);
            if (status != CompilationInfoRequestStatus.Success || info == null)
            {
                return;
            }
            for (nuint i = 0; i < info->MessageCount; i++)
            {
                var message = info->Messages[i];
                if (message.Type != CompilationMessageType.Info)
                {
                    Console.WriteLine($"[WGSL] {name}:{message.LineNum}:{message.LinePos} {message.Type}: {message.Message}");
                }
            }
        }
#endif

        public ShaderModule* CreateShaderModule(string fileName, params string[] defines)
        {
            var path = ResolveAssetPath(ShaderPath(fileName));
            if (SupportsPointShadows)
            {
                defines = [.. defines, "MANA_POINT_SHADOWS"];
            }
            var source = ManaWgslPreprocessor.LoadResolved(path, defines);
            nint sourcePointer = Marshal.StringToCoTaskMemUTF8(source);

            try
            {
                var wgslDescriptor = new ShaderSourceWGSL
                {
                    Chain = new ChainedStruct
                    {
                        SType = SType.ShaderSourceWGSL
                    },
                    Code = (byte*)sourcePointer
                };

                var shaderDescriptor = new ShaderModuleDescriptor
                {
                    NextInChain = &wgslDescriptor.Chain
                };

                var shaderModule = Api.DeviceCreateShaderModule(Device, &shaderDescriptor);
                if (shaderModule == null)
                {
                    throw new InvalidOperationException($"Failed to create WebGPU shader module from {path}.");
                }

#if MANA_BROWSER
                // A standing diagnostic: the browser's WGSL warnings and errors, in the console with the file named.
                var compilation = new CompilationInfoCallbackInfo
                {
                    Mode = CallbackMode.AllowSpontaneous,
                    Callback = &OnCompilationInfo,
                    Userdata1 = (void*)ShaderNames.Add(fileName)
                };
                Api.ShaderModuleGetCompilationInfo(shaderModule, compilation);
#endif

                return shaderModule;
            }
            finally
            {
                Marshal.FreeCoTaskMem(sourcePointer);
            }
        }
    }
}
