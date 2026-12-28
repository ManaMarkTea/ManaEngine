using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Mana.Code.Materials;
using Mana.Code.Nodes;
using Mana.Code.Roads;
using ManaCore.Graphics;

namespace Mana.Code.Components
{
    /// <summary>
    /// A road through this node's children that carry a <see cref="ManaRoadPointComponent"/>, in order. It lies on whatever
    /// terrain is under it, lifted where the ground would come through, and its edges end the way its style's do: dirt
    /// thins out over the ground, a street has kerbs. The meshes are editor-transient, never saved, and follow the
    /// points, the settings and the terrain as they change. The points' own shapes are handles, hidden in play.
    /// </summary>
    public sealed class ManaRoadComponent : ManaComponent
    {
        public const string ScriptType = "Road";

        [Category("Road")]
        public ManaRoadStyle Style { get; set; } = ManaRoadStyle.Dirt;

        /// <summary>Metres a lane.</summary>
        [Range(2, 8), Category("Road")]
        public float LaneWidth { get; set; } = 3.5f;

        /// <summary>Metres over which the road changes to another number of lanes.</summary>
        [Range(4, 100), Category("Road")]
        public float Taper { get; set; } = 24.0f;

        /// <summary>The last point joins the first.</summary>
        [Category("Road")]
        public bool Loop { get; set; }

        /// <summary>Every lane runs the same way, so no yellow line parts them.</summary>
        [Category("Road")]
        public bool OneWay { get; set; }

        /// <summary>Lies on the terrain under it. Off, it goes through its points' own heights, in the air if they are.</summary>
        [Category("Ground")]
        public bool FollowGround { get; set; } = true;

        /// <summary>How far the edges and ends fade into the ground, as a multiple of the style's own reach.</summary>
        [Range(0, 3), Category("Ground")]
        public float Blend { get; set; } = 1.0f;

        /// <summary>The most the road leans, to bends and to slopes across it, degrees.</summary>
        [Range(0, 30), Category("Ground")]
        public float MaxBank { get; set; } = 7.0f;

        /// <summary>RGB hex colours to use in place of the style's, separated by spaces: one for the surface, or several for bands across it.</summary>
        [Category("Look")]
        public string Colors { get; set; } = "";

        /// <summary>Solid, so that what drives or walks on it stands on it.</summary>
        [Category("Collision")]
        public bool Solid { get; set; } = true;

        // While a point is dragged the road follows this often, not every frame.
        private const long RebuildMilliseconds = 120;
        // Finding the terrains walks the whole level, so not every frame either.
        private const long SearchMilliseconds = 500;

        private readonly ManaRoadParts _parts;
        private readonly Dictionary<ManaRoadJunctionComponent, ManaRoadCut[]> _cuts = new();
        private List<ManaTerrainNode> _terrains = new();
        private int? _built;
        private int? _shape;
        private long _builtAt;
        private long _searchedAt = long.MinValue / 2;

        public ManaRoadComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Road";
            _parts = new ManaRoadParts(owner, "Road");
        }

        /// <summary>The road as it lies now, in this node's frame; null while it has too few points.</summary>
        [System.Text.Json.Serialization.JsonIgnore, Browsable(false)]
        public ManaRoadPath? Path { get; private set; }

        /// <summary>What laid the road as it is now, for a junction to join.</summary>
        [System.Text.Json.Serialization.JsonIgnore, Browsable(false)]
        public ManaRoadMesher? Mesher { get; private set; }

        /// <summary>Metres of kerb and pavement past each edge.</summary>
        internal float Verge => ManaRoadMesher.Verge(Look());

        /// <summary>Counts the times the road was laid another way; making room for a junction is not one.</summary>
        [System.Text.Json.Serialization.JsonIgnore, Browsable(false)]
        public int Revision { get; private set; }

        /// <summary>A style's name as a person reads it.</summary>
        public static string StyleName(ManaRoadStyle style) => style switch
        {
            ManaRoadStyle.CityAsphalt => "City Asphalt",
            ManaRoadStyle.CountryAsphalt => "Country Asphalt",
            _ => style.ToString()
        };

        public override void BeginPlay()
        {
            base.BeginPlay();
            ShowHandles(false);
        }

        public override void EndPlay()
        {
            base.EndPlay();
            ShowHandles(true);
        }

        private void ShowHandles(bool visible)
        {
            foreach (var point in Owner.Children.Where(child => child.GetComponent<ManaRoadPointComponent>() != null))
            {
                foreach (var renderer in point.Components.OfType<MeshRendererComponent>())
                {
                    renderer.IsVisible = visible;
                }
            }
        }

        public override void UpdateComponent()
        {
            base.UpdateComponent();
            var now = Environment.TickCount64;
            if (now - _searchedAt >= SearchMilliseconds)
            {
                _searchedAt = now;
                _terrains = ManaRoadGround.All<ManaTerrainNode>(Owner.Context);
            }
            if (Key() != _built && (_built == null || now - _builtAt >= RebuildMilliseconds))
            {
                Rebuild();
            }
        }

        /// <summary>What a junction must leave this road without; null gives it back. The road is laid again at its next update.</summary>
        internal void Cut(ManaRoadJunctionComponent junction, IReadOnlyList<ManaRoadCut>? cuts)
        {
            if (cuts is not { Count: > 0 })
            {
                _cuts.Remove(junction);
                return;
            }
            _cuts[junction] = cuts.ToArray();
        }

        private int Key()
        {
            var key = new HashCode();
            key.Add(ShapeKey());
            foreach (var cut in _cuts.Values.SelectMany(cuts => cuts))
            {
                key.Add(cut);
            }
            return key.ToHashCode();
        }

        private int ShapeKey()
        {
            var key = new HashCode();
            key.Add(Style);
            key.Add(LaneWidth);
            key.Add(Taper);
            key.Add(Loop);
            key.Add(OneWay);
            key.Add(FollowGround);
            key.Add(Blend);
            key.Add(MaxBank);
            key.Add(Colors);
            key.Add(Solid);
            key.Add(Owner.WorldTransform);
            foreach (var child in Owner.Children)
            {
                if (child.GetComponent<ManaRoadPointComponent>() is { } point)
                {
                    key.Add(child.Position);
                    key.Add(point.Lanes);
                    key.Add(point.Width);
                }
            }
            foreach (var terrain in _terrains)
            {
                key.Add(terrain.Revision);
                key.Add(terrain.WorldTransform);
            }
            return key.ToHashCode();
        }

        /// <summary>Lays the road again from its points and the ground as they are now.</summary>
        public void Rebuild()
        {
            _terrains = ManaRoadGround.All<ManaTerrainNode>(Owner.Context);
            _built = Key();
            var shape = ShapeKey();
            if (_shape != shape)
            {
                _shape = shape;
                Revision++;
            }
            _builtAt = Environment.TickCount64;

            var knots = new List<ManaRoadKnot>();
            foreach (var child in Owner.Children)
            {
                if (child.GetComponent<ManaRoadPointComponent>() is { } point)
                {
                    knots.Add(new ManaRoadKnot(child.Position, Math.Clamp(point.Lanes, 1, 8), point.Width));
                }
            }
            var look = Look();
            var ground = ManaRoadGround.Under(_terrains, Owner.WorldTransform);
            Func<float, float, float?>? follow = null;
            if (FollowGround)
            {
                follow = ground;
            }
            Path = ManaRoadPath.Build(knots, new ManaRoadPathSettings
            {
                LaneWidth = LaneWidth, Taper = Taper, Loop = Loop, MaxBankDegrees = MaxBank, Ground = follow,
                Verge = ManaRoadMesher.Verge(look)
            });
            if (Path == null)
            {
                Mesher = null;
                _parts.Clear();
                return;
            }
            Mesher = new ManaRoadMesher(Path, look, ground, OneWay, Blend) { Cuts = _cuts.Values.SelectMany(cuts => cuts).ToArray() };
            _parts.Lay(Mesher.Build(), look, Solid);
        }

        public override void OnRemoved()
        {
            base.OnRemoved();
            _parts.Remove();
            Path = null;
            Mesher = null;
            _built = null;
        }

        private ManaRoadLook Look()
        {
            var look = ManaRoadLook.Of(Style);
            var colors = Parse(Colors);
            if (colors.Length == 1)
            {
                return look with { Surface = colors[0], Bands = null };
            }
            if (colors.Length > 1)
            {
                return look with { Bands = colors };
            }
            return look;
        }

        internal static Vector3[] Parse(string text)
        {
            var colors = new List<Vector3>();
            foreach (var word in (text ?? "").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries))
            {
                if (word.TrimStart('#') is { Length: 6 } hex
                    && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var rgb))
                {
                    colors.Add(new Vector3((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255) / 255.0f);
                }
            }
            return colors.ToArray();
        }
    }
}
