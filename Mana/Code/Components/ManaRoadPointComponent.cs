using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Mana.Code.Nodes;

namespace Mana.Code.Components
{
    /// <summary>One point a road passes through: a child of the node carrying the <see cref="ManaRoadComponent"/>.</summary>
    public sealed class ManaRoadPointComponent : ManaComponent
    {
        public const string ScriptType = "RoadPoint";

        public ManaRoadPointComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Road Point";
        }

        /// <summary>Lanes here, both ways together. The road tapers to the next point's number midway between them.</summary>
        [Range(1, 8), Category("Road")]
        public int Lanes { get; set; } = 2;

        /// <summary>The road's full width here in metres; 0 is as wide as its lanes.</summary>
        [Range(0, 40), Category("Road")]
        public float Width { get; set; }
    }
}
