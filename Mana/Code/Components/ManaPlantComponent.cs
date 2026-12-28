using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Mana.Code.Materials;
using Mana.Code.Nodes;
using Mana.Code.Vegetation;
using ManaCore.Graphics;

namespace Mana.Code.Components
{
    /// <summary>
    /// A tree, bush or tuft of grass grown from its settings (<see cref="ManaPlantMesher"/>): one mesh of one material, so
    /// it costs one draw and alike ones share it. Another <see cref="Seed"/> is another plant of the same kind. Its mesh is
    /// editor-transient, never saved. Kept as a prefab and strewn by a Scatter, each copy takes one of <see cref="Variants"/>.
    /// </summary>
    public sealed class ManaPlantComponent : ManaComponent
    {
        public const string ScriptType = "Plant";

        [Category("Plant")]
        public ManaPlantSpecies Species { get; set; } = ManaPlantSpecies.Oak;

        [Category("Plant")]
        public ManaPlantSeason Season { get; set; } = ManaPlantSeason.Summer;

        /// <summary>Another number grows another plant of the same kind.</summary>
        [Category("Plant")]
        public int Seed { get; set; } = 1;

        /// <summary>Metres tall; 0 is as tall as its kind grows.</summary>
        [Range(0, 40), Category("Plant")]
        public float Height { get; set; }

        /// <summary>How much of its foliage it carries.</summary>
        [Range(0.1, 1), Category("Plant")]
        public float Fullness { get; set; } = 1.0f;

        /// <summary>RGB hex colours for the foliage in place of the season's, separated by spaces.</summary>
        [Category("Look")]
        public string Colors { get; set; } = "";

        /// <summary>How many different plants a scatter or a forest strews from this one, by counting its seed on.</summary>
        [Range(1, 12), Category("Look")]
        public int Variants { get; set; } = 4;

        /// <summary>Metres from the camera past which a plant on its own is drawn coarsely; 0 never.</summary>
        [Range(0, 500), Category("Look")]
        public float FarDistance { get; set; } = 70.0f;

        private ManaMeshSceneNode? _node;
        private ManaPlantSettings? _built;
        // Copied from, so it keeps the build it was given wherever the camera is.
        private bool _template;

        public ManaPlantComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Plant";
        }

        public ManaPlantSettings Settings(bool far) => new(Species, Season, Seed)
        {
            Height = Height, Fullness = Fullness, Colors = Colors ?? "", Far = far
        };

        public override void UpdateComponent()
        {
            base.UpdateComponent();
            if (_template)
            {
                return;
            }
            var far = false;
            if (FarDistance > 0.0f && Owner.Context.World.MainCamera is { } camera)
            {
                var away = Vector3.Distance(Owner.WorldTransform.Translation, camera.Owner.WorldTransform.Translation);
                // Coming back it changes a little nearer, so one at the line does not flicker between the two.
                var line = FarDistance;
                if (_built is { Far: true })
                {
                    line *= 0.9f;
                }
                far = away > line;
            }
            Grow(far);
        }

        /// <summary>Grows the plant from its settings if it is not already; <paramref name="far"/> grows the coarse build.</summary>
        public void Grow(bool far = false)
        {
            var settings = Settings(far);
            if (_built == settings)
            {
                return;
            }
            _built = settings;
            if (_node == null)
            {
                var material = new ManaMaterial(Owner.Context) { FlatShaded = true };
                material.Roughness.Value = 0.9f;
                // White leaves the colours in the mesh as they are.
                material.Albedo.Value = Vector4.One;
                _node = new ManaMeshSceneNode(Owner.Context, new ManaMesh(Owner.Context) { Name = "Plant", Materials = [material] })
                {
                    Name = "Plant Mesh", IsEditorTransient = true
                };
                _node.MeshRenderer.Material = material;
                lock (Owner.Context.World.SceneLock)
                {
                    Owner.AddChild(_node);
                }
            }
            var data = ManaPlantMesher.Mesh(settings);
            _node.Mesh.SetCpuData(data);
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var point in data.Positions)
            {
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
            _node.Mesh.SetSize(min, max);
            _node.UpdateTransform();
        }

        /// <summary>
        /// The same plant on another node, for a copy of a prefab: it grows its own mesh. Copied with the mesh this one
        /// happened to have, every tree a game strewed was the coarse build and the same one of its variants.
        /// </summary>
        internal void CopyTo(ManaSceneNode node)
        {
            var copy = new ManaPlantComponent(node)
            {
                Species = Species, Season = Season, Seed = Seed, Height = Height, Fullness = Fullness, Colors = Colors,
                Variants = Variants, FarDistance = FarDistance
            };
            node.Components.Add(copy);
            copy.Grow();
        }

        /// <summary>Whether this script made <paramref name="node"/>, its mesh.</summary>
        internal bool Made(ManaSceneNode node) => ReferenceEquals(_node, node);

        /// <summary>How many different plants a template stands for: 1 without a Plant script in it.</summary>
        public static int VariantsIn(ManaSceneNode template) => Math.Clamp(Find(template)?.Variants ?? 1, 1, 12);

        /// <summary>Makes a template, a prefab placed for copying, its <paramref name="variant"/>th plant; false when there is no Plant script in it.</summary>
        public static bool GrowTemplate(ManaSceneNode template, int variant = 0, bool far = false)
        {
            if (Find(template) is not { } plant)
            {
                return false;
            }
            plant.Seed += variant;
            plant._template = true;
            plant.Grow(far);
            return true;
        }

        /// <summary>How far off a template's coarse build will do; null when it has no Plant script or never will.</summary>
        public static float? CoarseFrom(ManaSceneNode template)
        {
            if (Find(template) is { FarDistance: > 0.0f } plant)
            {
                return plant.FarDistance;
            }
            return null;
        }

        private static ManaPlantComponent? Find(ManaSceneNode node)
        {
            if (node.GetComponent<ManaPlantComponent>() is { } plant)
            {
                return plant;
            }
            return node.Children.Select(Find).FirstOrDefault(found => found != null);
        }

        public override void OnRemoved()
        {
            base.OnRemoved();
            if (_node != null)
            {
                lock (Owner.Context.World.SceneLock)
                {
                    Owner.RemoveChild(_node);
                }
                _node = null;
            }
            _built = null;
        }
    }
}
