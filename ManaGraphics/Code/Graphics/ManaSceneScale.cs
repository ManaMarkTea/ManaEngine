using ManaCore.Graphics;
using Silk.NET.Maths;

namespace ManaGraphics.Code.Graphics
{
    /// <summary>
    /// How much of the window's resolution the 3D scene is drawn at. A phone's 3x screen is four times the pixels of a
    /// scene at 1.5x, for detail nobody sees in it, but its text needs them all: so the scene is drawn at its share
    /// and scaled up as it is tone-mapped, and the UI goes over it at every pixel the screen has.
    /// </summary>
    public static class ManaSceneScale
    {
        /// <summary>Above 1 the scene is drawn finer than the window and averaged down, which steadies lines thinner than a pixel: for filming.</summary>
        public const float Most = 2.0f;

        /// <summary>1 draws the scene at the window's own size. What the platform or the environment asks for; quality takes its share of it.</summary>
        public static float Value { get; set; } = FromEnvironment();

        /// <summary>What the scene is drawn at: <see cref="Value"/>, less what the quality (<see cref="ManaQuality"/>) leaves out.</summary>
        public static float Effective => Math.Clamp(Value * ManaQuality.SceneShare, 0.1f, Most);

        /// <summary>The scene's size in a window of <paramref name="framebuffer"/> pixels.</summary>
        public static Vector2D<int> Of(Vector2D<int> framebuffer)
        {
            var scale = Effective;
            return new Vector2D<int>(Math.Max(1, (int)MathF.Round(framebuffer.X * scale)), Math.Max(1, (int)MathF.Round(framebuffer.Y * scale)));
        }

        // MANA_SCENE_SCALE=0.5 tries a phone's sharpness on a computer; 2, with MSAA or FXAA, films without shimmer.
        private static float FromEnvironment()
        {
            if (float.TryParse(Environment.GetEnvironmentVariable("MANA_SCENE_SCALE"), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var scale) && scale > 0.0f)
            {
                return scale;
            }
            return 1.0f;
        }
    }
}
