using System.ComponentModel.DataAnnotations;
using System.Numerics;
using ManaCore.Graphics;
using Mana.Code.Nodes;

namespace Mana.Code.Components
{
    /// <summary>
    /// Distance and height fog for the level (see <see cref="ManaFogSettings"/>): far ground fades into the sky, valleys
    /// fill with haze. The first enabled one in the world is used.
    /// </summary>
    public sealed class ManaFogComponent : ManaComponent
    {
        /// <summary>Off, the air is clear.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Metres of air at the fog's base that hide half of what is behind them: smaller is thicker.</summary>
        [Range(5, 5000)]
        public float HalfDistance { get; set; } = 250.0f;

        /// <summary>Clear air within this many metres of the camera.</summary>
        [Range(0, 500)]
        public float StartDistance { get; set; }

        /// <summary>World height of the fog's base: below it the fog is at its thickest.</summary>
        [Range(-200, 500)]
        public float BaseHeight { get; set; }

        /// <summary>Metres above the base over which the fog thins by half; 0 keeps it the same at every height.</summary>
        [Range(0, 500)]
        public float HalfHeight { get; set; } = 40.0f;

        /// <summary>The most the fog ever covers, so far hills still show through.</summary>
        [Range(0, 1)]
        public float Maximum { get; set; } = 0.85f;

        /// <summary>Fade into the sky's colour toward the horizon, so far ground meets the sky with no line.</summary>
        public bool SkyColor { get; set; } = true;

        /// <summary>The fog's own colour when Sky Color is off.</summary>
        public Vector4 Color { get; set; } = new(0.62f, 0.70f, 0.82f, 1.0f);

        /// <summary>How strongly the fog glows in the sun's colour looking toward it.</summary>
        [Range(0, 2)]
        public float SunGlow { get; set; } = 0.5f;

        public ManaFogComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Fog";
        }

        /// <summary>The fog as the renderer takes it.</summary>
        public ManaFogSettings Settings() => new()
        {
            HalfDistance = Math.Max(HalfDistance, 0.5f),
            StartDistance = Math.Max(StartDistance, 0.0f),
            BaseHeight = BaseHeight,
            HalfHeight = Math.Max(HalfHeight, 0.0f),
            Maximum = Math.Clamp(Maximum, 0.0f, 1.0f),
            SkyColor = SkyColor,
            Color = new Vector3(Color.X, Color.Y, Color.Z),
            SunGlow = Math.Clamp(SunGlow, 0.0f, 4.0f)
        };
    }
}
