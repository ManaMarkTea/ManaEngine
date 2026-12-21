using ManaCore.Graphics;
using Mana.Code.ManaShaders;
using Mana.Code.Materials;

namespace Mana.Code.Shapes
{
    /// <summary>
    /// A sprite stack: a picture's slices laid flat (facing +Y) one above another, bottom slice first, so the pile
    /// reads as a solid object from above -- pixel art cross-sections turned into a model. Each slice is drawn
    /// <see cref="Fill"/> times between its layer and the next, so looking down at a slant shows no gaps.
    /// The picture's top edge lies toward -Z. One mesh, one draw.
    /// </summary>
    public sealed class ManaSpriteStackMesh : ManaMesh
    {
        /// <summary>One slice's footprint in metres, across (X) and deep (Z).</summary>
        public Vector2 Size { get; }

        /// <summary>The height between one slice and the next, in metres.</summary>
        public float LayerHeight { get; }

        public int Slices { get; }
        public int Fill { get; }

        /// <param name="context">The context the mesh uploads through.</param>
        /// <param name="picturePath">The sheet picture holding the slices.</param>
        /// <param name="columns">Slices across the picture.</param>
        /// <param name="rows">Slices down the picture.</param>
        /// <param name="slices">How many slices to stack, bottom first.</param>
        /// <param name="size">One slice's footprint in metres.</param>
        /// <param name="layerHeight">Metres between one slice and the next.</param>
        /// <param name="fill">Copies of each slice up to the next, so slanted views show no gaps.</param>
        /// <param name="tint">Multiplies the picture's colour.</param>
        /// <param name="pixelArt">Nearest-neighbour sampling, for crisp pixels.</param>
        /// <param name="pictureSize">The picture's size in pixels.</param>
        /// <param name="pivot">Where the node stands on a slice, 0..1 across and up the picture: [0.5, 0.5] is its middle.</param>
        public ManaSpriteStackMesh(ManaContext context, string picturePath, int columns, int rows, int slices, Vector2 size, float layerHeight,
            int fill, Vector2 pivot, Vector4 tint, bool pixelArt, Vector2 pictureSize)
            : base(context)
        {
            Size = size;
            LayerHeight = layerHeight;
            Slices = Math.Max(1, slices);
            Fill = Math.Clamp(fill, 1, 16);
            Name = $"Sprite Stack {Path.GetFileNameWithoutExtension(picturePath)}";

            columns = Math.Max(1, columns);
            rows = Math.Max(1, rows);
            var left = -pivot.X * size.X;
            var right = left + size.X;
            // The picture's bottom edge is nearest the viewer (+Z); its top runs away toward -Z.
            var near = pivot.Y * size.Y;
            var far = near - size.Y;
            // Smooth sampling would bleed the next slice in; half a texel in keeps each to its own cell.
            var inset = Vector2.Zero;
            if (!pixelArt)
            {
                inset = new Vector2(0.5f / MathF.Max(pictureSize.X, 1.0f), 0.5f / MathF.Max(pictureSize.Y, 1.0f));
            }

            var quads = Slices * Fill;
            var positions = new Vector3[quads * 4];
            var uvs = new Vector2[quads * 4];
            var indexes = new uint[quads * 6];
            var q = 0;
            for (var slice = 0; slice < Slices; slice++)
            {
                var column = slice % columns;
                var row = slice / columns;
                // Pictures load bottom row first, so the sheet's top row has the highest v.
                var u0 = (float)column / columns + inset.X;
                var u1 = (float)(column + 1) / columns - inset.X;
                var v0 = (float)(rows - 1 - row) / rows + inset.Y;
                var v1 = (float)(rows - row) / rows - inset.Y;
                for (var step = 0; step < Fill; step++)
                {
                    var y = (slice + (float)step / Fill) * layerHeight;
                    var v = q * 4;
                    positions[v] = new Vector3(left, y, near);
                    positions[v + 1] = new Vector3(right, y, near);
                    positions[v + 2] = new Vector3(right, y, far);
                    positions[v + 3] = new Vector3(left, y, far);
                    uvs[v] = new Vector2(u0, v0);
                    uvs[v + 1] = new Vector2(u1, v0);
                    uvs[v + 2] = new Vector2(u1, v1);
                    uvs[v + 3] = new Vector2(u0, v1);
                    var i = q * 6;
                    indexes[i] = (uint)v;
                    indexes[i + 1] = (uint)(v + 1);
                    indexes[i + 2] = (uint)(v + 2);
                    indexes[i + 3] = (uint)v;
                    indexes[i + 4] = (uint)(v + 2);
                    indexes[i + 5] = (uint)(v + 3);
                    q++;
                }
            }

            SetCpuData(new ManaMeshCpuData
            {
                Positions = positions,
                Normals = Enumerable.Repeat(Vector3.UnitY, positions.Length).ToArray(),
                Colors = Enumerable.Repeat(Vector4.One, positions.Length).ToArray(),
                TextureCoordinates0 = uvs,
                TextureCoordinates1 = uvs,
                Indexes = indexes,
                AlbedoTexturePath = picturePath,
                NearestFiltering = pixelArt
            });

            var material = new ManaMaterial(context)
            {
                Name = "Sprite Stack Material",
                Shader = new ManaPbrShader(context),
                // Each slice is a picture with holes; cut-outs draw both faces, so the stack shows from below too.
                OpacityMode = ManaOpacityMode.Cutout,
                AlphaCutoff = 0.5
            };
            material.Albedo.Value = tint;
            material.Roughness.Value = 1.0f;
            material.Metallic.Value = 0.0f;
            material.NormalSelector = 1.0;
            Materials = [material];
        }
    }
}
