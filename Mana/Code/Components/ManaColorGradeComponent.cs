using System.ComponentModel.DataAnnotations;
using System.Numerics;
using ManaCore.Graphics;
using Mana.Code.Nodes;

namespace Mana.Code.Components
{
    /// <summary>
    /// The level's colour grade (see <see cref="ManaColorGradeSettings"/>): warmth, contrast, colour, tinted shadows and
    /// highlights, bloom and a vignette over the whole picture. The first enabled one in the world is used.
    /// </summary>
    public sealed class ManaColorGradeComponent : ManaComponent
    {
        /// <summary>Off, the picture is shown as drawn.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>-1 cool blue to 1 warm orange.</summary>
        [Range(-1, 1)]
        public float Temperature { get; set; }

        /// <summary>-1 green to 1 magenta.</summary>
        [Range(-1, 1)]
        public float Tint { get; set; }

        /// <summary>1 as drawn; above it darker darks and brighter lights.</summary>
        [Range(0.5f, 1.5f)]
        public float Contrast { get; set; } = 1.0f;

        /// <summary>0 grey, 1 as drawn, above 1 more vivid.</summary>
        [Range(0, 2)]
        public float Saturation { get; set; } = 1.0f;

        /// <summary>Lifts dull colours more than strong ones.</summary>
        [Range(-1, 1)]
        public float Vibrance { get; set; }

        /// <summary>Colour added to the shadows: black leaves them alone.</summary>
        public Vector4 Shadows { get; set; } = new(0.0f, 0.0f, 0.0f, 1.0f);

        /// <summary>Colour the highlights are multiplied by: white leaves them alone.</summary>
        public Vector4 Highlights { get; set; } = new(1.0f, 1.0f, 1.0f, 1.0f);

        /// <summary>The glow round bright things; 0.22 is the engine's own.</summary>
        [Range(0, 1)]
        public float Bloom { get; set; } = 0.22f;

        /// <summary>Darkened corners.</summary>
        [Range(0, 1)]
        public float Vignette { get; set; }

        /// <summary>Brightness in stops: +1 twice as bright.</summary>
        [Range(-3, 3)]
        public float Exposure { get; set; }

        public ManaColorGradeComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Color Grade";
        }

        /// <summary>The grade as the renderer takes it.</summary>
        public ManaColorGradeSettings Settings() => new()
        {
            Temperature = Math.Clamp(Temperature, -1.0f, 1.0f),
            Tint = Math.Clamp(Tint, -1.0f, 1.0f),
            Contrast = Math.Clamp(Contrast, 0.25f, 2.0f),
            Saturation = Math.Clamp(Saturation, 0.0f, 2.0f),
            Vibrance = Math.Clamp(Vibrance, -1.0f, 1.0f),
            Shadows = new Vector3(Shadows.X, Shadows.Y, Shadows.Z),
            Highlights = new Vector3(Highlights.X, Highlights.Y, Highlights.Z),
            Bloom = Math.Clamp(Bloom, 0.0f, 2.0f),
            Vignette = Math.Clamp(Vignette, 0.0f, 1.0f),
            Exposure = Math.Clamp(Exposure, -6.0f, 6.0f)
        };
    }
}
