using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Mana.Code.Nodes;
using Mana.Code.Roads;

namespace Mana.Code.Components
{
    /// <summary>
    /// Joins the roads (<see cref="ManaRoadComponent"/>) that pass or end near this node, at about its height: a crossroads,
    /// a T, a fork, or two different roads end to end. Each road is cut short and one surface laid between them with
    /// rounded corners, in the style of the widest. It follows the roads as they are dragged. Its meshes are
    /// editor-transient, never saved; the node's own shape is a handle, hidden in play.
    /// </summary>
    public sealed class ManaRoadJunctionComponent : ManaComponent
    {
        public const string ScriptType = "RoadJunction";

        /// <summary>Roads that pass or end within this many metres join.</summary>
        [Range(1, 40), Category("Junction")]
        public float Reach { get; set; } = 8.0f;

        /// <summary>How far back the corners start to bend, metres: more makes wider, gentler ones.</summary>
        [Range(0.5, 30), Category("Junction")]
        public float Corner { get; set; } = 6.0f;

        /// <summary>Which painted roads get a stop line: those that end here when another runs through, all, or none.</summary>
        [Category("Junction")]
        public ManaRoadStops Stops { get; set; } = ManaRoadStops.Joining;

        /// <summary>Zebra crossings over the roads that have pavements.</summary>
        [Category("Junction")]
        public bool Crossings { get; set; } = true;

        /// <summary>Solid, so that what drives or walks on it stands on it.</summary>
        [Category("Collision")]
        public bool Solid { get; set; } = true;

        // Finding the roads and terrains walks the whole level, so not every frame.
        private const long SearchMilliseconds = 500;
        private const long RebuildMilliseconds = 120;

        private readonly ManaRoadParts _parts;
        private List<ManaRoadComponent> _roads = new();
        private List<ManaTerrainNode> _terrains = new();
        private List<ManaRoadJunctionComponent> _junctions = new();
        private int? _built;
        private long _builtAt;
        private long _searchedAt = long.MinValue / 2;

        public ManaRoadJunctionComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Road Junction";
            _parts = new ManaRoadParts(owner, "Road Junction");
        }

        /// <summary>The junction as it lies now, in the world's frame; null while fewer than two roads meet here.</summary>
        [System.Text.Json.Serialization.JsonIgnore, Browsable(false)]
        public ManaRoadJunction? Junction { get; private set; }

        public override void BeginPlay()
        {
            base.BeginPlay();
            ShowHandle(false);
        }

        public override void EndPlay()
        {
            base.EndPlay();
            ShowHandle(true);
        }

        private void ShowHandle(bool visible)
        {
            foreach (var renderer in Owner.Components.OfType<MeshRendererComponent>())
            {
                renderer.IsVisible = visible;
            }
        }

        public override void UpdateComponent()
        {
            base.UpdateComponent();
            var now = Environment.TickCount64;
            if (now - _searchedAt >= SearchMilliseconds)
            {
                _searchedAt = now;
                Search();
            }
            if (Key() != _built && (_built == null || now - _builtAt >= RebuildMilliseconds))
            {
                Rebuild();
            }
        }

        private void Search()
        {
            var roads = ManaRoadGround.All<ManaRoadComponent>(Owner.Context);
            foreach (var gone in _roads.Except(roads))
            {
                gone.Cut(this, null);
            }
            _roads = roads;
            _terrains = ManaRoadGround.All<ManaTerrainNode>(Owner.Context);
            _junctions = ManaRoadGround.All<ManaRoadJunctionComponent>(Owner.Context);
        }

        /// <summary>Half way to the nearest other junction, less a little, so some road is left between the two.</summary>
        private float Room()
        {
            var room = new ManaRoadJunctionSettings().Room;
            foreach (var other in _junctions)
            {
                if (other != this)
                {
                    room = MathF.Min(room, Vector3.Distance(other.Owner.WorldTransform.Translation, Owner.WorldTransform.Translation) * 0.5f - 1.5f);
                }
            }
            return room;
        }

        /// <summary>Counts the times the junction was laid.</summary>
        internal int Revision { get; private set; }

        private int Key()
        {
            var key = new HashCode();
            key.Add(Reach);
            key.Add(Corner);
            key.Add(Stops);
            key.Add(Crossings);
            key.Add(Solid);
            key.Add(Room());
            key.Add(Owner.WorldTransform);
            foreach (var road in _roads)
            {
                key.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(road));
                key.Add(road.Revision);
            }
            foreach (var terrain in _terrains)
            {
                key.Add(terrain.Revision);
                key.Add(terrain.WorldTransform);
            }
            return key.ToHashCode();
        }

        /// <summary>Joins the roads as they lie now. Each makes room at its own next update.</summary>
        public void Rebuild()
        {
            Search();
            _built = Key();
            Revision++;
            _builtAt = Environment.TickCount64;

            var laid = new List<ManaRoadComponent>();
            var approaches = new List<ManaRoadApproach>();
            foreach (var road in _roads)
            {
                if (road.Mesher is { } mesher)
                {
                    laid.Add(road);
                    approaches.Add(new ManaRoadApproach(mesher, road.Owner.WorldTransform, road.OneWay));
                }
            }
            Junction = ManaRoadJunction.Build(Owner.WorldTransform.Translation, approaches,
                new ManaRoadJunctionSettings { Reach = Reach, Room = Room(), Corner = Corner, Stops = Stops, Crossings = Crossings },
                ManaRoadGround.Under(_terrains, Matrix4x4.Identity));
            for (var i = 0; i < laid.Count; i++)
            {
                laid[i].Cut(this, Junction?.Cuts[i]);
            }
            if (Junction?.Chunk is not { } chunk || !Matrix4x4.Invert(Owner.WorldTransform, out var toOwner))
            {
                _parts.Clear();
                return;
            }
            // Laid in the world's frame, so however this node is turned or sized the roads still meet it.
            _parts.Lay([chunk], Junction.Look, Solid, toOwner);
        }

        public override void OnRemoved()
        {
            base.OnRemoved();
            foreach (var road in _roads)
            {
                road.Cut(this, null);
            }
            _roads = new();
            _parts.Remove();
            Junction = null;
            _built = null;
        }
    }
}
