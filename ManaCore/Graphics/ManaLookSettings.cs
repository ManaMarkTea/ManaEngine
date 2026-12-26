using System.Numerics;

namespace ManaCore.Graphics
{
    /// <summary>
    /// Distance and height fog (the Fog script, include/haze.wgsl's mana_fog): the scene fades with distance into the sky's
    /// own colour toward the horizon, or a set colour, thickest low down, brightening toward the sun.
    /// </summary>
    public sealed record ManaFogSettings
    {
        /// <summary>Metres of air at the fog's base that hide half of what is behind them.</summary>
        public float HalfDistance { get; init; } = 250.0f;

        /// <summary>Clear air within this many metres of the camera.</summary>
        public float StartDistance { get; init; }

        /// <summary>World height of the fog's base: below it the fog is at its thickest.</summary>
        public float BaseHeight { get; init; }

        /// <summary>Metres above the base over which the fog thins by half; 0 is the same thickness at every height.</summary>
        public float HalfHeight { get; init; } = 40.0f;

        /// <summary>The most it ever covers, 0 to 1, so the far hills still show through.</summary>
        public float Maximum { get; init; } = 0.85f;

        /// <summary>Fades into the sky's colour toward the horizon behind each point, so far ground meets the sky with no line.</summary>
        public bool SkyColor { get; init; } = true;

        /// <summary>The fog's colour when <see cref="SkyColor"/> is off, lit by the daylight.</summary>
        public Vector3 Color { get; init; } = new(0.62f, 0.70f, 0.82f);

        /// <summary>How strongly the fog glows in the sun's colour looking toward it.</summary>
        public float SunGlow { get; init; } = 0.5f;
    }

    /// <summary>
    /// The finished picture's grade (the ColorGrade script, hdr_tonemap.wgsl): white balance, contrast, colour, split toning,
    /// bloom and a vignette, after the tone map. The defaults leave the picture as it was.
    /// </summary>
    public sealed record ManaColorGradeSettings
    {
        /// <summary>-1 cool blue to 1 warm orange.</summary>
        public float Temperature { get; init; }

        /// <summary>-1 green to 1 magenta.</summary>
        public float Tint { get; init; }

        /// <summary>1 as drawn; above it darker darks and brighter lights.</summary>
        public float Contrast { get; init; } = 1.0f;

        /// <summary>0 grey, 1 as drawn, above 1 more vivid.</summary>
        public float Saturation { get; init; } = 1.0f;

        /// <summary>Saturation that lifts dull colours more than strong ones (skin and sky stay sane), -1 to 1.</summary>
        public float Vibrance { get; init; }

        /// <summary>Colour added to the shadows (lift): black leaves them alone.</summary>
        public Vector3 Shadows { get; init; } = Vector3.Zero;

        /// <summary>Colour the highlights are multiplied by (gain): white leaves them alone.</summary>
        public Vector3 Highlights { get; init; } = Vector3.One;

        /// <summary>How much of the bloom (the glow round bright things) is added; the engine's own is 0.22.</summary>
        public float Bloom { get; init; } = 0.22f;

        /// <summary>Darkened corners, 0 to 1.</summary>
        public float Vignette { get; init; }

        /// <summary>Brightness in stops before the tone map: +1 twice as bright.</summary>
        public float Exposure { get; init; }
    }
}
