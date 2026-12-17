using Silk.NET.Maths;
using ManaGraphics.Code.Graphics.Bindings;
using ManaGraphics.Code.Graphics.Renderers;

namespace ManaGraphics.Code.Graphics.Resources
{
    /// <summary>
    /// What one extra view (<see cref="ManaCore.Graphics.ManaRenderView"/>) draws into at its own size: its HDR target with
    /// bloom and outline mask, and its depth. Kept from frame to frame, so the main picture's targets never resize for it.
    /// </summary>
    internal sealed unsafe class ManaWebGpuViewTarget : ManaWebGpuDeviceObject, IManaWebGpuSceneTarget
    {
        private readonly ManaWebGpuHdrPostProcessor _hdr;
        private ManaWebGpuDepthTarget? _depth;
        private ManaWebGpuDepthTarget? _handleDepth;

        public ManaWebGpuViewTarget(ManaWebGpuDevice gpu)
            : base(gpu)
        {
            _hdr = new ManaWebGpuHdrPostProcessor(gpu, gpu.SurfaceFormat,
                ManaWebGpuDevice.ResolveAssetPath(ManaWebGpuDevice.ShaderPath("hdr_tonemap.wgsl")));
        }

        public Vector2D<int> Size { get; private set; }

        public ManaWebGpuHdrPostProcessor Hdr => _hdr;

        public TextureView* Depth
        {
            get
            {
                if (_depth == null)
                {
                    return null;
                }
                return _depth.View;
            }
        }

        public TextureView* HandleDepth
        {
            get
            {
                if (_handleDepth == null)
                {
                    return null;
                }
                return _handleDepth.View;
            }
        }

        /// <summary>Remakes the targets only when the size changes.</summary>
        public void Ensure(Vector2D<int> size)
        {
            if (size == Size || size.X <= 0 || size.Y <= 0)
            {
                return;
            }
            Size = size;
            _hdr.Resize(size);
            _depth?.Dispose();
            _handleDepth?.Dispose();
            _depth = new ManaWebGpuDepthTarget(Gpu, (uint)size.X, (uint)size.Y, "view depth");
            _handleDepth = new ManaWebGpuDepthTarget(Gpu, (uint)size.X, (uint)size.Y, "view handle depth");
        }

        public override void Dispose()
        {
            _hdr.Dispose();
            _depth?.Dispose();
            _depth = null;
            _handleDepth?.Dispose();
            _handleDepth = null;
        }
    }
}
