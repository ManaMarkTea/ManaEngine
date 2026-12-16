#if !MANA_BROWSER
using Silk.NET.Input;
using ManaGraphics.Code.Graphics.Bindings;
using Silk.NET.Windowing;

namespace ManaGraphics.Code.Graphics
{
    /// <summary>
    /// A platform that brings its own window, input and wgpu-native (iOS, Android). Set
    /// <see cref="ManaWebGpuNativeHost.Current"/> and <see cref="GameSilkWebGpu"/> runs on it instead of a desktop window.
    /// </summary>
    public unsafe interface IManaWebGpuNativeHost
    {
        /// <summary>The app's view as a Silk.NET window. Its Run fires Load and returns; the platform drives frames.</summary>
        IWindow Window { get; }

        IInputContext Input { get; }

        /// <summary>The WebGPU API over the platform's own copy of wgpu-native (<c>WgpuNative.UseLibrary</c>, then <c>WebGPU.GetApi</c>).</summary>
        WebGPU CreateApi();

        /// <summary>A surface on the platform's view (a CAMetalLayer on iOS, an ANativeWindow on Android).</summary>
        Surface* CreateSurface(WebGPU api, Instance* instance);
    }

    public static class ManaWebGpuNativeHost
    {
        public static IManaWebGpuNativeHost? Current { get; set; }

        /// <summary>
        /// Bumped by the platform when its view gets a new surface (Android makes one each time the app comes back to
        /// the front): the renderer makes its wgpu surface again, through <see cref="IManaWebGpuNativeHost.CreateSurface"/>, before the next frame.
        /// </summary>
        public static int SurfaceGeneration { get; set; }
    }
}
#endif
