using System.Numerics;
using System.Runtime.CompilerServices;
using Mana.Code;
using ManaGraphics.Code.Graphics;
using ManaUI;

namespace ManaEditor.Code.Automation
{
    /// <summary>
    /// A story's captions and cards, drawn by the engine over the picture (clean recordings included), sharp above the
    /// retro filter: pictures the story builder drew, each moved, scaled and faded a frame at a time by the
    /// <c>overlay</c> command. One per context; its tree goes to the WebGPU context's overlay and is dropped (with its
    /// picture atlas) when cleared, so a long story never fills the atlas.
    /// </summary>
    internal sealed class StoryOverlay
    {
        private static readonly ConditionalWeakTable<ManaContext, StoryOverlay> Overlays = new();

        private readonly ManaContext _context;
        private readonly Dictionary<string, (UiImage Image, Vector2 Size)> _items = new(StringComparer.Ordinal);
        private UiRoot? _root;
        private Canvas? _frame;

        private StoryOverlay(ManaContext context)
        {
            _context = context;
        }

        public static StoryOverlay For(ManaContext context) => Overlays.GetValue(context, c => new StoryOverlay(c));

        private ManaWebGpuContext? Gpu => (_context.GraphicsDevice as ManaWebGpuGraphicsDevice)?.Context;

        /// <summary>Shows a picture of <paramref name="size"/> (its pixels) in a story frame of <paramref name="frameSize"/>.</summary>
        public void Show(string name, string picture, Vector2 size, Vector2 frameSize)
        {
            if (Gpu is not { } gpu)
            {
                return;
            }
            if (_root == null || _frame == null)
            {
                _root = new UiRoot(new ManaFontManager());
                // The story's frame, centred in the window: positions are in its own pixels.
                _frame = new Canvas
                {
                    Width = frameSize.X,
                    Height = frameSize.Y,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                _root.ContentLayer.Child = _frame;
                gpu.OverlaySize = frameSize;
                gpu.OverlayRoot = _root;
            }
            Remove(name);
            var image = new UiImage { Picture = picture, Width = size.X, Height = size.Y, Opacity = 0 };
            _frame.Children.Add(image);
            _items[name] = (image, size);
        }

        /// <summary>Puts a picture with its centre at (<paramref name="x"/>, <paramref name="y"/>) frame pixels.</summary>
        public void Place(string name, float x, float y, float scale, float opacity)
        {
            if (!_items.TryGetValue(name, out var item))
            {
                return;
            }
            var width = item.Size.X * scale;
            var height = item.Size.Y * scale;
            item.Image.Width = width;
            item.Image.Height = height;
            item.Image.Opacity = Math.Clamp(opacity, 0f, 1f);
            item.Image.At(x - width / 2, y - height / 2);
            item.Image.InvalidateMeasure();
        }

        public void Remove(string name)
        {
            if (_items.Remove(name, out var item))
            {
                _frame?.Children.Remove(item.Image);
            }
        }

        /// <summary>Takes everything away, and the tree with it (a fresh atlas next time).</summary>
        public void Clear()
        {
            _items.Clear();
            _frame = null;
            _root = null;
            if (Gpu is { } gpu)
            {
                gpu.OverlayRoot = null;
            }
        }
    }
}
