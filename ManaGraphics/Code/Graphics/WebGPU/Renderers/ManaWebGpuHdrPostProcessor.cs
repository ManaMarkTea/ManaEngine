using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Maths;
using ManaCore.Graphics;
using ManaGraphics.Code.Graphics.Bindings;
using WebGpuBuffer = ManaGraphics.Code.Graphics.Bindings.Buffer;
#if !MANA_BROWSER
#endif

namespace ManaGraphics.Code.Graphics.Renderers
{
    internal unsafe sealed class ManaWebGpuHdrPostProcessor : ManaWebGpuDeviceObject
    {
        private readonly TextureFormat _surfaceFormat;
        private readonly TextureFormat _sceneFormat = TextureFormat.RGBA16Float;
        private readonly ShaderModule* _shaderModule;
        private readonly Sampler* _sampler;

        // The colour grade (hdr_tonemap.wgsl's Grade), rewritten only when the level's ColorGrade changes.
        private readonly WebGpuBuffer* _gradeBuffer;
        private ManaColorGradeSettings? _grade;
        private bool _gradeWritten;

        [StructLayout(LayoutKind.Sequential)]
        private struct GradeUniform
        {
            public Vector4 Balance;     // temperature, tint, contrast, saturation
            public Vector4 Shadows;     // lift rgb, vibrance
            public Vector4 Highlights;  // gain rgb, vignette
            public Vector4 Bloom;       // bloom strength, exposure multiplier, unused, unused
        }

        // Shared Bind Group Layout and Pipeline Layout
        private readonly BindGroupLayout* _bindGroupLayout;
        private readonly PipelineLayout* _pipelineLayout;

        // Pipelines
        private readonly RenderPipeline* _brightPipeline;
        private readonly RenderPipeline* _blurHPipeline;
        private readonly RenderPipeline* _blurVPipeline;
        private readonly RenderPipeline* _shrinkPipeline;
        private readonly RenderPipeline* _gatherPipeline;
        private readonly RenderPipeline* _combinePipeline;
        private readonly RenderPipeline* _plainPipeline;
        // SMAA's input: the tone map alone, into a texture of the window's format (made on first use).
        private RenderPipeline* _tonemapPipeline;

        // For a scene drawn smaller than the window (ManaSceneScale): the finished picture at the scene's size, and its
        // enlarging. FXAA tone-maps five to nine reads a pixel, so it runs over the fewer pixels. Made on first use.
        private RenderPipeline* _enlargePipeline;
        private Texture* _finishedTexture;
        private TextureView* _finishedView;
        // The tone-mapped scene FXAA reads, at the scene's size (fs_smooth).
        private RenderPipeline* _smoothPipeline;
        private BindGroup* _smoothBindGroup;
        private Texture* _mappedTexture;
        private TextureView* _mappedView;
        private BindGroup* _enlargeBindGroup;
        private Vector2D<int> _sceneSize;

        // Textures & Views (Full Res Scene, 1/4 Res Bloom A & B)
        private Texture* _sceneTexture;
        private TextureView* _sceneTextureView;
        private Texture* _outlineMaskTexture;
        private TextureView* _outlineMaskView;
        private Texture* _bloomTextureA;
        private TextureView* _bloomViewA;
        private Texture* _bloomTextureB;
        private TextureView* _bloomViewB;

        // The wide halo's small picture: as many rows whatever the window's size, so the halo is the same share of the screen.
        private const int WideBloomRows = 72;
        private Texture* _wideTextureA;
        private TextureView* _wideViewA;
        private Texture* _wideTextureB;
        private TextureView* _wideViewB;

        // Bind Groups
        private BindGroup* _brightBindGroup;
        private BindGroup* _blurHBindGroup;
        private BindGroup* _blurVBindGroup;
        private BindGroup* _wideBlurHBindGroup;
        private BindGroup* _wideBlurVBindGroup;
        private BindGroup* _combineBindGroup;

        public ManaWebGpuHdrPostProcessor(ManaWebGpuDevice gpu, TextureFormat surfaceFormat, string shaderPath)
            : base(gpu)
        {
            _surfaceFormat = surfaceFormat;
            _sampler = CreateSampler();
            var bufferDescriptor = new BufferDescriptor { Usage = BufferUsage.Uniform | BufferUsage.CopyDst, Size = (ulong)sizeof(GradeUniform) };
            _gradeBuffer = Api.DeviceCreateBuffer(Device, &bufferDescriptor);
            if (_gradeBuffer == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU colour grade buffer.");
            }
            WriteGrade(null);

            _bindGroupLayout = CreateBindGroupLayout();
            _pipelineLayout = CreatePipelineLayout();
            
            _shaderModule = CreateShaderModule(shaderPath);
            
            _brightPipeline = CreatePipeline(_pipelineLayout, "fs_bright", _sceneFormat);
            _blurHPipeline = CreatePipeline(_pipelineLayout, "fs_blur_h", _sceneFormat);
            _blurVPipeline = CreatePipeline(_pipelineLayout, "fs_blur_v", _sceneFormat);
            _shrinkPipeline = CreatePipeline(_pipelineLayout, "fs_shrink", _sceneFormat);
            _gatherPipeline = CreatePipeline(_pipelineLayout, "fs_gather", _sceneFormat);
            _combinePipeline = CreatePipeline(_pipelineLayout, "fs_main", _surfaceFormat);
            _plainPipeline = CreatePipeline(_pipelineLayout, "fs_plain", _surfaceFormat);
        }

        public TextureFormat SceneFormat => _sceneFormat;

        public TextureView* SceneTextureView => _sceneTextureView;
        public TextureView* OutlineMaskView => _outlineMaskView;

        public void Resize(Vector2D<int> framebufferSize)
        {
            if (framebufferSize.X <= 0 || framebufferSize.Y <= 0)
            {
                return;
            }

            ReleaseSceneTarget();
            _sceneSize = framebufferSize;
            CreateSceneTarget(framebufferSize);
            CreateBindGroups();
        }

        /// <summary>The bloom and the tone map's grade for this frame: null shows the picture as drawn.</summary>
        public void Process(CommandEncoder* commandEncoder, ManaColorGradeSettings? grade)
        {
            if (!_gradeWritten || !Equals(grade, _grade))
            {
                WriteGrade(grade);
            }
            Process(commandEncoder);
        }

        private void WriteGrade(ManaColorGradeSettings? grade)
        {
            var settings = grade ?? new ManaColorGradeSettings();
            var uniform = new GradeUniform
            {
                Balance = new Vector4(settings.Temperature, settings.Tint, settings.Contrast, settings.Saturation),
                Shadows = new Vector4(settings.Shadows, settings.Vibrance),
                Highlights = new Vector4(settings.Highlights, settings.Vignette),
                Bloom = new Vector4(settings.Bloom, MathF.Pow(2.0f, settings.Exposure), 0.0f, 0.0f)
            };
            Api.QueueWriteBuffer(Queue, _gradeBuffer, 0, &uniform, (nuint)sizeof(GradeUniform));
            _grade = grade;
            _gradeWritten = true;
        }

        public void Process(CommandEncoder* commandEncoder)
        {
            if (commandEncoder == null || _brightPipeline == null || _brightBindGroup == null)
            {
                return;
            }

            EncodeBloomPass(commandEncoder, _bloomViewA, _brightPipeline, _brightBindGroup);
            // The wide halo, made small: cheap however far it reaches.
            EncodeBloomPass(commandEncoder, _wideViewA, _shrinkPipeline, _blurHBindGroup);
            EncodeBloomPass(commandEncoder, _wideViewB, _blurHPipeline, _wideBlurHBindGroup);
            EncodeBloomPass(commandEncoder, _wideViewA, _blurVPipeline, _wideBlurVBindGroup);
            // The tight one, taking the wide one in as it finishes.
            EncodeBloomPass(commandEncoder, _bloomViewB, _blurHPipeline, _blurHBindGroup);
            EncodeBloomPass(commandEncoder, _bloomViewA, _gatherPipeline, _blurVBindGroup);
        }

        private void EncodeBloomPass(CommandEncoder* encoder, TextureView* target, RenderPipeline* pipeline, BindGroup* source)
        {
            var colorAttachment = new RenderPassColorAttachment
            {
                View = target,
                LoadOp = LoadOp.Clear,
                StoreOp = StoreOp.Store,
                ClearValue = new Color { R = 0.0, G = 0.0, B = 0.0, A = 1.0 }
            };
            var passDescriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &colorAttachment };
            Gpu.PassTimer.Time("Bloom", &passDescriptor);
            var pass = Api.CommandEncoderBeginRenderPass(encoder, &passDescriptor);
            Api.RenderPassEncoderSetPipeline(pass, pipeline);
            Api.RenderPassEncoderSetBindGroup(pass, 0, source, 0, null);
            Api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
            Api.RenderPassEncoderEnd(pass);
            Api.RenderPassEncoderRelease(pass);
        }

        /// <summary>The tone-mapped scene, bloom and all, into <paramref name="target"/> (the window's format): SMAA's input.</summary>
        public void EncodeTonemap(CommandEncoder* encoder, TextureView* target)
        {
            if (_combineBindGroup == null)
            {
                return;
            }
            if (_tonemapPipeline == null)
            {
                _tonemapPipeline = CreatePipeline(_pipelineLayout, "fs_tonemap", _surfaceFormat);
            }
            var colorAttachment = new RenderPassColorAttachment
            {
                View = target,
                LoadOp = LoadOp.Clear,
                StoreOp = StoreOp.Store,
                ClearValue = new Color { R = 0.0, G = 0.0, B = 0.0, A = 1.0 }
            };
            var passDescriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &colorAttachment };
            Gpu.PassTimer.Time("Tone Map", &passDescriptor);
            var pass = Api.CommandEncoderBeginRenderPass(encoder, &passDescriptor);
            Api.RenderPassEncoderSetPipeline(pass, _tonemapPipeline);
            Api.RenderPassEncoderSetBindGroup(pass, 0, _combineBindGroup, 0, null);
            Api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
            Api.RenderPassEncoderEnd(pass);
            Api.RenderPassEncoderRelease(pass);
        }

        /// <summary>The finished picture (tone map, bloom, FXAA, outline) at the scene's own size, for <see cref="DrawEnlarged"/>.</summary>
        public void EncodeFinished(CommandEncoder* encoder, bool fxaa)
        {
            if (_combineBindGroup == null)
            {
                return;
            }
            if (_enlargePipeline == null)
            {
                _enlargePipeline = CreatePipeline(_pipelineLayout, "fs_enlarge", _surfaceFormat);
            }
            if (_finishedView == null)
            {
                var (texture, view, group) = CreatePictureTarget("Finished scene enlarged");
                _finishedTexture = (Texture*)texture;
                _finishedView = (TextureView*)view;
                _enlargeBindGroup = (BindGroup*)group;
            }
            if (fxaa)
            {
                EncodeMapped(encoder);
            }
            var colorAttachment = new RenderPassColorAttachment
            {
                View = _finishedView,
                LoadOp = LoadOp.Clear,
                StoreOp = StoreOp.Store,
                ClearValue = new Color { R = 0.0, G = 0.0, B = 0.0, A = 1.0 }
            };
            var passDescriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &colorAttachment };
            Gpu.PassTimer.Time("Tone Map", &passDescriptor);
            var pass = Api.CommandEncoderBeginRenderPass(encoder, &passDescriptor);
            if (fxaa)
            {
                DrawSmoothed(pass);
            }
            else
            {
                Draw(pass, fxaa: false);
            }
            Api.RenderPassEncoderEnd(pass);
            Api.RenderPassEncoderRelease(pass);
        }

        /// <summary>The tone-mapped scene at its own size, for <see cref="DrawSmoothed"/>.</summary>
        public void EncodeMapped(CommandEncoder* encoder)
        {
            if (_combineBindGroup == null)
            {
                return;
            }
            if (_smoothPipeline == null)
            {
                _smoothPipeline = CreatePipeline(_pipelineLayout, "fs_smooth", _surfaceFormat);
            }
            if (_mappedView == null)
            {
                var (texture, view, group) = CreatePictureTarget("Tone-mapped scene smoothed");
                _mappedTexture = (Texture*)texture;
                _mappedView = (TextureView*)view;
                _smoothBindGroup = (BindGroup*)group;
            }
            EncodeTonemap(encoder, _mappedView);
        }

        /// <summary>FXAA over the picture of <see cref="EncodeMapped"/>, with the outline on top.</summary>
        public void DrawSmoothed(RenderPassEncoder* renderPass)
        {
            if (_smoothPipeline == null || _smoothBindGroup == null)
            {
                return;
            }
            Api.RenderPassEncoderSetPipeline(renderPass, _smoothPipeline);
            Api.RenderPassEncoderSetBindGroup(renderPass, 0, _smoothBindGroup, 0, null);
            Api.RenderPassEncoderDraw(renderPass, 3, 1, 0, 0);
        }

        /// <summary>The picture of <see cref="EncodeFinished"/>, scaled to the pass.</summary>
        public void DrawEnlarged(RenderPassEncoder* renderPass)
        {
            if (_enlargePipeline == null || _enlargeBindGroup == null)
            {
                return;
            }
            Api.RenderPassEncoderSetPipeline(renderPass, _enlargePipeline);
            Api.RenderPassEncoderSetBindGroup(renderPass, 0, _enlargeBindGroup, 0, null);
            Api.RenderPassEncoderDraw(renderPass, 3, 1, 0, 0);
        }

        // A picture in the window's format at the scene's size, and the group that reads it as the tone map reads the scene.
        private (nint Texture, nint View, nint Group) CreatePictureTarget(string label)
        {
            var descriptor = new TextureDescriptor
            {
                Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                Dimension = TextureDimension.Dimension2D,
                Size = new Extent3D { Width = (uint)_sceneSize.X, Height = (uint)_sceneSize.Y, DepthOrArrayLayers = 1 },
                Format = _surfaceFormat,
                MipLevelCount = 1,
                SampleCount = 1
            };
            var texture = Api.DeviceCreateTexture(Device, &descriptor);
            if (texture == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU picture texture.");
            }
            var view = Api.TextureCreateView(texture, null);
            if (view == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU picture texture view.");
            }
            var entries = stackalloc BindGroupEntry[5];
            entries[0] = new BindGroupEntry { Binding = 0, Sampler = _sampler };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = view };
            entries[2] = new BindGroupEntry { Binding = 2, TextureView = _bloomViewA }; // dummy
            entries[3] = new BindGroupEntry { Binding = 3, TextureView = _outlineMaskView };
            entries[4] = new BindGroupEntry { Binding = 4, Buffer = _gradeBuffer, Size = (ulong)sizeof(GradeUniform) };
            var groupDescriptor = new BindGroupDescriptor { Layout = _bindGroupLayout, EntryCount = 5, Entries = entries };
            return ((nint)texture, (nint)view, (nint)CreateLabeledBindGroup(label, &groupDescriptor));
        }

        private void ReleasePictureTargets()
        {
            if (_enlargeBindGroup != null)
            {
                Api.BindGroupRelease(_enlargeBindGroup);
                _enlargeBindGroup = null;
            }
            if (_finishedView != null)
            {
                Api.TextureViewRelease(_finishedView);
                _finishedView = null;
            }
            if (_finishedTexture != null)
            {
                Api.TextureRelease(_finishedTexture);
                _finishedTexture = null;
            }
            if (_smoothBindGroup != null)
            {
                Api.BindGroupRelease(_smoothBindGroup);
                _smoothBindGroup = null;
            }
            if (_mappedView != null)
            {
                Api.TextureViewRelease(_mappedView);
                _mappedView = null;
            }
            if (_mappedTexture != null)
            {
                Api.TextureRelease(_mappedTexture);
                _mappedTexture = null;
            }
        }

        /// <param name="fxaa">FXAA on the way out; off when anti-aliasing is off or done elsewhere.</param>
        public void Draw(RenderPassEncoder* renderPass, bool fxaa = true)
        {
            if (renderPass == null || _combinePipeline == null || _plainPipeline == null || _combineBindGroup == null)
            {
                return;
            }

            if (fxaa)
            {
                Api.RenderPassEncoderSetPipeline(renderPass, _combinePipeline);
            }
            else
            {
                Api.RenderPassEncoderSetPipeline(renderPass, _plainPipeline);
            }
            Api.RenderPassEncoderSetBindGroup(renderPass, 0, _combineBindGroup, 0, null);
            Api.RenderPassEncoderDraw(renderPass, 3, 1, 0, 0);
        }

        public override void Dispose()
        {
            ReleaseSceneTarget();

            if (_combinePipeline != null) Api.RenderPipelineRelease(_combinePipeline);
            if (_plainPipeline != null) Api.RenderPipelineRelease(_plainPipeline);
            if (_tonemapPipeline != null) Api.RenderPipelineRelease(_tonemapPipeline);
            if (_enlargePipeline != null) Api.RenderPipelineRelease(_enlargePipeline);
            if (_smoothPipeline != null) Api.RenderPipelineRelease(_smoothPipeline);
            if (_gatherPipeline != null) Api.RenderPipelineRelease(_gatherPipeline);
            if (_shrinkPipeline != null) Api.RenderPipelineRelease(_shrinkPipeline);
            if (_blurVPipeline != null) Api.RenderPipelineRelease(_blurVPipeline);
            if (_blurHPipeline != null) Api.RenderPipelineRelease(_blurHPipeline);
            if (_brightPipeline != null) Api.RenderPipelineRelease(_brightPipeline);

            if (_pipelineLayout != null) Api.PipelineLayoutRelease(_pipelineLayout);
            if (_bindGroupLayout != null) Api.BindGroupLayoutRelease(_bindGroupLayout);

            if (_sampler != null) Api.SamplerRelease(_sampler);
            if (_gradeBuffer != null) Api.BufferRelease(_gradeBuffer);
            if (_shaderModule != null) Api.ShaderModuleRelease(_shaderModule);
        }

        private void CreateSceneTarget(Vector2D<int> framebufferSize)
        {
            // Full res scene texture
            var textureDescriptor = new TextureDescriptor
            {
                Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                Dimension = TextureDimension.Dimension2D,
                Size = new Extent3D
                {
                    Width = (uint)framebufferSize.X,
                    Height = (uint)framebufferSize.Y,
                    DepthOrArrayLayers = 1
                },
                Format = _sceneFormat,
                MipLevelCount = 1,
                SampleCount = 1
            };

            _sceneTexture = Api.DeviceCreateTexture(Device, &textureDescriptor);
            if (_sceneTexture == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU HDR scene texture.");
            }

            var viewDescriptor = new TextureViewDescriptor
            {
                Format = _sceneFormat,
                Dimension = TextureViewDimension.Dimension2D,
                MipLevelCount = 1,
                ArrayLayerCount = 1,
                Aspect = TextureAspect.All
            };

            _sceneTextureView = Api.TextureCreateView(_sceneTexture, &viewDescriptor);
            if (_sceneTextureView == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU HDR scene texture view.");
            }

            var outlineMaskDescriptor = textureDescriptor;
            outlineMaskDescriptor.Format = TextureFormat.RGBA8Unorm;
            _outlineMaskTexture = Api.DeviceCreateTexture(Device, &outlineMaskDescriptor);
            if (_outlineMaskTexture == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU outline mask texture.");
            }

            var outlineMaskViewDescriptor = viewDescriptor;
            outlineMaskViewDescriptor.Format = TextureFormat.RGBA8Unorm;
            _outlineMaskView = Api.TextureCreateView(_outlineMaskTexture, &outlineMaskViewDescriptor);
            if (_outlineMaskView == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU outline mask texture view.");
            }

            // A quarter of the window's size, so a scene drawn finer than it has halos as wide.
            var shrink = 4.0f * MathF.Max(1.0f, ManaSceneScale.Effective);
            var bloomWidth = (uint)Math.Max(1, (int)(framebufferSize.X / shrink));
            var bloomHeight = (uint)Math.Max(1, (int)(framebufferSize.Y / shrink));

            var bloomDescriptor = new TextureDescriptor
            {
                Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                Dimension = TextureDimension.Dimension2D,
                Size = new Extent3D
                {
                    Width = bloomWidth,
                    Height = bloomHeight,
                    DepthOrArrayLayers = 1
                },
                Format = _sceneFormat,
                MipLevelCount = 1,
                SampleCount = 1
            };

            _bloomTextureA = Api.DeviceCreateTexture(Device, &bloomDescriptor);
            if (_bloomTextureA == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU bloom texture A.");
            }

            _bloomTextureB = Api.DeviceCreateTexture(Device, &bloomDescriptor);
            if (_bloomTextureB == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU bloom texture B.");
            }

            _bloomViewA = Api.TextureCreateView(_bloomTextureA, &viewDescriptor);
            if (_bloomViewA == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU bloom view A.");
            }

            _bloomViewB = Api.TextureCreateView(_bloomTextureB, &viewDescriptor);
            if (_bloomViewB == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU bloom view B.");
            }

            var wideRows = Math.Min(WideBloomRows, bloomHeight);
            bloomDescriptor.Size = new Extent3D
            {
                Width = (uint)Math.Max(1, (int)MathF.Round(framebufferSize.X * (float)wideRows / framebufferSize.Y)),
                Height = wideRows,
                DepthOrArrayLayers = 1
            };
            _wideTextureA = Api.DeviceCreateTexture(Device, &bloomDescriptor);
            _wideTextureB = Api.DeviceCreateTexture(Device, &bloomDescriptor);
            if (_wideTextureA == null || _wideTextureB == null)
            {
                throw new InvalidOperationException("Failed to create the WebGPU wide bloom textures.");
            }
            _wideViewA = Api.TextureCreateView(_wideTextureA, &viewDescriptor);
            _wideViewB = Api.TextureCreateView(_wideTextureB, &viewDescriptor);
            if (_wideViewA == null || _wideViewB == null)
            {
                throw new InvalidOperationException("Failed to create the WebGPU wide bloom views.");
            }
        }

        private void ReleaseSceneTarget()
        {
            ReleasePictureTargets();
            ReleaseBindGroups();

            if (_outlineMaskView != null)
            {
                Api.TextureViewRelease(_outlineMaskView);
                _outlineMaskView = null;
            }

            if (_outlineMaskTexture != null)
            {
                Api.TextureRelease(_outlineMaskTexture);
                _outlineMaskTexture = null;
            }

            if (_wideViewB != null)
            {
                Api.TextureViewRelease(_wideViewB);
                _wideViewB = null;
            }

            if (_wideViewA != null)
            {
                Api.TextureViewRelease(_wideViewA);
                _wideViewA = null;
            }

            if (_wideTextureB != null)
            {
                Api.TextureRelease(_wideTextureB);
                _wideTextureB = null;
            }

            if (_wideTextureA != null)
            {
                Api.TextureRelease(_wideTextureA);
                _wideTextureA = null;
            }

            if (_bloomViewB != null)
            {
                Api.TextureViewRelease(_bloomViewB);
                _bloomViewB = null;
            }

            if (_bloomTextureB != null)
            {
                Api.TextureRelease(_bloomTextureB);
                _bloomTextureB = null;
            }

            if (_bloomViewA != null)
            {
                Api.TextureViewRelease(_bloomViewA);
                _bloomViewA = null;
            }

            if (_bloomTextureA != null)
            {
                Api.TextureRelease(_bloomTextureA);
                _bloomTextureA = null;
            }

            if (_sceneTextureView != null)
            {
                Api.TextureViewRelease(_sceneTextureView);
                _sceneTextureView = null;
            }

            if (_sceneTexture != null)
            {
                Api.TextureRelease(_sceneTexture);
                _sceneTexture = null;
            }
        }

        private Sampler* CreateSampler()
        {
            var descriptor = new SamplerDescriptor
            {
                AddressModeU = AddressMode.ClampToEdge,
                AddressModeV = AddressMode.ClampToEdge,
                AddressModeW = AddressMode.ClampToEdge,
                MagFilter = FilterMode.Linear,
                MinFilter = FilterMode.Linear,
                MipmapFilter = MipmapFilterMode.Nearest,
                LodMinClamp = 0.0f,
                LodMaxClamp = 1.0f,
                Compare = CompareFunction.Undefined,
                MaxAnisotropy = 1
            };

            var sampler = Api.DeviceCreateSampler(Device, &descriptor);
            if (sampler == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU tone-map sampler.");
            }

            return sampler;
        }

        private BindGroupLayout* CreateBindGroupLayout()
        {
            var samplerEntry = new BindGroupLayoutEntry
            {
                Binding = 0,
                Visibility = ShaderStage.Fragment,
                Sampler = new SamplerBindingLayout
                {
                    Type = SamplerBindingType.Filtering
                }
            };

            var textureEntry1 = new BindGroupLayoutEntry
            {
                Binding = 1,
                Visibility = ShaderStage.Fragment,
                Texture = new TextureBindingLayout
                {
                    SampleType = TextureSampleType.Float,
                    ViewDimension = TextureViewDimension.Dimension2D,
                    Multisampled = false
                }
            };

            var textureEntry2 = new BindGroupLayoutEntry
            {
                Binding = 2,
                Visibility = ShaderStage.Fragment,
                Texture = new TextureBindingLayout
                {
                    SampleType = TextureSampleType.Float,
                    ViewDimension = TextureViewDimension.Dimension2D,
                    Multisampled = false
                }
            };

            var outlineMaskEntry = textureEntry2;
            outlineMaskEntry.Binding = 3;

            var gradeEntry = new BindGroupLayoutEntry
            {
                Binding = 4,
                Visibility = ShaderStage.Fragment,
                Buffer = new BufferBindingLayout { Type = BufferBindingType.Uniform, MinBindingSize = (ulong)sizeof(GradeUniform) }
            };

            var entries = stackalloc BindGroupLayoutEntry[5];
            entries[0] = samplerEntry;
            entries[1] = textureEntry1;
            entries[2] = textureEntry2;
            entries[3] = outlineMaskEntry;
            entries[4] = gradeEntry;

            var descriptor = new BindGroupLayoutDescriptor
            {
                EntryCount = 5,
                Entries = entries
            };

            var layout = Api.DeviceCreateBindGroupLayout(Device, &descriptor);
            if (layout == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU tone-map bind group layout.");
            }

            return layout;
        }

        private PipelineLayout* CreatePipelineLayout()
        {
            var bindGroupLayout = _bindGroupLayout;
            var descriptor = new PipelineLayoutDescriptor
            {
                BindGroupLayoutCount = 1,
                BindGroupLayouts = &bindGroupLayout
            };

            var layout = Api.DeviceCreatePipelineLayout(Device, &descriptor);
            if (layout == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU tone-map pipeline layout.");
            }

            return layout;
        }

        private ShaderModule* CreateShaderModule(string shaderPath)
        {
            var source = ManaWgslPreprocessor.LoadResolved(shaderPath);
            nint sourcePointer = Marshal.StringToCoTaskMemUTF8(source);

            try
            {
                var wgslDescriptor = new ShaderSourceWGSL
                {
                    Chain = new ChainedStruct
                    {
                        SType = SType.ShaderSourceWGSL
                    },
                    Code = (byte*)sourcePointer
                };

                var shaderDescriptor = new ShaderModuleDescriptor
                {
                    NextInChain = &wgslDescriptor.Chain
                };

                var shaderModule = Api.DeviceCreateShaderModule(Device, &shaderDescriptor);
                if (shaderModule == null)
                {
                    throw new InvalidOperationException($"Failed to create WebGPU tone-map shader module from {shaderPath}.");
                }

                return shaderModule;
            }
            finally
            {
                Marshal.FreeCoTaskMem(sourcePointer);
            }
        }

        private RenderPipeline* CreatePipeline(
            PipelineLayout* layout,
            string entryPoint,
            TextureFormat outputFormat)
        {
            nint vertexEntryPoint = Marshal.StringToCoTaskMemUTF8("vs_main");
            nint fragmentEntryPoint = Marshal.StringToCoTaskMemUTF8(entryPoint);
            try
            {
                var vertexState = new VertexState
                {
                    Module = _shaderModule,
                    EntryPoint = (byte*)vertexEntryPoint,
                    BufferCount = 0,
                    Buffers = null
                };

                var blendState = new BlendState
                {
                    Color = new BlendComponent
                    {
                        Operation = BlendOperation.Add,
                        SrcFactor = BlendFactor.One,
                        DstFactor = BlendFactor.Zero
                    },
                    Alpha = new BlendComponent
                    {
                        Operation = BlendOperation.Add,
                        SrcFactor = BlendFactor.One,
                        DstFactor = BlendFactor.Zero
                    }
                };

                var colorTarget = new ColorTargetState
                {
                    Format = outputFormat,
                    Blend = &blendState,
                    WriteMask = ColorWriteMask.All
                };

                var fragmentState = new FragmentState
                {
                    Module = _shaderModule,
                    EntryPoint = (byte*)fragmentEntryPoint,
                    TargetCount = 1,
                    Targets = &colorTarget
                };

                var descriptor = new RenderPipelineDescriptor
                {
                    Layout = layout,
                    Vertex = vertexState,
                    Primitive = new PrimitiveState
                    {
                        Topology = PrimitiveTopology.TriangleList,
                        StripIndexFormat = IndexFormat.Undefined,
                        FrontFace = FrontFace.CCW,
                        CullMode = CullMode.None
                    },
                    Multisample = new MultisampleState
                    {
                        Count = 1,
                        Mask = uint.MaxValue
                    },
                    DepthStencil = null,
                    Fragment = &fragmentState
                };

                var pipeline = Api.DeviceCreateRenderPipeline(Device, &descriptor);
                if (pipeline == null)
                {
                    throw new InvalidOperationException($"Failed to create WebGPU pipeline for '{entryPoint}'.");
                }

                return pipeline;
            }
            finally
            {
                Marshal.FreeCoTaskMem(vertexEntryPoint);
                Marshal.FreeCoTaskMem(fragmentEntryPoint);
            }
        }

        private void CreateBindGroups()
        {
            if (_sceneTextureView == null || _bloomViewA == null || _bloomViewB == null || _wideViewA == null || _wideViewB == null || _outlineMaskView == null)
            {
                return;
            }

            ReleaseBindGroups();

            _brightBindGroup = CreateReadGroup("HDR bloom extraction", _sceneTextureView, _sceneTextureView);
            _blurHBindGroup = CreateReadGroup("HDR bloom horizontal blur", _bloomViewA, _bloomViewA);
            _blurVBindGroup = CreateReadGroup("HDR bloom vertical blur", _bloomViewB, _wideViewA);
            _wideBlurHBindGroup = CreateReadGroup("HDR wide bloom horizontal blur", _wideViewA, _wideViewA);
            _wideBlurVBindGroup = CreateReadGroup("HDR wide bloom vertical blur", _wideViewB, _wideViewB);
            _combineBindGroup = CreateReadGroup("HDR tone map and FXAA", _sceneTextureView, _bloomViewA);
        }

        /// <summary>What a pass reads: <paramref name="picture"/>, and <paramref name="bloom"/> where it takes a second one (else the same again).</summary>
        private BindGroup* CreateReadGroup(string name, TextureView* picture, TextureView* bloom)
        {
            var entries = stackalloc BindGroupEntry[5];
            entries[0] = new BindGroupEntry { Binding = 0, Sampler = _sampler };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = picture };
            entries[2] = new BindGroupEntry { Binding = 2, TextureView = bloom };
            entries[3] = new BindGroupEntry { Binding = 3, TextureView = _outlineMaskView };
            entries[4] = new BindGroupEntry { Binding = 4, Buffer = _gradeBuffer, Size = (ulong)sizeof(GradeUniform) };
            var descriptor = new BindGroupDescriptor { Layout = _bindGroupLayout, EntryCount = 5, Entries = entries };
            return CreateLabeledBindGroup(name, &descriptor);
        }

        private BindGroup* CreateLabeledBindGroup(string name, BindGroupDescriptor* descriptor)
        {
            var label = Marshal.StringToCoTaskMemUTF8(name);
            try
            {
                descriptor->Label = (byte*)label;
                return Api.DeviceCreateBindGroup(Device, descriptor);
            }
            finally
            {
                Marshal.FreeCoTaskMem(label);
            }
        }

        private void ReleaseBindGroups()
        {
            if (_combineBindGroup != null)
            {
                Api.BindGroupRelease(_combineBindGroup);
                _combineBindGroup = null;
            }

            if (_wideBlurVBindGroup != null)
            {
                Api.BindGroupRelease(_wideBlurVBindGroup);
                _wideBlurVBindGroup = null;
            }

            if (_wideBlurHBindGroup != null)
            {
                Api.BindGroupRelease(_wideBlurHBindGroup);
                _wideBlurHBindGroup = null;
            }

            if (_blurVBindGroup != null)
            {
                Api.BindGroupRelease(_blurVBindGroup);
                _blurVBindGroup = null;
            }

            if (_blurHBindGroup != null)
            {
                Api.BindGroupRelease(_blurHBindGroup);
                _blurHBindGroup = null;
            }

            if (_brightBindGroup != null)
            {
                Api.BindGroupRelease(_brightBindGroup);
                _brightBindGroup = null;
            }
        }
    }
}
