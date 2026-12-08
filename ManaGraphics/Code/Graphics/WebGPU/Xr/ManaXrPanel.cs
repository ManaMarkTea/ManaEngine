#if !MANA_BROWSER
using System.Numerics;
using System.Runtime.InteropServices;
using ManaGraphics.Code.Graphics.Bindings;
using ManaGraphics.Code.Graphics.Renderers;
using Silk.NET.Maths;
using WebGpuBuffer = ManaGraphics.Code.Graphics.Bindings.Buffer;

namespace ManaGraphics.Code.Graphics.Xr
{
    /// <summary>
    /// The window's UI in VR: drawn into a texture of the window's size each frame, then shown in each eye on a panel in
    /// front of the player -- carried along with the head, turned to face it only once it has looked well away -- with a
    /// dot where the right controller's ray touches it. That point becomes the mouse, so the trigger clicks the HUD's
    /// buttons and menus (<see cref="Pointer"/>).
    /// </summary>
    internal sealed unsafe class ManaXrPanel : ManaWebGpuDeviceObject
    {
        public const float Width = 1.6f;
        private const float Distance = 1.4f;
        private const float Drop = 0.18f;
        private const float FollowAfter = 40.0f * MathF.PI / 180.0f;

        [StructLayout(LayoutKind.Sequential)]
        private struct PanelUniform
        {
            public Matrix4x4 ClipFromPanel;
            public Vector4 Pointer;
            public Vector4 Shape;
        }

        private Texture* _texture;
        private TextureView* _view;
        private Vector2D<int> _size;
        private Sampler* _sampler;
        private WebGpuBuffer* _uniform;
        private ShaderModule* _shader;
        private BindGroupLayout* _layout;
        private PipelineLayout* _pipelineLayout;
        private RenderPipeline* _pipeline;
        private BindGroup* _bindGroup;
        private bool _placed;
        private float _yaw;
        private float _targetYaw;

        public ManaXrPanel(ManaWebGpuDevice gpu)
            : base(gpu)
        {
        }

        /// <summary>The panel's height over its width: the window's.</summary>
        public float Aspect { get; private set; } = 9.0f / 16.0f;

        /// <summary>Where the ray touches the panel (uv, 0..1 down from its top left), when it does.</summary>
        public Vector2? Pointer { get; private set; }

        /// <summary>The panel in the headset's local space (x right, y up across it; its centre at the origin).</summary>
        public Matrix4x4 LocalFromPanel { get; private set; } = Matrix4x4.Identity;

        /// <summary>The UI into the panel's texture, in a submit of its own before the eyes sample it.</summary>
        public void DrawUi(ManaWebGpuUiCompositor compositor, ManaUI.UiRoot root, Vector2D<int> size, Device* device, Queue* queue)
        {
            if (size.X <= 0 || size.Y <= 0)
            {
                return;
            }
            Ensure(size);
            CommandEncoder* encoder = null;
            RenderPassEncoder* pass = null;
            CommandBuffer* commands = null;
            try
            {
                var encoderDescriptor = new CommandEncoderDescriptor();
                encoder = Api.DeviceCreateCommandEncoder(device, &encoderDescriptor);
                var attachment = new RenderPassColorAttachment
                {
                    View = _view,
                    LoadOp = LoadOp.Clear,
                    StoreOp = StoreOp.Store,
                    ClearValue = new Color(0, 0, 0, 0)
                };
                var descriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
                pass = Api.CommandEncoderBeginRenderPass(encoder, &descriptor);
                compositor.Draw(pass, root, size);
                Api.RenderPassEncoderEnd(pass);
                var bufferDescriptor = new CommandBufferDescriptor();
                commands = Api.CommandEncoderFinish(encoder, &bufferDescriptor);
                Api.QueueSubmit(queue, 1, &commands);
            }
            finally
            {
                if (commands != null)
                {
                    Api.CommandBufferRelease(commands);
                }
                if (pass != null)
                {
                    Api.RenderPassEncoderRelease(pass);
                }
                if (encoder != null)
                {
                    Api.CommandEncoderRelease(encoder);
                }
            }
        }

        /// <summary>
        /// Places the panel for this frame from the head's local pose: in front of it and a little below, turned toward
        /// its heading only once that has strayed past 40 degrees (then easing round), so glancing about leaves it put.
        /// Then finds where the right controller's ray (local space) meets it.
        /// </summary>
        public void Place(Vector3 headPosition, float headYaw, Vector3 aimPosition, Vector3 aimDirection, bool aimTracked)
        {
            if (!_placed)
            {
                _placed = true;
                _yaw = headYaw;
                _targetYaw = headYaw;
            }
            if (MathF.Abs(Wrap(headYaw - _targetYaw)) > FollowAfter)
            {
                _targetYaw = headYaw;
            }
            _yaw += Wrap(_targetYaw - _yaw) * 0.12f;

            var turn = Matrix4x4.CreateRotationY(_yaw);
            var centre = headPosition + Vector3.Transform(new Vector3(0.0f, -Drop, -Distance), turn);
            LocalFromPanel = Matrix4x4.CreateScale(Width, Width * Aspect, 1.0f) * turn * Matrix4x4.CreateTranslation(centre);

            Pointer = null;
            if (!aimTracked)
            {
                return;
            }
            var normal = Vector3.Transform(Vector3.UnitZ, turn);
            var facing = Vector3.Dot(aimDirection, normal);
            if (facing > -1e-4f)
            {
                return;
            }
            var along = Vector3.Dot(centre - aimPosition, normal) / facing;
            if (along <= 0.0f)
            {
                return;
            }
            var hit = aimPosition + aimDirection * along - centre;
            var right = Vector3.Transform(Vector3.UnitX, turn);
            var x = Vector3.Dot(hit, right) / Width + 0.5f;
            var y = 0.5f - hit.Y / (Width * Aspect);
            if (x >= 0.0f && x <= 1.0f && y >= 0.0f && y <= 1.0f)
            {
                Pointer = new Vector2(x, y);
            }
        }

        /// <summary>The panel into an eye's pass (after its tone map), for <paramref name="clipFromLocal"/>: local space to
        /// that eye's clip space.</summary>
        public void Draw(RenderPassEncoder* pass, Matrix4x4 clipFromLocal)
        {
            if (_bindGroup == null || _pipeline == null)
            {
                return;
            }
            var pointer = Vector4.Zero;
            if (Pointer is { } at)
            {
                pointer = new Vector4(at.X, at.Y, 1.0f, 0.008f);
            }
            var uniform = new PanelUniform
            {
                ClipFromPanel = LocalFromPanel * clipFromLocal,
                Pointer = pointer,
                Shape = new Vector4(1.0f / Aspect, 0.0f, 0.0f, 0.0f)
            };
            Api.QueueWriteBuffer(Queue, _uniform, 0, &uniform, (nuint)sizeof(PanelUniform));
            Api.RenderPassEncoderSetPipeline(pass, _pipeline);
            Api.RenderPassEncoderSetBindGroup(pass, 0, _bindGroup, 0, null);
            Api.RenderPassEncoderDraw(pass, 6, 1, 0, 0);
        }

        private static float Wrap(float angle)
        {
            while (angle > MathF.PI)
            {
                angle -= 2.0f * MathF.PI;
            }
            while (angle < -MathF.PI)
            {
                angle += 2.0f * MathF.PI;
            }
            return angle;
        }

        private void Ensure(Vector2D<int> size)
        {
            if (_pipeline == null)
            {
                CreatePipeline();
            }
            if (_texture != null && _size == size)
            {
                return;
            }
            ReleaseTexture();
            _size = size;
            Aspect = size.Y / (float)size.X;
            var textureDescriptor = new TextureDescriptor
            {
                Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                Dimension = TextureDimension.Dimension2D,
                Size = new Extent3D((uint)size.X, (uint)size.Y, 1),
                // The window's own format: the UI renderer's pipeline is built for it.
                Format = Gpu.SurfaceFormat,
                MipLevelCount = 1,
                SampleCount = 1
            };
            _texture = Api.DeviceCreateTexture(Device, &textureDescriptor);
            _view = Api.TextureCreateView(_texture, null);

            var entries = stackalloc BindGroupEntry[3];
            entries[0] = new BindGroupEntry { Binding = 0, Buffer = _uniform, Size = (ulong)sizeof(PanelUniform) };
            entries[1] = new BindGroupEntry { Binding = 1, Sampler = _sampler };
            entries[2] = new BindGroupEntry { Binding = 2, TextureView = _view };
            var groupDescriptor = new BindGroupDescriptor { Layout = _layout, EntryCount = 3, Entries = entries };
            _bindGroup = Api.DeviceCreateBindGroup(Device, &groupDescriptor);
        }

        private void CreatePipeline()
        {
            var bufferDescriptor = new BufferDescriptor { Usage = BufferUsage.Uniform | BufferUsage.CopyDst, Size = (ulong)sizeof(PanelUniform) };
            _uniform = Api.DeviceCreateBuffer(Device, &bufferDescriptor);
            var samplerDescriptor = new SamplerDescriptor
            {
                AddressModeU = AddressMode.ClampToEdge,
                AddressModeV = AddressMode.ClampToEdge,
                AddressModeW = AddressMode.ClampToEdge,
                MagFilter = FilterMode.Linear,
                MinFilter = FilterMode.Linear,
                MipmapFilter = MipmapFilterMode.Linear,
                MaxAnisotropy = 1
            };
            _sampler = Api.DeviceCreateSampler(Device, &samplerDescriptor);
            _shader = Gpu.CreateShaderModule("xr_panel.wgsl");

            var entries = stackalloc BindGroupLayoutEntry[3];
            entries[0] = new BindGroupLayoutEntry
            {
                Binding = 0, Visibility = ShaderStage.Vertex | ShaderStage.Fragment,
                Buffer = new BufferBindingLayout { Type = BufferBindingType.Uniform }
            };
            entries[1] = new BindGroupLayoutEntry
            {
                Binding = 1, Visibility = ShaderStage.Fragment, Sampler = new SamplerBindingLayout { Type = SamplerBindingType.Filtering }
            };
            entries[2] = new BindGroupLayoutEntry
            {
                Binding = 2, Visibility = ShaderStage.Fragment,
                Texture = new TextureBindingLayout { SampleType = TextureSampleType.Float, ViewDimension = TextureViewDimension.Dimension2D }
            };
            var layoutDescriptor = new BindGroupLayoutDescriptor { EntryCount = 3, Entries = entries };
            _layout = Api.DeviceCreateBindGroupLayout(Device, &layoutDescriptor);
            var layout = _layout;
            var pipelineLayoutDescriptor = new PipelineLayoutDescriptor { BindGroupLayoutCount = 1, BindGroupLayouts = &layout };
            _pipelineLayout = Api.DeviceCreatePipelineLayout(Device, &pipelineLayoutDescriptor);

            var vertexEntry = Marshal.StringToCoTaskMemUTF8("vs_main");
            var fragmentEntry = Marshal.StringToCoTaskMemUTF8("fs_main");
            try
            {
                // Premultiplied, as the UI renderer leaves its pixels.
                var blend = new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add }
                };
                var target = new ColorTargetState { Format = Gpu.SurfaceFormat, Blend = &blend, WriteMask = ColorWriteMask.All };
                var fragment = new FragmentState { Module = _shader, EntryPoint = (byte*)fragmentEntry, TargetCount = 1, Targets = &target };
                var pipelineDescriptor = new RenderPipelineDescriptor
                {
                    Layout = _pipelineLayout,
                    Vertex = new VertexState { Module = _shader, EntryPoint = (byte*)vertexEntry, BufferCount = 0 },
                    Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, CullMode = CullMode.None },
                    Multisample = new MultisampleState { Count = 1, Mask = uint.MaxValue },
                    Fragment = &fragment
                };
                _pipeline = Api.DeviceCreateRenderPipeline(Device, &pipelineDescriptor);
                if (_pipeline == null)
                {
                    throw new InvalidOperationException("Failed to create the VR panel pipeline.");
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(vertexEntry);
                Marshal.FreeCoTaskMem(fragmentEntry);
            }
        }

        private void ReleaseTexture()
        {
            if (_bindGroup != null) { Api.BindGroupRelease(_bindGroup); _bindGroup = null; }
            if (_view != null) { Api.TextureViewRelease(_view); _view = null; }
            if (_texture != null) { Api.TextureRelease(_texture); _texture = null; }
        }

        public override void Dispose()
        {
            ReleaseTexture();
            if (_pipeline != null) { Api.RenderPipelineRelease(_pipeline); _pipeline = null; }
            if (_pipelineLayout != null) { Api.PipelineLayoutRelease(_pipelineLayout); _pipelineLayout = null; }
            if (_layout != null) { Api.BindGroupLayoutRelease(_layout); _layout = null; }
            if (_shader != null) { Api.ShaderModuleRelease(_shader); _shader = null; }
            if (_sampler != null) { Api.SamplerRelease(_sampler); _sampler = null; }
            if (_uniform != null) { Api.BufferRelease(_uniform); _uniform = null; }
        }
    }
}
#endif
