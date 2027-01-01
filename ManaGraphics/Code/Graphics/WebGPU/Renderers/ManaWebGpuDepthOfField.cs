using System.Runtime.InteropServices;
using ManaCore.Graphics;
using ManaGraphics.Code.Graphics.Bindings;
using WebGpuBuffer = ManaGraphics.Code.Graphics.Bindings.Buffer;

namespace ManaGraphics.Code.Graphics.Renderers
{
    /// <summary>
    /// A camera lens's depth of field (depth_of_field.wgsl, <see cref="ManaDepthOfFieldSettings"/>): blurs the HDR scene
    /// by how far each pixel is from the focus, into a texture of its own and back, before the bloom reads it.
    /// </summary>
    internal sealed unsafe class ManaWebGpuDepthOfField : ManaWebGpuDeviceObject
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Lens
        {
            public float Focus;
            public float Blur;
            public float Most;
            public float Near;
            public float Far;
            public float Orthographic;
            public float Width;
            public float Height;
        }

        private readonly TextureFormat _format;
        private ShaderModule* _shader;
        private WebGpuBuffer* _lens;
        private RenderPipeline* _gather;
        private RenderPipeline* _finish;
        private Texture* _texture;
        private TextureView* _view;
        private BindGroup* _gatherGroup;
        private BindGroup* _finishGroup;
        private TextureView* _scene;
        private TextureView* _depth;
        private uint _width;
        private uint _height;

        public ManaWebGpuDepthOfField(ManaWebGpuDevice gpu, TextureFormat sceneFormat)
            : base(gpu)
        {
            _format = sceneFormat;
            try
            {
                _shader = Gpu.CreateShaderModule("depth_of_field.wgsl");
                var descriptor = new BufferDescriptor { Usage = BufferUsage.Uniform | BufferUsage.CopyDst, Size = (ulong)sizeof(Lens) };
                _lens = Api.DeviceCreateBuffer(Device, &descriptor);
                _gather = CreatePipeline("fs_gather", ColorWriteMask.All);
                // The scene's own alpha is left as it was.
                _finish = CreatePipeline("fs_finish", ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue);
                if (_lens == null || _gather == null || _finish == null)
                {
                    throw new InvalidOperationException("Failed to create the depth of field pipelines.");
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Blurs <paramref name="scene"/> in place by its <paramref name="depth"/>.</summary>
        public void Encode(CommandEncoder* encoder, ManaDepthOfFieldSettings settings, ManaCameraData camera, TextureView* scene, TextureView* depth, uint width, uint height)
        {
            if (width == 0 || height == 0 || scene == null || depth == null)
            {
                return;
            }
            if (width != _width || height != _height || scene != _scene || depth != _depth)
            {
                Resize(width, height, scene, depth);
            }
            var orthographic = 0.0f;
            if (camera.Projection.M44 > 0.5f)
            {
                orthographic = 1.0f;
            }
            var lens = new Lens
            {
                Focus = settings.FocusFor(camera),
                Blur = settings.Blur * height,
                Most = MathF.Max(settings.MostBlur * height, 1.0f),
                Near = camera.NearClipPlane,
                Far = camera.FarClipPlane,
                Orthographic = orthographic,
                Width = width,
                Height = height
            };
            Api.QueueWriteBuffer(Queue, _lens, 0, &lens, (nuint)sizeof(Lens));
            Draw(encoder, _view, LoadOp.Clear, _gather, _gatherGroup);
            Draw(encoder, scene, LoadOp.Load, _finish, _finishGroup);
        }

        private void Draw(CommandEncoder* encoder, TextureView* target, LoadOp load, RenderPipeline* pipeline, BindGroup* group)
        {
            var colour = new RenderPassColorAttachment { View = target, LoadOp = load, StoreOp = StoreOp.Store };
            var descriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &colour };
            Gpu.PassTimer.Time("Depth of Field", &descriptor);
            var pass = Api.CommandEncoderBeginRenderPass(encoder, &descriptor);
            Api.RenderPassEncoderSetPipeline(pass, pipeline);
            Api.RenderPassEncoderSetBindGroup(pass, 0, group, 0, null);
            Api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
            Api.RenderPassEncoderEnd(pass);
            Api.RenderPassEncoderRelease(pass);
        }

        private RenderPipeline* CreatePipeline(string entry, ColorWriteMask mask)
        {
            var vertex = Marshal.StringToCoTaskMemUTF8("vs_main");
            var fragmentName = Marshal.StringToCoTaskMemUTF8(entry);
            try
            {
                var target = new ColorTargetState { Format = _format, Blend = null, WriteMask = mask };
                var fragment = new FragmentState { Module = _shader, EntryPoint = (byte*)fragmentName, TargetCount = 1, Targets = &target };
                var descriptor = new RenderPipelineDescriptor
                {
                    Layout = null,
                    Vertex = new VertexState { Module = _shader, EntryPoint = (byte*)vertex },
                    Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, FrontFace = FrontFace.CCW, CullMode = CullMode.None },
                    Multisample = new MultisampleState { Count = 1, Mask = uint.MaxValue },
                    Fragment = &fragment
                };
                return Api.DeviceCreateRenderPipeline(Device, &descriptor);
            }
            finally
            {
                Marshal.FreeCoTaskMem(vertex);
                Marshal.FreeCoTaskMem(fragmentName);
            }
        }

        private void Resize(uint width, uint height, TextureView* scene, TextureView* depth)
        {
            ReleaseTargets();
            var descriptor = new TextureDescriptor
            {
                Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                Dimension = TextureDimension.Dimension2D,
                Size = new Extent3D { Width = width, Height = height, DepthOrArrayLayers = 1 },
                Format = _format,
                MipLevelCount = 1,
                SampleCount = 1
            };
            _texture = Api.DeviceCreateTexture(Device, &descriptor);
            _view = Api.TextureCreateView(_texture, null);

            var entries = stackalloc BindGroupEntry[3];
            entries[0] = new BindGroupEntry { Binding = 0, Buffer = _lens, Size = (ulong)sizeof(Lens) };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = scene };
            entries[2] = new BindGroupEntry { Binding = 2, TextureView = depth };
            _gatherGroup = CreateGroup(_gather, entries, 3);
            entries[1] = new BindGroupEntry { Binding = 3, TextureView = _view };
            _finishGroup = CreateGroup(_finish, entries, 2);
            if (_gatherGroup == null || _finishGroup == null)
            {
                throw new InvalidOperationException("Failed to create the depth of field's bind groups.");
            }
            _width = width;
            _height = height;
            _scene = scene;
            _depth = depth;
        }

        private BindGroup* CreateGroup(RenderPipeline* pipeline, BindGroupEntry* entries, uint count)
        {
            var layout = Api.RenderPipelineGetBindGroupLayout(pipeline, 0);
            var descriptor = new BindGroupDescriptor { Layout = layout, EntryCount = count, Entries = entries };
            var group = Api.DeviceCreateBindGroup(Device, &descriptor);
            Api.BindGroupLayoutRelease(layout);
            return group;
        }

        private void ReleaseTargets()
        {
            if (_gatherGroup != null) { Api.BindGroupRelease(_gatherGroup); _gatherGroup = null; }
            if (_finishGroup != null) { Api.BindGroupRelease(_finishGroup); _finishGroup = null; }
            if (_view != null) { Api.TextureViewRelease(_view); _view = null; }
            if (_texture != null) { Api.TextureRelease(_texture); _texture = null; }
            _width = 0;
            _height = 0;
        }

        public override void Dispose()
        {
            ReleaseTargets();
            if (_gather != null) { Api.RenderPipelineRelease(_gather); _gather = null; }
            if (_finish != null) { Api.RenderPipelineRelease(_finish); _finish = null; }
            if (_lens != null) { Api.BufferRelease(_lens); _lens = null; }
            if (_shader != null) { Api.ShaderModuleRelease(_shader); _shader = null; }
        }
    }
}
