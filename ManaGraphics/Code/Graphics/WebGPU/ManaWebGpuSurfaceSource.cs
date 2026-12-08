using System.Runtime.InteropServices;
using ManaGraphics.Code.Graphics.Bindings;
using Silk.NET.Core.Contexts;
using Silk.NET.Windowing;

namespace ManaGraphics.Code.Graphics
{
    /// <summary>
    /// A WebGPU surface on a desktop window, from its native handles: a Win32 HWND, an X11 or Wayland window, or a Cocoa
    /// window given a CAMetalLayer -- what Silk.NET's WebGPUSurface did before we took the bindings over.
    /// </summary>
    internal static unsafe class ManaWebGpuSurfaceSource
    {
#if !MANA_BROWSER
        public static Surface* Create(IWindow window, WebGPU api, Instance* instance)
        {
            var native = window.Native ?? throw new InvalidOperationException("The window has no native handles.");
            var descriptor = new SurfaceDescriptor();
            if (native.Win32 is { } win32)
            {
                var source = new SurfaceSourceWindowsHWND
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceSourceWindowsHWND },
                    Hinstance = (void*)win32.HInstance,
                    Hwnd = (void*)win32.Hwnd
                };
                descriptor.NextInChain = &source.Chain;
                return api.InstanceCreateSurface(instance, &descriptor);
            }
            if (native.Cocoa is { } cocoa)
            {
                var source = new SurfaceSourceMetalLayer
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceSourceMetalLayer },
                    Layer = (void*)MetalLayerFor(cocoa)
                };
                descriptor.NextInChain = &source.Chain;
                return api.InstanceCreateSurface(instance, &descriptor);
            }
            if (native.Wayland is { } wayland)
            {
                var source = new SurfaceSourceWaylandSurface
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceSourceWaylandSurface },
                    Display = (void*)wayland.Display,
                    Surface = (void*)wayland.Surface
                };
                descriptor.NextInChain = &source.Chain;
                return api.InstanceCreateSurface(instance, &descriptor);
            }
            if (native.X11 is { } x11)
            {
                var source = new SurfaceSourceXlibWindow
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceSourceXlibWindow },
                    Display = (void*)x11.Display,
                    Window = x11.Window
                };
                descriptor.NextInChain = &source.Chain;
                return api.InstanceCreateSurface(instance, &descriptor);
            }
            throw new PlatformNotSupportedException($"No WebGPU surface for a {native.Kind} window.");
        }

#endif

        // The surface's own first choice, the sRGB variant of it where the capabilities list one.
        public static TextureFormat PreferredFormat(WebGPU api, Surface* surface, Adapter* adapter)
        {
            var capabilities = new SurfaceCapabilities();
            if (api.SurfaceGetCapabilities(surface, adapter, &capabilities) != Status.Success || capabilities.FormatCount == 0)
            {
                return TextureFormat.BGRA8UnormSrgb;
            }
            try
            {
                var first = capabilities.Formats[0];
                for (nuint i = 0; i < capabilities.FormatCount; i++)
                {
                    var format = capabilities.Formats[i];
                    if ((first == TextureFormat.BGRA8Unorm && format == TextureFormat.BGRA8UnormSrgb) ||
                        (first == TextureFormat.RGBA8Unorm && format == TextureFormat.RGBA8UnormSrgb))
                    {
                        return format;
                    }
                }
                return first;
            }
            finally
            {
                api.SurfaceCapabilitiesFreeMembers(capabilities);
            }
        }

#if !MANA_BROWSER
        // NSWindow -> contentView, made layer-backed by a new CAMetalLayer.
        private static nint MetalLayerFor(nint nsWindow)
        {
            var contentView = Send(nsWindow, "contentView");
            SendBool(contentView, "setWantsLayer:", true);
            var layer = Send(objc_getClass("CAMetalLayer"), "layer");
            SendPointer(contentView, "setLayer:", layer);
            return layer;
        }

        private const string ObjC = "/usr/lib/libobjc.A.dylib";

        [DllImport(ObjC)]
        private static extern nint objc_getClass(string name);

        [DllImport(ObjC)]
        private static extern nint sel_registerName(string name);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern nint objc_msgSend(nint receiver, nint selector);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern void objc_msgSend_bool(nint receiver, nint selector, byte value);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern void objc_msgSend_pointer(nint receiver, nint selector, nint value);

        private static nint Send(nint receiver, string selector) => objc_msgSend(receiver, sel_registerName(selector));

        private static void SendBool(nint receiver, string selector, bool value)
        {
            byte flag = 0;
            if (value)
            {
                flag = 1;
            }
            objc_msgSend_bool(receiver, sel_registerName(selector), flag);
        }

        private static void SendPointer(nint receiver, string selector, nint value) =>
            objc_msgSend_pointer(receiver, sel_registerName(selector), value);
#endif
    }
}
