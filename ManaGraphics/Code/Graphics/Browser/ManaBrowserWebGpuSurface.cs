#if MANA_BROWSER
using System.Runtime.InteropServices;
using ManaGraphics.Code.Graphics.Bindings;
using Silk.NET.Windowing;

namespace ManaGraphics.Code.Graphics.Browser
{
    /// <summary>Dawn's Emscripten surface source: a canvas named by CSS selector (not in the standard webgpu.h).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct EmscriptenSurfaceSourceCanvasHTMLSelector
    {
        // WGPUSType_EmscriptenSurfaceSourceCanvasHTMLSelector in emdawnwebgpu's webgpu.h.
        public const SType Type = (SType)0x00040000;

        public ChainedStruct Chain;
        public StringView Selector;
    }

    /// <summary>The browser's surface: the page's canvas, where desktop uses a native window handle.</summary>
    public static unsafe class ManaBrowserWebGpuSurface
    {
        public static Surface* CreateFromCanvas(IWindow window, WebGPU api, Instance* instance)
        {
            var selector = "#manaCanvas";
            if (window is ManaBrowserWindow browserWindow)
            {
                selector = browserWindow.CanvasSelector;
            }
            var selectorText = Marshal.StringToCoTaskMemUTF8(selector);
            try
            {
                var canvas = new EmscriptenSurfaceSourceCanvasHTMLSelector
                {
                    Chain = new ChainedStruct { SType = EmscriptenSurfaceSourceCanvasHTMLSelector.Type },
                    Selector = new StringView((byte*)selectorText)
                };
                var descriptor = new SurfaceDescriptor { NextInChain = &canvas.Chain };
                return api.InstanceCreateSurface(instance, &descriptor);
            }
            finally
            {
                Marshal.FreeCoTaskMem(selectorText);
            }
        }
    }
}
#endif
