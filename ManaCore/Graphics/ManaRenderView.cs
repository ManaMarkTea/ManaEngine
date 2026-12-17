using System.Numerics;

namespace ManaCore.Graphics
{
    /// <summary>
    /// One extra camera of a frame: drawn after the main picture into <paramref name="Rect"/> -- x, y, width and height
    /// as shares of the window, from its top left -- with a projection already made for that rectangle's shape.
    /// </summary>
    public readonly record struct ManaRenderView(ManaCameraData Camera, Vector4 Rect)
    {
        /// <summary>A flat colour (linear, as the HDR target holds it) in place of the sky past what the view draws; null draws the sky.</summary>
        public Vector3? Background { get; init; }

        /// <summary>The rectangle in whole window pixels, at least one pixel each way, kept inside the window.</summary>
        public (int X, int Y, int Width, int Height) Pixels(int windowWidth, int windowHeight)
        {
            var x = Math.Clamp((int)MathF.Round(Rect.X * windowWidth), 0, Math.Max(windowWidth - 1, 0));
            var y = Math.Clamp((int)MathF.Round(Rect.Y * windowHeight), 0, Math.Max(windowHeight - 1, 0));
            var width = Math.Clamp((int)MathF.Round(Rect.Z * windowWidth), 1, Math.Max(windowWidth - x, 1));
            var height = Math.Clamp((int)MathF.Round(Rect.W * windowHeight), 1, Math.Max(windowHeight - y, 1));
            return (x, y, width, height);
        }
    }
}
