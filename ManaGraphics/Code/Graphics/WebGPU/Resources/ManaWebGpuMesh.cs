using System.Runtime.InteropServices;
using System.Numerics;
using ManaCore.Graphics;
using ManaGraphics.Code.Graphics.Bindings;
using WebGpuBuffer = ManaGraphics.Code.Graphics.Bindings.Buffer;

namespace ManaGraphics.Code.Graphics.Resources
{
    internal unsafe sealed class ManaWebGpuMesh : ManaWebGpuDeviceObject, IManaGpuMesh
    {
        public const ulong VertexStride = (ulong)(sizeof(float) * (3 + 3 + 4 + 2));


        private WebGpuBuffer* _vertexBuffer;
        private WebGpuBuffer* _indexBuffer;

        public ManaGraphicsBackendKind Backend => ManaGraphicsBackendKind.WebGpu;
        public uint IndexCount { get; }
        public uint VertexCount { get; }

        private ManaWebGpuMesh(ManaWebGpuDevice gpu, WebGpuBuffer* vertexBuffer, WebGpuBuffer* indexBuffer, uint indexCount, uint vertexCount)
            : base(gpu)
        {
            _vertexBuffer = vertexBuffer;
            _indexBuffer = indexBuffer;
            IndexCount = indexCount;
            VertexCount = vertexCount;
        }

        public static ManaWebGpuMesh CreateFromMeshData(ManaWebGpuDevice gpu, ManaMeshCpuData meshData, string meshName)
        {
            var api = gpu.Api;
            var device = gpu.Device;
            var queue = gpu.Queue;
            var vertices = BuildVertices(meshData);

            var vertexBufferDescriptor = new BufferDescriptor
            {
                // CopySrc costs nothing functionally and lets mana_debug_readback_buffer (see
                // mana_webgpu.c) inspect this buffer's real GPU-side bytes during future debugging.
                Usage = BufferUsage.Vertex | BufferUsage.CopyDst | BufferUsage.CopySrc,
                Size = (ulong)vertices.Length * VertexStride
            };
            var vertexBuffer = api.DeviceCreateBuffer(device, &vertexBufferDescriptor);
            if (vertexBuffer == null)
            {
                throw new InvalidOperationException($"Failed to create WebGPU vertex buffer for mesh '{meshName}'.");
            }

            fixed (ManaWebGpuVertex* vertexPointer = vertices)
            {
                api.QueueWriteBuffer(queue, vertexBuffer, 0, vertexPointer, (nuint)vertexBufferDescriptor.Size);
            }

            var indexBufferDescriptor = new BufferDescriptor
            {
                Usage = BufferUsage.Index | BufferUsage.CopyDst,
                Size = (ulong)(meshData.Indexes.Length * sizeof(uint))
            };
            var indexBuffer = api.DeviceCreateBuffer(device, &indexBufferDescriptor);
            if (indexBuffer == null)
            {
                api.BufferRelease(vertexBuffer);
                throw new InvalidOperationException($"Failed to create WebGPU index buffer for mesh '{meshName}'.");
            }

            fixed (uint* indexPointer = meshData.Indexes)
            {
                api.QueueWriteBuffer(queue, indexBuffer, 0, indexPointer, (nuint)indexBufferDescriptor.Size);
            }

            return new ManaWebGpuMesh(gpu, vertexBuffer, indexBuffer, (uint)meshData.Indexes.Length, (uint)meshData.Positions.Length);
        }

        // Rewrites the existing buffers when the counts are unchanged (the caller checks); skinned meshes do this
        // every frame.
        public bool TryUpdateGeometryInPlace(Queue* queue, ManaMeshCpuData meshData)
        {
            if (_vertexBuffer == null || _indexBuffer == null ||
                meshData.Positions.Length != VertexCount ||
                meshData.Indexes.Length != IndexCount)
            {
                return false;
            }

            // Skins, dust and wheel marks come through here every frame: one array serves them all.
            var count = meshData.Positions.Length;
            if (s_rewrite == null || s_rewrite.Length < count)
            {
                s_rewrite = new ManaWebGpuVertex[count + count / 2];
            }
            FillVertices(meshData, s_rewrite.AsSpan(0, count));
            fixed (ManaWebGpuVertex* vertexPointer = s_rewrite)
            {
                Api.QueueWriteBuffer(queue, _vertexBuffer, 0, vertexPointer, (nuint)((ulong)count * VertexStride));
            }

            fixed (uint* indexPointer = meshData.Indexes)
            {
                Api.QueueWriteBuffer(queue, _indexBuffer, 0, indexPointer, (nuint)(meshData.Indexes.Length * sizeof(uint)));
            }

            return true;
        }

        [ThreadStatic] private static ManaWebGpuVertex[]? s_rewrite;

        private static ManaWebGpuVertex[] BuildVertices(ManaMeshCpuData meshData)
        {
            var vertices = new ManaWebGpuVertex[meshData.Positions.Length];
            FillVertices(meshData, vertices);
            return vertices;
        }

        private static void FillVertices(ManaMeshCpuData meshData, Span<ManaWebGpuVertex> vertices)
        {
            // Read as plain floats: iOS's AOT code loads a Vector3/Vector2 element with a 16-byte load, which ran off
            // the end of an array that ended at a page boundary and crashed (EXC_BAD_ACCESS here, after a level change).
            var positions = MemoryMarshal.Cast<Vector3, float>(meshData.Positions.AsSpan());
            var hasNormals = meshData.Normals.Length == meshData.Positions.Length;
            var normals = MemoryMarshal.Cast<Vector3, float>(meshData.Normals.AsSpan());
            var hasUvs = meshData.TextureCoordinates0.Length == meshData.Positions.Length;
            var uvs = MemoryMarshal.Cast<Vector2, float>(meshData.TextureCoordinates0.AsSpan());
            var colors = meshData.Colors;
            if (meshData.ShaderColors is { } shaderColors && shaderColors.Length == meshData.Positions.Length)
            {
                colors = shaderColors;
            }
            var hasColors = colors.Length == meshData.Positions.Length;

            for (var i = 0; i < vertices.Length; i++)
            {
                var color = hasColors ? colors[i] : Vector4.One;
                var uv = hasUvs ? new Vector2(uvs[i * 2], uvs[i * 2 + 1]) : Vector2.Zero;
                var normal = hasNormals ? new Vector3(normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2]) : Vector3.UnitY;
                var position = new Vector3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]);
                vertices[i] = new ManaWebGpuVertex(position, normal, color, uv);
            }
        }

        public void Draw(RenderPassEncoder* renderPass)
        {
            if (_vertexBuffer == null || _indexBuffer == null || IndexCount == 0)
            {
                return;
            }

            Api.RenderPassEncoderSetVertexBuffer(renderPass, 0, _vertexBuffer, 0, ulong.MaxValue);
            Api.RenderPassEncoderSetIndexBuffer(renderPass, _indexBuffer, IndexFormat.Uint32, 0, ulong.MaxValue);
            ManaCore.Diagnostics.ManaProfileCapture.Draw(IndexCount / 3, 1);
            Api.RenderPassEncoderDrawIndexed(renderPass, IndexCount, 1, 0, 0, 0);
        }

        /// <summary>Draws <paramref name="instances"/> copies at once; the shader tells them apart by instance_index.</summary>
        public void DrawInstanced(RenderPassEncoder* renderPass, uint instances)
        {
            if (_vertexBuffer == null || _indexBuffer == null || IndexCount == 0 || instances == 0)
            {
                return;
            }

            Api.RenderPassEncoderSetVertexBuffer(renderPass, 0, _vertexBuffer, 0, ulong.MaxValue);
            Api.RenderPassEncoderSetIndexBuffer(renderPass, _indexBuffer, IndexFormat.Uint32, 0, ulong.MaxValue);
            ManaCore.Diagnostics.ManaProfileCapture.Draw(IndexCount / 3, instances);
            Api.RenderPassEncoderDrawIndexed(renderPass, IndexCount, instances, 0, 0, 0);
        }

        // Draws this mesh's vertices through another index buffer: the wireframe overlay's edge list.
        public void DrawWithIndexBuffer(RenderPassEncoder* renderPass, WebGpuBuffer* indexBuffer, uint indexCount)
        {
            if (_vertexBuffer == null || indexBuffer == null || indexCount == 0)
            {
                return;
            }

            Api.RenderPassEncoderSetVertexBuffer(renderPass, 0, _vertexBuffer, 0, ulong.MaxValue);
            Api.RenderPassEncoderSetIndexBuffer(renderPass, indexBuffer, IndexFormat.Uint32, 0, ulong.MaxValue);
            ManaCore.Diagnostics.ManaProfileCapture.Draw(indexCount / 3, 1);
            Api.RenderPassEncoderDrawIndexed(renderPass, indexCount, 1, 0, 0, 0);
        }

        public override void Dispose()
        {
            if (_indexBuffer != null)
            {
                Api.BufferRelease(_indexBuffer);
                _indexBuffer = null;
            }

            if (_vertexBuffer != null)
            {
                Api.BufferRelease(_vertexBuffer);
                _vertexBuffer = null;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct ManaWebGpuVertex
        {
            public readonly Vector3 Position;
            public readonly Vector3 Normal;
            public readonly Vector4 Color;
            public readonly Vector2 TexCoord0;

            public ManaWebGpuVertex(Vector3 position, Vector3 normal, Vector4 color, Vector2 texCoord0)
            {
                Position = position;
                Normal = normal;
                Color = color;
                TexCoord0 = texCoord0;
            }
        }
    }
}
