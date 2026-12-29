using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Mana.Code.Buildings;
using Mana.Code.Materials;
using Mana.Code.Nodes;
using ManaCore.Graphics;

namespace Mana.Code.Components
{
    /// <summary>
    /// A hotel, tower or house put up from its settings (<see cref="ManaBuildingMesher"/>): two draws however many windows
    /// it has. Another <see cref="Seed"/> is another building of the same style. Its meshes are editor-transient, never
    /// saved. It faces its node's +Z.
    /// </summary>
    public sealed class ManaBuildingComponent : ManaComponent
    {
        public const string ScriptType = "Building";

        [Category("Building")]
        public ManaBuildingStyle Style { get; set; } = ManaBuildingStyle.Hotel;

        /// <summary>Another number puts up another building of the same style.</summary>
        [Category("Building")]
        public int Seed { get; set; } = 1;

        /// <summary>Metres across the front; 0 leaves it to the seed.</summary>
        [Range(0, 60), Category("Building")]
        public float Width { get; set; }

        /// <summary>Metres from front to back; 0 leaves it to the seed.</summary>
        [Range(0, 60), Category("Building")]
        public float Depth { get; set; }

        /// <summary>Storeys, the ground floor among them; 0 leaves it to the seed.</summary>
        [Range(0, 40), Category("Building")]
        public int Floors { get; set; }

        /// <summary>The share of its windows that are lit.</summary>
        [Range(0, 1), Category("Look")]
        public float Lit { get; set; } = 0.6f;

        /// <summary>How brightly its windows and neon shine.</summary>
        [Range(0, 6), Category("Look")]
        public float Glow { get; set; } = 0.9f;

        /// <summary>RGB hex colours in place of the seed's, separated by spaces: the walls, the trim, the neon or the roof, the lit windows, the dark ones.</summary>
        [Category("Look")]
        public string Colors { get; set; } = "";

        private ManaMeshSceneNode? _solid;
        private ManaMeshSceneNode? _shining;
        private ManaBuildingSettings? _built;

        public ManaBuildingComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Building";
        }

        public ManaBuildingSettings Settings => new(Style, Seed) { Width = Width, Depth = Depth, Floors = Floors, Lit = Lit, Colors = Colors ?? "" };

        public override void UpdateComponent()
        {
            base.UpdateComponent();
            Build();
        }

        /// <summary>Puts the building up from its settings if it is not already.</summary>
        public void Build()
        {
            if (_built != Settings)
            {
                _built = Settings;
                var meshes = ManaBuildingMesher.Mesh(Settings);
                Show(ref _solid, "Building Walls", meshes.Solid);
                Show(ref _shining, "Building Lights", meshes.Glow);
            }
            if (_shining?.MeshRenderer.Material is { } material && material.EmissionStrength != Glow)
            {
                material.EmissionStrength = Glow;
            }
        }

        private void Show(ref ManaMeshSceneNode? node, string name, ManaMeshCpuData data)
        {
            if (node == null)
            {
                var material = new ManaMaterial(Owner.Context);
                material.Roughness.Value = 0.75f;
                // White leaves the colours in the mesh as they are.
                material.Albedo.Value = Vector4.One;
                if (name == "Building Lights")
                {
                    material.Emission.Value = Vector4.One;
                    material.EmissionStrength = Glow;
                }
                node = new ManaMeshSceneNode(Owner.Context, new Shapes.ManaMesh(Owner.Context) { Name = name, Materials = [material] })
                {
                    Name = name, IsEditorTransient = true
                };
                node.MeshRenderer.Material = material;
                lock (Owner.Context.World.SceneLock)
                {
                    Owner.AddChild(node);
                }
            }
            node.Mesh.SetCpuData(data);
            var (min, max) = data.Bounds;
            node.Mesh.SetSize(min, max);
            // A house in the dark has nothing that shines.
            node.MeshRenderer.IsVisible = data.Indexes.Length > 0;
            node.UpdateTransform();
        }

        /// <summary>The same building on another node, for a copy of a prefab: it puts up its own.</summary>
        internal void CopyTo(ManaSceneNode node)
        {
            var copy = new ManaBuildingComponent(node)
            {
                Style = Style, Seed = Seed, Width = Width, Depth = Depth, Floors = Floors, Lit = Lit, Glow = Glow, Colors = Colors
            };
            node.Components.Add(copy);
            copy.Build();
        }

        /// <summary>Whether this script made <paramref name="node"/>, one of its meshes.</summary>
        internal bool Made(ManaSceneNode node) => ReferenceEquals(_solid, node) || ReferenceEquals(_shining, node);

        public override void OnRemoved()
        {
            base.OnRemoved();
            lock (Owner.Context.World.SceneLock)
            {
                foreach (var node in new[] { _solid, _shining })
                {
                    if (node != null)
                    {
                        Owner.RemoveChild(node);
                    }
                }
            }
            _solid = null;
            _shining = null;
            _built = null;
        }
    }
}
