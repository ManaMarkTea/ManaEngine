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
        private SurfaceTexture _firstImage;
#if MANA_TEST_DEVICE_LOSS
        private static int _injectLoss = 1;
#endif
        private ManaWebGpuDepthTarget? _depth;
        private ManaWebGpuDepthTarget? _handleDepth;
        /// <summary>What a frame nobody can see is drawn to (<see cref="ManaWebGpuDevice.DrawUnseen"/>).</summary>
        private Texture* _unseen;
        private bool _drawingUnseen;
        private long _lastUnseen;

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

        /// <summary>What the scene is drawn at (<see cref="ManaSceneScale"/>), which its depth targets match.</summary>
        public Vector2D<int> SceneSize { get; private set; }

        Vector2D<int> IManaWebGpuSceneTarget.Size => SceneSize;

        public TextureView* Depth => _depth == null ? null : _depth.View;

        /// <summary>The always-on-top handles depth-test against one another here, not against the scene.</summary>
        public TextureView* HandleDepth => _handleDepth == null ? null : _handleDepth.View;

        /// <summary>Moves onto a new surface (the old one is gone with its view); configured again by the next <see cref="Configure"/>.</summary>
        public void Replace(Surface* surface)
        {
            _surface = surface;
            IsConfigured = false;
        }

        /// <summary>(Re)configures for <paramref name="size"/>; false for an empty size, which leaves it as it was.</summary>
        public bool Configure(Vector2D<int> size)
        {
            Gpu.Native.ThrowIfLost();
            if (size.X <= 0 || size.Y <= 0)
            {
                return false;
            }

            if (IsConfigured)
            {
                ReleaseFirstImage();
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
            SceneSize = ManaSceneScale.Of(size);
            ReleaseUnseen();
            ReleaseDepth();
            // One at a time: if the second cannot be made the first is still released with the rest.
            _depth = new ManaWebGpuDepthTarget(Gpu, (uint)SceneSize.X, (uint)SceneSize.Y, "depth");
            _handleDepth = new ManaWebGpuDepthTarget(Gpu, (uint)SceneSize.X, (uint)SceneSize.Y, "handle depth");
            IsConfigured = true;
            return true;
        }

        // Keep the first image for frame one. At this point no application code holds the context,
        // so a lost device can still be replaced without rebinding any game resources.
        public void AcquireFirstImage()
        {
            Gpu.Native.ThrowIfLost();
            // Older wgpu-native aborts on acquiring with an already invalid device. Encoder creation
            // checks the same validity flag through the non-fatal device error callback.
            var probe = Api.DeviceCreateCommandEncoder(Device, null);
            if (probe != null)
            {
                Api.CommandEncoderRelease(probe);
            }
#if MANA_TEST_DEVICE_LOSS
            // Exercise the native acquisition failure after the preflight has succeeded.
            if (Interlocked.Exchange(ref _injectLoss, 0) != 0)
            {
                Api.DeviceDestroy(Device);
            }
#endif
            _firstImage = Acquire();
        }

        private void ReleaseFirstImage()
        {
            if (_firstImage.Texture != null)
            {
                Api.TextureRelease(_firstImage.Texture);
            }
            _firstImage = default;
        }

        private SurfaceTexture Acquire()
        {
            Gpu.Native.ThrowIfLost();
            var image = new SurfaceTexture();
            Api.SurfaceGetCurrentTexture(_surface, &image);
            if (image.Texture == null)
            {
                Gpu.Native.ThrowIfLost();
            }
            return image;
        }

        /// <summary>
        /// This frame's texture and a view of it, both the caller's to release; false when there is none this frame
        /// (acquire fails during startup or resize: reconfigure and try next frame).
        /// </summary>
        public bool TryAcquire(out Texture* texture, out TextureView* view)
        {
            view = null;
            var surfaceTexture = _firstImage.Texture != null ? _firstImage : Acquire();
            _firstImage = default;
            texture = surfaceTexture.Texture;
            _drawingUnseen = false;
            if ((surfaceTexture.Status != SurfaceGetCurrentTextureStatus.SuccessOptimal && surfaceTexture.Status != SurfaceGetCurrentTextureStatus.SuccessSuboptimal) || texture == null)
            {
                if (texture != null)
                {
                    Api.TextureRelease(texture);
                    texture = null;
                }
                if (!ManaWebGpuDevice.DrawUnseen || (int)surfaceTexture.Status != (int)NativeSurfaceGetCurrentTextureStatus.Occluded || !TakeUnseen(out texture))
                {
                    return false;
                }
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

        private bool TakeUnseen(out Texture* texture)
        {
            if (_unseen == null)
            {
                var descriptor = new TextureDescriptor
                {
                    Usage = TextureUsage.RenderAttachment | TextureUsage.CopySrc,
                    Dimension = TextureDimension.Dimension2D,
                    Size = new Extent3D { Width = (uint)Size.X, Height = (uint)Size.Y, DepthOrArrayLayers = 1 },
                    Format = Gpu.SurfaceFormat,
                    MipLevelCount = 1,
                    SampleCount = 1
                };
                _unseen = Api.DeviceCreateTexture(Device, &descriptor);
            }
            texture = _unseen;
            if (texture == null)
            {
                return false;
            }
            // The caller releases what it is given; this one is kept for the next frame.
            Api.TextureAddRef(texture);
            _drawingUnseen = true;
            return true;
        }

        private void ReleaseUnseen()
        {
            if (_unseen != null)
            {
                Api.TextureRelease(_unseen);
                _unseen = null;
            }
        }

        public void Present()
        {
            if (_drawingUnseen)
            {
                // No monitor to wait for: sixty a second, as if there were one.
                var left = 1000.0 / 60.0 - System.Diagnostics.Stopwatch.GetElapsedTime(_lastUnseen).TotalMilliseconds;
                if (left > 1.0 && !ManaWebGpuDevice.Uncapped)
                {
                    Thread.Sleep((int)left);
                }
                _lastUnseen = System.Diagnostics.Stopwatch.GetTimestamp();
                return;
            }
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
            ReleaseFirstImage();
            if (IsConfigured)
            {
                Api.SurfaceUnconfigure(_surface);
                IsConfigured = false;
            }

            ReleaseUnseen();
            ReleaseDepth();
        }
    }
}
