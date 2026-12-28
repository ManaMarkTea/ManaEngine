using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Mana.Code.Models;
using Mana.Code.Nodes;
using Mana.Code.Roads;
using Mana.Code.Vegetation;
using ManaCore.Graphics;

namespace Mana.Code.Components
{
    /// <summary>
    /// Grass, trees or rocks strewn over a terrain where one of its paint layers is (on a <see cref="ManaTerrainNode"/>):
    /// a jittered grid at <see cref="Density"/> a square metre, kept off steep ground, each copy turned and sized at
    /// random from <see cref="Seed"/>, so the same settings always grow the same wood. Copies are no nodes: the
    /// component hands the renderer clusters of instances (<see cref="ManaCopyField"/>), so what is out of view costs
    /// nothing and the rest a draw or two for each different model. They are never saved, and regrow a moment after the terrain is
    /// sculpted or painted. Several on one terrain make the layers: grass, then bushes, then trees.
    /// </summary>
    public sealed class ManaScatterComponent : ManaComponent, IManaRenderInstanceSource
    {
        /// <summary>What to strew, picked at random for each spot.</summary>
        [ModelPath, Category("Scatter")]
        public string[] Models { get; set; } = [];

        /// <summary>The paint it grows on, as the Terrain window names it.</summary>
        [Category("Scatter")]
        public ManaTerrainLayer Layer { get; set; }

        /// <summary>Copies a square metre where the layer is fully painted.</summary>
        [Category("Scatter"), Range(0, 4)]
        public float Density { get; set; } = 0.1f;

        /// <summary>How much of the layer a spot needs: copies thin out around it, so patches have soft edges.</summary>
        [Category("Scatter"), Range(0, 1)]
        public float MinimumPaint { get; set; } = 0.5f;

        /// <summary>Steeper ground than this, in degrees, is left bare.</summary>
        [Category("Scatter"), Range(0, 90)]
        public float MaximumSlope { get; set; } = 35.0f;

        /// <summary>Leaves roads and junctions bare, whatever is painted under them.</summary>
        [Category("Scatter")]
        public bool AvoidRoads { get; set; } = true;

        /// <summary>Metres past a road's edge left bare too, with Avoid Roads on. Trees with wide crowns want more.</summary>
        [Category("Scatter"), Range(0, 20)]
        public float RoadMargin { get; set; } = 1.0f;

        /// <summary>Another number grows another arrangement of the same things.</summary>
        [Category("Scatter")]
        public int Seed { get; set; } = 1;

        /// <summary>Smallest and largest size, as a multiple of the model's.</summary>
        [Category("Look")]
        public Vector2 Scale { get; set; } = new(0.8f, 1.2f);

        /// <summary>How far each copy leans with the slope: 0 stands upright (trees), 1 lies along it (rocks, grass).</summary>
        [Category("Look"), Range(0, 1)]
        public float FollowSlope { get; set; } = 0.5f;

        /// <summary>Turn each copy at random about its upright.</summary>
        [Category("Look")]
        public bool RandomTurn { get; set; } = true;

        /// <summary>A cap, so a high density over a big terrain cannot bury the scene.</summary>
        [Category("Look"), Range(0, 50000)]
        public int MaximumCount { get; set; } = 5000;

        /// <summary>Metres from the camera past which copies are not drawn, thinning out over the last quarter; 0 draws them all (grass wants one).</summary>
        [Category("Look"), Range(0, 1000)]
        public float FadeDistance { get; set; }

        /// <summary>How much copies bend in the wind, more the higher up them; 0 stands still.</summary>
        [Category("Look"), Range(0, 8)]
        public float Sway { get; set; }

        /// <summary>A solid trunk under each copy, so the player walks round trees rather than through them.</summary>
        [Category("Collision")]
        public bool Colliders { get; set; }

        /// <summary>The trunk's width in metres (its height is the copy's).</summary>
        [Category("Collision"), Range(0.05, 10)]
        public float ColliderWidth { get; set; } = 0.5f;

        // After a brush stroke, wait this long for it to finish before regrowing.
        private const long SettleMilliseconds = 300;
        // Finding the roads walks the whole level, so not every frame.
        private const long SearchMilliseconds = 500;
        // The share of the fade distance over which copies thin out rather than pop.
        private const float FadeBand = 0.25f;
        // Patches of ground kept or left out together: this many across the fade distance, within these sizes.
        private const float PatchesInFade = 4.0f;
        private const float SmallestPatch = 2.0f;

        private ManaModelLibrary? _library;
        private Placement[] _placements = [];
        private ManaSceneNode?[] _templates = [];
        private ManaSceneNode? _colliders;

        // The copies as they are drawn, for the terrain where it stands.
        private ManaCopyField? _field;
        private float _patch;
        private float _coarseFrom;
        private Matrix4x4? _fieldFor;
        private readonly Dictionary<int, ManaSceneNode> _far = [];
        private readonly Dictionary<(int X, int Z), Vector3> _patches = [];
        private List<ManaRoadComponent> _roads = [];
        private List<ManaRoadJunctionComponent> _junctions = [];
        private long _searchedAt = long.MinValue / 2;
        private string? _builtKey;
        private string? _pendingKey;
        private long _pendingSince;

        public ManaScatterComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Scatter";
        }

        /// <summary>How many copies stand now.</summary>
        public int Count => _placements.Count(placement => placement.Model < _templates.Length && _templates[placement.Model] != null);

        /// <summary>How many trunks stand now.</summary>
        public int ColliderCount => _colliders?.Children.Count ?? 0;

        public override void UpdateComponent()
        {
            base.UpdateComponent();
            if (AvoidRoads && Environment.TickCount64 - _searchedAt >= SearchMilliseconds)
            {
                FindRoads();
            }
            var key = Key();
            if (key == _builtKey)
            {
                return;
            }
            if (key != _pendingKey)
            {
                _pendingKey = key;
                _pendingSince = Environment.TickCount64;
            }
            // The first growth is at once; a change waits for the stroke or the typing to settle.
            if (_builtKey == null || Environment.TickCount64 - _pendingSince >= SettleMilliseconds)
            {
                Rebuild();
            }
        }

        private string Key()
        {
            var revision = (Owner as ManaTerrainNode)?.Revision ?? -1;
            return $"{string.Join(';', Models)}|{Layer}|{Density}|{MinimumPaint}|{MaximumSlope}|{Seed}|{Scale}|{FollowSlope}|{RandomTurn}|{MaximumCount}|{Colliders}|{ColliderWidth}|{FadeDistance}|{Sway}|{RoadKey()}|{revision}";
        }

        private void FindRoads()
        {
            _searchedAt = Environment.TickCount64;
            _roads = ManaRoadGround.All<ManaRoadComponent>(Owner.Context);
            _junctions = ManaRoadGround.All<ManaRoadJunctionComponent>(Owner.Context);
        }

        // Changes when a road or junction is laid another way, comes or goes; 0 while they do not matter.
        private int RoadKey()
        {
            if (!AvoidRoads || _roads.Count == 0)
            {
                return 0;
            }
            var key = new HashCode();
            key.Add(RoadMargin);
            key.Add(Owner.WorldTransform);
            foreach (var road in _roads)
            {
                key.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(road));
                key.Add(road.Revision);
            }
            foreach (var junction in _junctions)
            {
                key.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(junction));
                key.Add(junction.Revision);
            }
            return key.ToHashCode();
        }

        // What the roads cover as they lie now; null when nothing need keep off any.
        private ManaRoadFootprint? Roads()
        {
            if (!AvoidRoads)
            {
                return null;
            }
            FindRoads();
            var covered = new ManaRoadFootprint(RoadMargin);
            foreach (var road in _roads)
            {
                if (road.Path is { } path)
                {
                    covered.Add(path, road.Owner.WorldTransform, road.Verge);
                }
            }
            foreach (var junction in _junctions)
            {
                if (junction.Junction?.Chunk is { } surface)
                {
                    covered.Add(surface);
                }
            }
            if (covered.IsEmpty)
            {
                return null;
            }
            return covered;
        }

        /// <summary>Clears the copies and grows them again from the settings and the ground as it is now.</summary>
        public void Rebuild()
        {
            if (AvoidRoads)
            {
                FindRoads();
            }
            _builtKey = Key();
            var placements = new List<Placement>();
            var templates = new ManaSceneNode?[Models.Length];
            _far.Clear();
            if (Owner is ManaTerrainNode && Models.Length > 0)
            {
                _library ??= new ManaModelLibrary(Owner.Context);
                for (var i = 0; i < Models.Length; i++)
                {
                    // One copy of each model, standing at the origin and in no scene: what every copy draws.
                    if (!string.IsNullOrWhiteSpace(Models[i]) && _library.Place(Models[i], Matrix4x4.Identity) is { } template)
                    {
                        template.UpdateTransform();
                        templates[i] = template;
                    }
                }
                placements.AddRange(Plan().Where(placement => templates[placement.Model] != null));
                templates = GrowPlants(templates, placements);
            }

            var patch = ManaCopyField.ClusterMetres;
            if (FadeDistance > 0.0f)
            {
                patch = Math.Clamp(FadeDistance / PatchesInFade, SmallestPatch, patch);
            }
            var field = new ManaCopyField($"{Owner.Name} Scatter", patch);
            var coarseFrom = float.MaxValue;
            for (var i = 0; i < templates.Length; i++)
            {
                // A model that did not load keeps its number, and no placement uses it.
                var near = templates[i] ?? new ManaSceneNode(Owner.Context, Matrix4x4.Identity);
                field.AddTemplate(near, _far.GetValueOrDefault(i), Sway);
                if (ManaPlantComponent.CoarseFrom(near) is { } from)
                {
                    coarseFrom = MathF.Min(coarseFrom, from);
                }
            }

            // Swapped together under the lock: the renderer may be collecting the old set on another thread.
            lock (Owner.Context.World.SceneLock)
            {
                _placements = placements.ToArray();
                _templates = templates;
                _field = field;
                _patch = patch;
                _coarseFrom = coarseFrom;
                _fieldFor = null;
            }
            RebuildColliders();
        }

        // A model with a Plant script in it stands for several plants: each copy is given one of them.
        private ManaSceneNode?[] GrowPlants(ManaSceneNode?[] templates, List<Placement> placements)
        {
            var all = new List<ManaSceneNode?>(templates);
            var kinds = new int[templates.Length][];
            for (var i = 0; i < templates.Length; i++)
            {
                kinds[i] = [i];
                if (templates[i] is not { } first)
                {
                    continue;
                }
                var variants = ManaPlantComponent.VariantsIn(first);
                if (!ManaPlantComponent.GrowTemplate(first))
                {
                    continue;
                }
                AddFar(i, Models[i], 0);
                for (var variant = 1; variant < variants; variant++)
                {
                    if (_library!.Place(Models[i], Matrix4x4.Identity) is not { } another)
                    {
                        break;
                    }
                    ManaPlantComponent.GrowTemplate(another, variant);
                    another.UpdateTransform();
                    kinds[i] = [.. kinds[i], all.Count];
                    AddFar(all.Count, Models[i], variant);
                    all.Add(another);
                }
            }
            for (var p = 0; p < placements.Count; p++)
            {
                var kind = kinds[placements[p].Model];
                // Spread by a step that shares no factor with a count of variants, so neighbours differ.
                placements[p] = placements[p] with { Model = kind[(int)((uint)p * 2654435761u % (uint)kind.Length)] };
            }
            return all.ToArray();
        }

        private void AddFar(int template, string model, int variant)
        {
            if (_library!.Place(model, Matrix4x4.Identity) is { } far)
            {
                ManaPlantComponent.GrowTemplate(far, variant, far: true);
                _far[template] = far;
            }
        }

        // Zero for a model that is no plant, whose bounds say how tall it is.
        private static float PlantHeight(ManaSceneNode? template)
        {
            if (template == null || !ManaPlantComponent.GrowTemplate(template))
            {
                return 0.0f;
            }
            var parts = new List<ManaRenderMeshInstance>();
            template.CollectRenderMeshInstances(parts);
            return parts.SelectMany(part => part.MeshData.Positions).Select(position => position.Y).DefaultIfEmpty().Max();
        }

        public override void OnRemoved()
        {
            base.OnRemoved();
            RemoveColliders();
            _placements = [];
            _field = null;
            _builtKey = null;
        }

        /// <summary>Hands the renderer the patches near enough to show, as instances.</summary>
        public void CollectRenderMeshInstances(List<ManaRenderMeshInstance> output, bool includeInEnvironmentCapture, byte postEffects)
        {
            if (_placements.Length == 0 || _field is not { } field)
            {
                return;
            }
            var world = Owner.WorldTransform;
            if (_fieldFor != world)
            {
                Stand(field, world);
            }

            Vector3? eye = Owner.Context.World.MainCamera?.Owner.WorldTransform.Translation;
            var fade = MathF.Max(FadeDistance, 0.0f);
            foreach (var (patch, centre) in _patches)
            {
                var shows = 1.0f;
                var coarse = false;
                if (eye is { } from)
                {
                    var distance = Vector3.Distance(from, centre);
                    coarse = distance > _coarseFrom;
                    if (fade > 0.0f)
                    {
                        shows = Math.Clamp((fade - distance) / (fade * FadeBand), 0.0f, 1.0f);
                    }
                }
                field.Show(patch, shows, coarse);
            }
            field.Collect(output, includeInEnvironmentCapture, postEffects);
        }

        private void Stand(ManaCopyField field, Matrix4x4 world)
        {
            field.Clear();
            _patches.Clear();
            var counts = new Dictionary<(int, int), int>();
            foreach (var placement in _placements)
            {
                var place = placement.Transform * world;
                var at = place.Translation;
                var patch = ((int)MathF.Floor(at.X / _patch), (int)MathF.Floor(at.Z / _patch));
                field.Add(patch, placement.Model, place);
                counts[patch] = counts.GetValueOrDefault(patch) + 1;
                _patches[patch] = _patches.GetValueOrDefault(patch) + at;
            }
            foreach (var (patch, count) in counts)
            {
                _patches[patch] /= count;
            }
            _fieldFor = world;
        }

        // A box trunk under each copy, on nodes of their own (a body needs one), only when asked for.
        private void RebuildColliders()
        {
            RemoveColliders();
            if (!Colliders || _placements.Length == 0 || Owner.Context.Physics is not { } physics)
            {
                return;
            }

            var group = new ManaSceneNode(Owner.Context, Matrix4x4.Identity) { Name = "Scatter Colliders", IsEditorTransient = true };
            lock (Owner.Context.World.SceneLock)
            {
                Owner.AddChild(group);
            }
            var width = Math.Clamp(ColliderWidth, 0.05f, 10.0f);
            var trunks = new List<(ManaSceneNode Node, float Height)>();
            foreach (var placement in _placements)
            {
                var height = PlantHeight(_templates[placement.Model]);
                if (height <= 0.0f)
                {
                    if (placement.Model >= Models.Length || _library?.Model(Models[placement.Model]) is not { } model)
                    {
                        continue;
                    }
                    height = model.BoundsMax.Y;
                }
                var size = Vector3.TransformNormal(Vector3.UnitY, placement.Transform).Length();
                var trunk = new ManaSceneNode(Owner.Context, Matrix4x4.CreateTranslation(placement.Transform.Translation))
                {
                    Name = "Scatter Collider",
                    IsEditorTransient = true
                };
                lock (Owner.Context.World.SceneLock)
                {
                    group.AddChild(trunk);
                }
                trunks.Add((trunk, MathF.Max(height * size, 0.1f)));
            }
            // From the group down, so each trunk's world place includes the terrain's before its body takes it.
            group.UpdateTransform();
            foreach (var (trunk, height) in trunks)
            {
                var body = physics.AddBoxBody(trunk, new Vector3(width, height, width), new Vector3(0.0f, height * 0.5f, 0.0f));
                body.FollowsVisualBounds = false;
            }
            _colliders = group;
        }

        private void RemoveColliders()
        {
            if (_colliders == null)
            {
                return;
            }
            var physics = Owner.Context.Physics;
            foreach (var trunk in _colliders.Children)
            {
                foreach (var body in trunk.Components.OfType<ManaCollisionComponent>().ToArray())
                {
                    if (physics != null && physics.PhysicsMap.ContainsKey(body.Body))
                    {
                        physics.RemoveBody(body.Body);
                    }
                }
            }
            lock (Owner.Context.World.SceneLock)
            {
                Owner.RemoveChild(_colliders);
            }
            _colliders = null;
        }

        /// <summary>One copy to place: which of <see cref="Models"/>, and where on the terrain (in its own frame).</summary>
        public readonly record struct Placement(int Model, Matrix4x4 Transform);

        // A jittered grid over the terrain, one candidate a cell, each with its own random numbers from the seed and the
        // cell -- so a stroke on one hill leaves the rest of the wood exactly where it stood.
        public IEnumerable<Placement> Plan()
        {
            if (Owner is not ManaTerrainNode terrain || Models.Length == 0)
            {
                yield break;
            }
            var density = MathF.Max(Density, 0.0f);
            if (density <= 0.0f || MaximumCount <= 0)
            {
                yield break;
            }
            var cell = 1.0f / MathF.Sqrt(density);
            var cellsX = Math.Max(1, (int)MathF.Ceiling(terrain.Width / cell));
            var cellsZ = Math.Max(1, (int)MathF.Ceiling(terrain.Depth / cell));
            var minimumUp = MathF.Cos(Math.Clamp(MaximumSlope, 0.0f, 90.0f) * MathF.PI / 180.0f);
            var edge = MathF.Max(0.1f, 1.0f - MinimumPaint) * 0.5f;
            var low = MathF.Min(Scale.X, Scale.Y);
            var high = MathF.Max(Scale.X, Scale.Y);
            var placed = 0;
            var roads = Roads();
            for (var cz = 0; cz < cellsZ; cz++)
            {
                for (var cx = 0; cx < cellsX; cx++)
                {
                    var random = new Random(CellSeed(Seed, cx, cz));
                    var x = -terrain.Width * 0.5f + (cx + random.NextSingle()) * cell;
                    var z = -terrain.Depth * 0.5f + (cz + random.NextSingle()) * cell;
                    var chance = random.NextSingle();
                    var model = random.Next(Models.Length);
                    var turn = random.NextSingle() * MathF.Tau;
                    var size = low + (high - low) * random.NextSingle();
                    if (!terrain.Covers(x, z))
                    {
                        continue;
                    }

                    // Sure inside the layer, fewer toward where its paint runs out.
                    var paint = terrain.PaintAt(x, z, (int)Layer);
                    var keep = Math.Clamp((paint - MinimumPaint) / edge + 0.5f, 0.0f, 1.0f);
                    if (chance >= keep)
                    {
                        continue;
                    }

                    var step = terrain.Spacing * 0.5f;
                    var normal = Vector3.Normalize(new Vector3(
                        terrain.HeightAt(x - step, z) - terrain.HeightAt(x + step, z),
                        2.0f * step,
                        terrain.HeightAt(x, z - step) - terrain.HeightAt(x, z + step)));
                    if (normal.Y < minimumUp)
                    {
                        continue;
                    }

                    if (roads != null && roads.Covers(Vector3.Transform(new Vector3(x, terrain.HeightAt(x, z), z), terrain.WorldTransform)))
                    {
                        continue;
                    }

                    var up = Vector3.Normalize(Vector3.Lerp(Vector3.UnitY, normal, Math.Clamp(FollowSlope, 0.0f, 1.0f)));
                    var lean = Lean(up);
                    var spin = Matrix4x4.Identity;
                    if (RandomTurn)
                    {
                        spin = Matrix4x4.CreateRotationY(turn);
                    }
                    var transform = Matrix4x4.CreateScale(size) * spin * lean
                        * Matrix4x4.CreateTranslation(x, terrain.HeightAt(x, z), z);
                    yield return new Placement(model, transform);
                    placed++;
                    if (placed >= MaximumCount)
                    {
                        yield break;
                    }
                }
            }
        }

        // HashCode.Combine is salted per process, so it would grow another wood each launch; this mix never changes.
        private static int CellSeed(int seed, int x, int z)
        {
            unchecked
            {
                var hash = (uint)seed * 0x9E3779B1u;
                hash ^= (uint)x * 0x85EBCA77u;
                hash = (hash << 13) | (hash >> 19);
                hash ^= (uint)z * 0xC2B2AE3Du;
                hash ^= hash >> 16;
                hash *= 0x7FEB352Du;
                hash ^= hash >> 15;
                return (int)hash;
            }
        }

        // The rotation taking straight up to the given direction.
        private static Matrix4x4 Lean(Vector3 up)
        {
            var axis = Vector3.Cross(Vector3.UnitY, up);
            var length = axis.Length();
            if (length < 1e-5f)
            {
                return Matrix4x4.Identity;
            }
            return Matrix4x4.CreateFromAxisAngle(axis / length, MathF.Asin(Math.Clamp(length, 0.0f, 1.0f)));
        }
    }
}
