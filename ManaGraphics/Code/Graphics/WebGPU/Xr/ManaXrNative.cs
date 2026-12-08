#if !MANA_BROWSER
using System.Runtime.InteropServices;
using Silk.NET.Core.Contexts;
using Silk.NET.WebGPU;

namespace ManaGraphics.Code.Graphics.Xr
{
    /// <summary>
    /// wgpu-native with ManaRenderer's OpenXR exports (<c>Tools/Native/build-wgpu-xr.ps1</c>): the raw Vulkan handles a
    /// session is made with, and textures over the runtime's swapchain images. Loaded in place of Silk's copy only for VR.
    /// </summary>
    internal sealed unsafe class ManaXrNative
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct VulkanHandles
        {
            public nint Instance;
            public nint PhysicalDevice;
            public nint Device;
            public nint Queue;
            public uint QueueFamilyIndex;
            public uint QueueIndex;
        }

        private readonly delegate* unmanaged[Cdecl]<Device*, VulkanHandles*, uint> _getVulkanHandles;
        private readonly delegate* unmanaged[Cdecl]<Device*, ulong, TextureDescriptor*, Texture*> _textureFromImage;

        private ManaXrNative(string path, nint library)
        {
            Path = path;
            _getVulkanHandles = (delegate* unmanaged[Cdecl]<Device*, VulkanHandles*, uint>)NativeLibrary.GetExport(library, "wgpuManaDeviceGetVulkanHandles");
            _textureFromImage = (delegate* unmanaged[Cdecl]<Device*, ulong, TextureDescriptor*, Texture*>)NativeLibrary.GetExport(library, "wgpuManaDeviceCreateTextureFromVulkanImage");
        }

        public string Path { get; }

        /// <summary>MANA_WGPU_XR_DLL, else where the build script leaves it.</summary>
        public static string DefaultPath
        {
            get
            {
                var overridePath = Environment.GetEnvironmentVariable("MANA_WGPU_XR_DLL");
                if (!string.IsNullOrWhiteSpace(overridePath))
                {
                    return overridePath;
                }
                return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ManaRenderer", "wgpu-native-xr-33133da4", "wgpu_native.dll");
            }
        }

        public static ManaXrNative Load()
        {
            var path = DefaultPath;
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    $"VR needs wgpu-native built with the OpenXR exports, which is not at {path}. Build it once with ./Tools/Native/build-wgpu-xr.ps1.", path);
            }
            return new ManaXrNative(path, NativeLibrary.Load(path));
        }

        /// <summary>The WebGPU API over this copy, so the device is one these exports can see into.</summary>
        public WebGPU CreateApi()
        {
            return new WebGPU(new DefaultNativeContext(Path));
        }

        public bool TryGetVulkanHandles(Device* device, out VulkanHandles handles)
        {
            VulkanHandles found;
            var ok = _getVulkanHandles(device, &found) != 0;
            handles = found;
            return ok;
        }

        /// <summary>A texture over <paramref name="image"/>, which stays the runtime's; null when wgpu refuses it.</summary>
        public Texture* CreateTextureFromVulkanImage(Device* device, ulong image, TextureDescriptor* descriptor)
        {
            return _textureFromImage(device, image, descriptor);
        }
    }
}
#endif
