using Silk.NET.Maths;
using ManaGraphics.Code.Graphics.Bindings;

namespace ManaGraphics.Code.Graphics.Resources
{
    /// <summary>
    /// The window's swap chain: configured at the framebuffer size with the scene's depth targets alongside, acquired
    /// once a frame and presented. The surface handle itself is the context's (made before the device, released after).
    /// </summary>
    internal sealed unsafe class ManaWebGpuWindowSurface : ManaWebGpuDeviceObject, IManaWebGpuSceneTarget
    {
        private Surface* _surface;
        private ManaWebGpuDepthTarget? _depth;
        private ManaWebGpuDepthTarget? _handleDepth;

        public ManaWebGpuWindowSurface(ManaWebGpuDevice gpu, Surface* surface)
            : base(gpu)
        {
            _surface = surface;
        }

        public bool IsConfigured { get; private set; }

        /// <summary>Present without waiting for the monitor (Immediate): something else paces the frames (a VR headset).</summary>
        public bool Unpaced { get; set; }

        /// <summary>The size the surface was configured at, which is the frame's: mid-resize the window reports its new
        /// size a frame before the surface catches up.</summary>
        public Vector2D<int> Size { get; private set; }

        public TextureView* Depth => _depth == null ? null : _depth.View;

        /// <summary>The always-on-top handles depth-test against one another here, not against the scene.</summary>
        public TextureView* HandleDepth => _handleDepth == null ? null : _handleDepth.View;

        /// <summary>(Re)configures for <paramref name="size"/>; false for an empty size, which leaves it as it was.</summary>
        /// <summary>Moves onto a new surface (the old one is gone with its view); configured again by the next <see cref="Configure"/>.</summary>
        public void Replace(Surface* surface)
        {
            _surface = surface;
            IsConfigured = false;
        }

        public bool Configure(Vector2D<int> size)
        {
            if (size.X <= 0 || size.Y <= 0)
            {
                return false;
            }

            if (IsConfigured)
            {
                Api.SurfaceUnconfigure(_surface);
            }

            var presentMode = PresentMode.Fifo;
            if (ManaWebGpuDevice.Uncapped || Unpaced)
            {
                presentMode = PresentMode.Immediate;
            }

            var configuration = new SurfaceConfiguration
            {
                Device = Device,
                Format = Gpu.SurfaceFormat,
                // CopySrc so the UI's blur can snapshot the frame; free unless used.
                Usage = TextureUsage.RenderAttachment | TextureUsage.CopySrc,
                Width = (uint)size.X,
                Height = (uint)size.Y,
                PresentMode = presentMode,
                AlphaMode = CompositeAlphaMode.Opaque
            };
            if (OperatingSystem.IsAndroid())
            {
                // Android's Vulkan surfaces offer only Inherit, and wgpu aborts on a mode the surface lacks.
                configuration.AlphaMode = CompositeAlphaMode.Auto;
            }

#if MANA_BROWSER
            // A canvas takes only the plain formats (and FIFO); the sRGB one everything renders through is a view of it.
            configuration.PresentMode = PresentMode.Fifo;
            var viewFormat = Gpu.SurfaceFormat;
            if (viewFormat == TextureFormat.BGRA8UnormSrgb)
            {
                configuration.Format = TextureFormat.BGRA8Unorm;
                configuration.ViewFormatCount = 1;
                configuration.ViewFormats = &viewFormat;
            }
            else if (viewFormat == TextureFormat.RGBA8UnormSrgb)
            {
                configuration.Format = TextureFormat.RGBA8Unorm;
                configuration.ViewFormatCount = 1;
                configuration.ViewFormats = &viewFormat;
            }
#endif
            Api.SurfaceConfigure(_surface, &configuration);
            Size = size;
            ReleaseDepth();
            // One at a time: if the second cannot be made the first is still released with the rest.
            _depth = new ManaWebGpuDepthTarget(Gpu, (uint)size.X, (uint)size.Y, "depth");
            _handleDepth = new ManaWebGpuDepthTarget(Gpu, (uint)size.X, (uint)size.Y, "handle depth");
            IsConfigured = true;
            return true;
        }

        /// <summary>
        /// This frame's texture and a view of it, both the caller's to release; false when there is none this frame
        /// (acquire fails during startup or resize: reconfigure and try next frame).
        /// </summary>
        public bool TryAcquire(out Texture* texture, out TextureView* view)
        {
            view = null;
            var surfaceTexture = new SurfaceTexture();
            Api.SurfaceGetCurrentTexture(_surface, &surfaceTexture);
            texture = surfaceTexture.Texture;
            if ((surfaceTexture.Status != SurfaceGetCurrentTextureStatus.SuccessOptimal && surfaceTexture.Status != SurfaceGetCurrentTextureStatus.SuccessSuboptimal) || texture == null)
            {
                if (texture != null)
                {
                    Api.TextureRelease(texture);
                    texture = null;
                }

                return false;
            }

            var viewDescriptor = new TextureViewDescriptor
            {
                Format = Gpu.SurfaceFormat,
                Dimension = TextureViewDimension.Dimension2D,
                MipLevelCount = 1,
                ArrayLayerCount = 1,
                Aspect = TextureAspect.All
            };
            view = Api.TextureCreateView(texture, &viewDescriptor);
            if (view == null)
            {
                Api.TextureRelease(texture);
                texture = null;
                return false;
            }

            return true;
        }

        public void Present()
        {
#if !MANA_BROWSER
            Api.SurfacePresent(_surface);
#endif
            // The browser presents the canvas when the frame's requestAnimationFrame callback returns.
        }

        private void ReleaseDepth()
        {
            _handleDepth?.Dispose();
            _handleDepth = null;
            _depth?.Dispose();
            _depth = null;
        }

        public override void Dispose()
        {
            if (IsConfigured)
            {
                Api.SurfaceUnconfigure(_surface);
                IsConfigured = false;
            }

            ReleaseDepth();
        }
    }
}
