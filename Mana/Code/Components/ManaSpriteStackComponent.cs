using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Mana.Code.Content;
using Mana.Code.Nodes;
using Mana.Code.Shapes;

namespace Mana.Code.Components
{
    /// <summary>
    /// Sprite stacking: a sheet whose frames are an object's horizontal slices, bottom first, drawn as a pile of flat
    /// layers one picture pixel apart. From above (top-down, isometric, a turning camera) the pile reads as a solid
    /// pixel art model -- the pseudo-3D look of NIUM-style games, here in real 3D, so any camera turns it.
    /// The sheet's pixels per unit size each slice; its pivot is where the node stands on a slice.
    /// </summary>
    public sealed class ManaSpriteStackComponent : ManaComponent
    {
        [AssetKind(ManaSpriteSheet.Extension), Category("Stack")]
        public ManaAssetRef Sheet { get; set; } = ManaAssetRef.None;

        /// <summary>How far apart the slices are, in the picture's pixels: 1 makes square voxels; more stretches it tall.</summary>
        [Category("Stack"), Range(0.1, 8.0)]
        public float LayerHeight { get; set; } = 1.0f;

        /// <summary>
        /// Copies of each slice up to the next, so a slanted view sees no gaps: a slice's edge hides the gap above it
        /// down to a view 1/Fill steep (4 holds to about 14 degrees above the horizon).
        /// </summary>
        [Category("Stack"), Range(1, 8)]
        public int Fill { get; set; } = 4;

        [Category("Look")]
        public Vector4 Tint { get; set; } = Vector4.One;

        /// <summary>Keep each pixel a crisp square; off blends neighbours, for smooth art.</summary>
        [Category("Look")]
        public bool PixelArt { get; set; } = true;

        /// <summary>Show the slices as drawn, whatever the lights. Off lets the sun and lamps light it from above.</summary>
        [Category("Look")]
        public bool Unlit { get; set; } = true;

        private readonly ManaDrawingNode _drawing;
        private MeshRendererComponent? _renderer;
        private string? _builtKey;
        private string? _missingKey;
        private long _retryAt;

        public ManaSpriteStackComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Sprite Stack";
            _drawing = new ManaDrawingNode(owner, "Sprite Stack");
        }

        /// <summary>The sheet asset, loaded and cached until its file changes.</summary>
        public ManaSpriteSheet? Asset => ManaContentAssets.Load<ManaSpriteSheet>(Sheet, ManaSpriteSheet.Extension);

        /// <summary>The mesh drawing the stack, once built.</summary>
        public ManaSpriteStackMesh? Mesh => _renderer?.Mesh as ManaSpriteStackMesh;

        public override void UpdateComponent()
        {
            base.UpdateComponent();
            Refresh();
        }

        /// <summary>Builds the stack again when the sheet or a setting changed.</summary>
        public void Refresh()
        {
            var asset = Asset;
            var identity = 0;
            if (asset != null)
            {
                // The asset object is replaced when its file changes, so its identity stands in for its contents.
                identity = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(asset);
            }
            var key = $"{Sheet.AssetId}|{Sheet.AssetPath}|{identity}|{LayerHeight}|{Fill}|{Tint}|{PixelArt}|{Unlit}";
            if (key == _builtKey && _renderer != null)
            {
                return;
            }
            if (key == _missingKey && Environment.TickCount64 < _retryAt)
            {
                return;
            }
            if (asset == null || Build(asset) is not { } mesh)
            {
                // A sheet still being made, or a pack not yet dropped in: asked again in a second.
                _missingKey = key;
                _retryAt = Environment.TickCount64 + 1000;
                return;
            }
            _builtKey = key;
            _missingKey = null;
            _drawing.Remove(_renderer);
            _renderer = _drawing.Add(mesh);
        }

        private ManaSpriteStackMesh? Build(ManaSpriteSheet sheet)
        {
            var framed = sheet.Frames.Count > 0;
            string? picture;
            int columns;
            int rows;
            if (framed)
            {
                picture = ManaSpritePictures.Join(sheet.Frames);
                columns = sheet.Frames.Count;
                rows = 1;
            }
            else
            {
                picture = ManaSpritePictures.Resolve(sheet.Texture);
                columns = Math.Max(1, sheet.Columns);
                rows = Math.Max(1, sheet.Rows);
            }
            if (picture == null || ManaSpriteBase.PngSize(picture) is not { } pixels)
            {
                return null;
            }

            var ppu = MathF.Max(sheet.PixelsPerUnit, 0.01f);
            var size = new Vector2(pixels.X / columns / ppu, pixels.Y / rows / ppu);
            var height = MathF.Max(LayerHeight, 0.01f) / ppu;
            var mesh = new ManaSpriteStackMesh(Owner.Context, picture, columns, rows, sheet.FrameCount, size, height,
                Fill, sheet.PivotPoint, Tint, PixelArt, pixels);
            mesh.Materials[0].Unlit = Unlit;
            return mesh;
        }

        public override void OnRemoved()
        {
            _drawing.Clear();
            _renderer = null;
            _builtKey = null;
        }
    }
}
