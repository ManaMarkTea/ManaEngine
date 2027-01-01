using System.ComponentModel.DataAnnotations;
using ManaCore.Graphics;
using Mana.Code.Nodes;

namespace Mana.Code.Components
{
    /// <summary>
    /// A camera lens's depth of field over the level (see <see cref="ManaDepthOfFieldSettings"/>): what is nearer or
    /// farther than the focus blurs. The first enabled one in the world is used; off on phones.
    /// </summary>
    public sealed class ManaDepthOfFieldComponent : ManaComponent
    {
        /// <summary>Off, everything is sharp.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>How far off the picture is sharpest, metres; 0 follows what the camera is filming.</summary>
        [Range(0, 200)]
        public float FocusDistance { get; set; }

        /// <summary>How far the distance blurs, as a share of the picture's height: 0.005 slight, 0.02 a close portrait.</summary>
        [Range(0, 0.05f)]
        public float Blur { get; set; } = 0.008f;

        public ManaDepthOfFieldComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Depth of Field";
        }

        /// <summary>The lens as the renderer takes it.</summary>
        public ManaDepthOfFieldSettings Settings() => new() { FocusDistance = MathF.Max(FocusDistance, 0.0f), Blur = Math.Clamp(Blur, 0.0f, 0.05f) };
    }
}
