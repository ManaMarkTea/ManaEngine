using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Mana.Code.Models;
using Mana.Code.Nodes;
using ManaCore.Graphics;

namespace Mana.Code.Components
{
    /// <summary>
    /// Grass, trees or rocks strewn over a terrain where one of its paint layers is (on a <see cref="ManaTerrainNode"/>):
    /// a jittered grid at <see cref="Density"/> a square metre, kept off steep ground, each copy turned and sized at
    /// random from <see cref="Seed"/>, so the same settings always grow the same wood. Copies are no nodes: the
    /// component hands the renderer one draw record per copy and part (cached until the terrain moves), so they draw
    /// instanced at the cost of a list, not a tree walk. They are never saved, and regrow a moment after the terrain is
    /// sculpted or painted. Several on one terrain make the layers: grass, then bushes, then trees.
    /// </summary>
    public sealed class ManaScatterComponent : ManaComponent, IManaRenderInstanceSource
    {
        /// <summary>What to strew, picked at random for each spot.</summary>
        [ModelPath, Category("Scatter")]
        public string[] Models { get; set; } = [];

        /// <summary>The paint layer it grows on: 0 grass, 1 dirt, 2 rock, 3 sand (the Terrain window's order).</summary>
        [Category("Scatter"), Range(0, 3)]
        public int Layer { get; set; }

        /// <summary>Copies a square metre where the layer is fully painted.</summary>
        [Category("Scatter"), Range(0, 4)]
        public float Density { get; set; } = 0.1f;

        /// <summary>How much of the layer a spot needs: copies thin out around it, so patches have soft edges.</summary>
        [Category("Scatter"), Range(0, 1)]
        public float MinimumPaint { get; set; } = 0.5f;

        /// <summary>Steeper ground than this, in degrees, is left bare.</summary>
        [Category("Scatter"), Range(0, 90)]
        public float MaximumSlope { get; set; } = 35.0f;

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

        /// <summary>Metres from the camera past which copies are not drawn, shrinking away over the last quarter; 0 draws them all (grass wants one).</summary>
        [Category("Look"), Range(0, 1000)]
        public float FadeDistance { get; set; }

        /// <summary>A solid trunk under each copy, so the player walks round trees rather than through them.</summary>
        [Category("Collision")]
        public bool Colliders { get; set; }

        /// <summary>The trunk's width in metres (its height is the copy's).</summary>
        [Category("Collision"), Range(0.05, 10)]
        public float ColliderWidth { get; set; } = 0.5f;

        // After a brush stroke, wait this long for it to finish before regrowing.
        private const long SettleMilliseconds = 300;
        // The share of the fade distance over which copies shrink away rather than pop.
        private const float FadeBand = 0.25f;

        private ManaModelLibrary? _library;
        private Placement[] _placements = [];
        private ManaSceneNode?[] _templates = [];
        private ManaRenderMeshInstance[][] _parts = [];
        private ManaSceneNode? _colliders;

        // The draw records for the terrain where it stands, and what they were made for.
        private ManaRenderMeshInstance[] _copies = [];
        private int[] _copyPlacement = [];
        private int[] _copyPart = [];
        private Vector3[] _placementCentres = [];
        private Matrix4x4 _copiesFor;
        private bool _copiesEnvironment;
        private byte _copiesEffects;
        private bool _copiesValid;
        private readonly List<ManaRenderMeshInstance> _scratch = new();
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
            return $"{string.Join(';', Models)}|{Layer}|{Density}|{MinimumPaint}|{MaximumSlope}|{Seed}|{Scale}|{FollowSlope}|{RandomTurn}|{MaximumCount}|{Colliders}|{ColliderWidth}|{revision}";
        }

        /// <summary>Clears the copies and grows them again from the settings and the ground as it is now.</summary>
        public void Rebuild()
        {
            _builtKey = Key();
            var placements = new List<Placement>();
            var templates = new ManaSceneNode?[Models.Length];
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
            }

            // Swapped together under the lock: the renderer may be collecting the old set on another thread.
            lock (Owner.Context.World.SceneLock)
            {
                _placements = placements.ToArray();
                _templates = templates;
                _parts = new ManaRenderMeshInstance[templates.Length][];
                _copiesValid = false;
            }
            RebuildColliders();
        }

        public override void OnRemoved()
        {
            base.OnRemoved();
            RemoveColliders();
            _placements = [];
            _copies = [];
            _copiesValid = false;
            _builtKey = null;
        }

        /// <summary>Hands the renderer every copy: cached records while nothing moved, and only the fading ones made anew.</summary>
        public void CollectRenderMeshInstances(List<ManaRenderMeshInstance> output, bool includeInEnvironmentCapture, byte postEffects)
        {
            if (_placements.Length == 0)
            {
                return;
            }

            var world = Owner.WorldTransform;
            if (RefreshParts() || !_copiesValid || world != _copiesFor
                || includeInEnvironmentCapture != _copiesEnvironment || postEffects != _copiesEffects)
            {
                BuildCopies(world, includeInEnvironmentCapture, postEffects);
            }

            var fade = MathF.Max(FadeDistance, 0.0f);
            if (fade <= 0.0f || Owner.Context.World.MainCamera is not { } camera)
            {
                output.AddRange(_copies);
                return;
            }

            var eye = camera.Owner.WorldTransform.Translation;
            var shrinkFrom = fade * (1.0f - FadeBand);
            for (var i = 0; i < _copies.Length; i++)
            {
                var placement = _copyPlacement[i];
                var distance = Vector3.Distance(eye, _placementCentres[placement]);
                if (distance >= fade)
                {
                    continue;
                }
                if (distance <= shrinkFrom)
                {
                    output.Add(_copies[i]);
                    continue;
                }
                // Shrunk about its own foot, so it sinks into the grass rather than winking out.
                var share = (fade - distance) / (fade - shrinkFrom);
                var part = _parts[_placements[placement].Model][_copyPart[i]];
                output.Add(_copies[i] with
                {
                    WorldTransform = part.WorldTransform * Matrix4x4.CreateScale(share) * _placements[placement].Transform * world
                });
            }
        }

        // The templates' own draw records, read again each frame (a handful) so a texture decoded late is picked up.
        private bool RefreshParts()
        {
            var changed = false;
            for (var model = 0; model < _templates.Length; model++)
            {
                if (_templates[model] is not { } template)
                {
                    _parts[model] = [];
                    continue;
                }
                _scratch.Clear();
                template.CollectRenderMeshInstances(_scratch);
                var previous = _parts[model];
                if (previous == null || previous.Length != _scratch.Count || !SameParts(previous, _scratch))
                {
                    _parts[model] = _scratch.ToArray();
                    changed = true;
                }
            }
            return changed;
        }

        private static bool SameParts(ManaRenderMeshInstance[] previous, List<ManaRenderMeshInstance> now)
        {
            for (var i = 0; i < previous.Length; i++)
            {
                if (!ReferenceEquals(previous[i].MeshData, now[i].MeshData) || previous[i].MeshVersion != now[i].MeshVersion
                    || previous[i].Albedo != now[i].Albedo || previous[i].WorldTransform != now[i].WorldTransform)
                {
                    return false;
                }
            }
            return true;
        }

        private void BuildCopies(Matrix4x4 world, bool includeInEnvironmentCapture, byte postEffects)
        {
            var copies = new List<ManaRenderMeshInstance>();
            var owners = new List<int>();
            var partIndexes = new List<int>();
            _placementCentres = new Vector3[_placements.Length];
            for (var p = 0; p < _placements.Length; p++)
            {
                var placement = _placements[p];
                var place = placement.Transform * world;
                _placementCentres[p] = place.Translation;
                var parts = _parts[placement.Model];
                for (var index = 0; index < parts.Length; index++)
                {
                    var part = parts[index];
                    partIndexes.Add(index);
                    copies.Add(part with
                    {
                        // Each copy is its own scene mesh to the renderer, which instances the ones that share geometry.
                        InstanceKey = $"{part.InstanceKey}#{p}",
                        WorldTransform = part.WorldTransform * place,
                        PrecisePosition = null,
                        IncludeInEnvironmentCapture = includeInEnvironmentCapture,
                        PostEffects = (byte)(part.PostEffects | postEffects),
                        OutlineEnabled = false,
                        SelectionWireframe = false
                    });
                    owners.Add(p);
                }
            }
            _copies = copies.ToArray();
            _copyPlacement = owners.ToArray();
            _copyPart = partIndexes.ToArray();
            _copiesFor = world;
            _copiesEnvironment = includeInEnvironmentCapture;
            _copiesEffects = postEffects;
            _copiesValid = true;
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
                var model = _library?.Model(Models[placement.Model]);
                if (model == null)
                {
                    continue;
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
                trunks.Add((trunk, MathF.Max(model.BoundsMax.Y * size, 0.1f)));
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
                    var paint = terrain.PaintAt(x, z, Layer);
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
