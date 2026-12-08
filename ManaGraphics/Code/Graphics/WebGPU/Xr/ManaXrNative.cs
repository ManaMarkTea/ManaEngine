#if !MANA_BROWSER
using System.Runtime.InteropServices;
using ManaGraphics.Code.Graphics.Bindings;

namespace ManaGraphics.Code.Graphics.Xr
{
    /// <summary>
    /// ManaRenderer's own exports in the Windows wgpu-native (<c>Tools/Native/WgpuXr/mana_xr.rs</c>): the raw Vulkan
    /// handles an OpenXR session is made with, and textures over the runtime's swapchain images. Absent (null) where the
    /// app runs on wgpu-native's stock build -- macOS, Linux, phones -- and there is no PC VR.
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

        private ManaXrNative(nint getVulkanHandles, nint textureFromImage)
        {
            _getVulkanHandles = (delegate* unmanaged[Cdecl]<Device*, VulkanHandles*, uint>)getVulkanHandles;
            _textureFromImage = (delegate* unmanaged[Cdecl]<Device*, ulong, TextureDescriptor*, Texture*>)textureFromImage;
        }

        /// <summary>The exports, or null when the wgpu-native beside the app does not have them.</summary>
        public static ManaXrNative? TryLoad()
        {
            var path = Path.Combine(AppContext.BaseDirectory, WebGPU.ManaLibraryName);
            if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out var library))
            {
                return null;
            }
            if (!NativeLibrary.TryGetExport(library, "wgpuManaDeviceGetVulkanHandles", out var getVulkanHandles) ||
                !NativeLibrary.TryGetExport(library, "wgpuManaDeviceCreateTextureFromVulkanImage", out var textureFromImage))
            {
                return null;
            }
            return new ManaXrNative(getVulkanHandles, textureFromImage);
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
