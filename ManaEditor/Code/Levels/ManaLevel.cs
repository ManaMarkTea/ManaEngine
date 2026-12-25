using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mana.Code.Levels;

namespace ManaEditor.Code.Levels
{
    /// <summary>
    /// A saved level: the things somebody placed, and where the camera was looking when they saved.
    /// <para>
    /// Deliberately not a snapshot of the whole world. Editor infrastructure such as construction planes,
    /// cursor markers, and transient diagnostics has no <see cref="ManaLevelSource"/> and is never captured.
    /// Models, voxel assets, and streamed planets are authored nodes and therefore live in level files.
    /// </para>
    /// </summary>
    public sealed class ManaLevel
    {
        /// <summary>Stamped into every file so a wrong-format JSON fails with a sentence, not a null ref.</summary>
        public const string FormatName = "mana-level";

        /// <summary>Bump when an older file can no longer be read as-is.</summary>
        public const int CurrentVersion = 2;

        public const string FileExtension = ".manalevel";

        public string Format { get; set; } = FormatName;

        public int Version { get; set; } = CurrentVersion;

        public string Name { get; set; } = "Untitled";

        /// <summary>Publishing: whether the web build's level selector lists it, and how. Left out when unset.</summary>
        public ManaLevelWeb? Web { get; set; }

        /// <summary>Where the editor camera was. Restored on load so a level opens looking at itself.</summary>
        public ManaLevelCamera? Camera { get; set; }

        /// <summary>Optional: the sky the level wants -- a night with the stars out, say. Absent leaves the editor's own sky alone.</summary>
        public ManaLevelSky? Sky { get; set; }

        /// <summary>Optional: the level's game modes -- its rules -- run on Play, each with its settings. See ManaLevelGameModes.</summary>
        public List<ManaLevelGameModeEntry>? GameModes { get; set; }

        public List<ManaLevelNode> Nodes { get; set; } = new();

        /// <summary>Source packs needed by this level; web builds publish their converted assets in the catalog.</summary>
        public List<ManaLevelDownload>? Downloads { get; set; }

        public ManaLevelNode? PlayerStart =>
            FindPlayerStart(Nodes);

        private static ManaLevelNode? FindPlayerStart(IEnumerable<ManaLevelNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node.Kind == ManaLevelSourceKind.PlayerStart)
                {
                    return node;
                }

                if (node.Children is { Count: > 0 })
                {
                    var childStart = FindPlayerStart(node.Children);
                    if (childStart != null)
                    {
                        return childStart;
                    }
                }
            }

            return null;
        }

        // ---- File I/O ---------------------------------------------------------------------------------

        // Why level JSON may use reflection in a trimmed build: ManaEditor.Web roots these DTOs and turns it back on.
        internal const string ReflectionJson = "Level and prefab DTOs are rooted by the web build (TrimmerRootAssembly), which enables reflection JSON.";

        internal static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(), new ManaLevelVector2Converter(), new ManaLevelVector3Converter(), new ManaLevelVector4Converter(), new ManaComponentReferenceConverter() }
        };

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = ManaLevel.ReflectionJson)]
        public string ToJson() => ManaCore.Serialization.ManaJsonFormat.Indent(JsonSerializer.Serialize(this, SerializerOptions));

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = ManaLevel.ReflectionJson)]
        public static ManaLevel FromJson(string json)
        {
            var level = JsonSerializer.Deserialize<ManaLevel>(json, SerializerOptions)
                ?? throw new InvalidDataException("Level file is empty.");

            if (!string.Equals(level.Format, FormatName, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Not a Mana level file (format '{level.Format}', expected '{FormatName}').");
            }

            if (level.Version > CurrentVersion)
            {
                throw new InvalidDataException(
                    $"Level was saved by a newer build (version {level.Version}, this build reads {CurrentVersion}).");
            }

            return level;
        }

        public void Save(string path)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Written beside the target and moved into place, so a crash mid-write leaves the previous
            // level intact rather than a half-file that will not parse.
            var temporaryPath = path + ".tmp";
            File.WriteAllText(temporaryPath, ToJson());
            File.Move(temporaryPath, path, overwrite: true);
        }

        public static ManaLevel Load(string path) => FromJson(File.ReadAllText(path));
    }

    public sealed class ManaLevelDownload
    {
        public string File { get; set; } = "";
        public string Url { get; set; } = "";
        public string Sha256 { get; set; } = "";
    }

    /// <summary>A level's publishing (ManaScenePublishing as saved): read by Tools/WebAssets/publish_assets.py.</summary>
    public sealed class ManaLevelWeb
    {
        public bool Publish { get; set; }
        public string? Description { get; set; }
        public int? Order { get; set; }

        public static ManaLevelWeb? From(Mana.ManaScenePublishing publishing) => publishing.IsDefault
            ? null
            : new ManaLevelWeb
            {
                Publish = publishing.PublishToWeb,
                Description = publishing.Description.Length > 0 ? publishing.Description : null,
                Order = publishing.Order != Mana.ManaScenePublishing.DefaultOrder ? publishing.Order : null
            };

        public Mana.ManaScenePublishing ToPublishing() => new()
        {
            PublishToWeb = Publish,
            Description = Description ?? string.Empty,
            Order = Order ?? Mana.ManaScenePublishing.DefaultOrder
        };
    }

    /// <summary>The sky a level asks for when it opens; any field left out keeps the current setting.</summary>
    public sealed class ManaLevelSky
    {
        /// <summary>Day, DayNightCycle, Space or Photo.</summary>
        public string? Mode { get; set; }

        /// <summary>The simulated local date and time, ISO 8601 (it fixes the stars and the moon).</summary>
        public DateTimeOffset? DateTime { get; set; }

        /// <summary>Simulated seconds per real second; 0 holds the sky still, 600 turns it visibly.</summary>
        public float? TimeSpeed { get; set; }

        public bool? ConstellationLines { get; set; }

        /// <summary>The picture the Photo sky shows and reflects (an equirectangular PNG or JPEG); the default when absent.</summary>
        public string? Photo { get; set; }

        /// <summary>The camera's exposure, for a level lit brighter or dimmer than the default sky (a strong sun).</summary>
        public float? Exposure { get; set; }

        public void ApplyTo(ManaCore.Graphics.ManaIrradianceSettings sky)
        {
            if (Enum.TryParse<ManaCore.Graphics.ManaSkyMode>(Mode, true, out var mode))
            {
                sky.Sky = mode;
            }
            if (DateTime is { } time)
            {
                sky.SkyDateTime = time;
                sky.RealTime = false;
                sky.TimeOfDay = sky.DaySystem == ManaCore.Graphics.ManaSkyDaySystem.Sidereal
                    ? ManaCore.Graphics.ManaSky.SiderealPhaseAt(time)
                    : ManaCore.Graphics.ManaSky.PhaseAt(time.TimeOfDay.TotalHours);
                sky.TimeSpeed = TimeSpeed ?? 0.0f;
            }
            else if (TimeSpeed is { } speed)
            {
                sky.TimeSpeed = speed;
            }
            if (ConstellationLines is { } lines)
            {
                sky.ConstellationLines = lines;
            }
            if (Exposure is { } exposure)
            {
                sky.Exposure = exposure;
            }
        }
    }

    public sealed class ManaLevelCamera
    {
        public float[] Position { get; set; } = new float[3];

        /// <summary>Euler angles in radians, matching ManaSceneNode.Rotation.</summary>
        public float[] Rotation { get; set; } = new float[3];
    }

    /// <summary>
    /// One placed thing. <see cref="Kind"/> decides which of the optional members below carry meaning --
    /// a mesh has an <see cref="Asset"/>, a primitive has a <see cref="Shape"/>, a voxel node has
    /// <see cref="Voxels"/> or an external asset, a planet has <see cref="Planet"/>, water has
    /// <see cref="Water"/>, a grid map has <see cref="GridMap"/>, a group has <see cref="Children"/>, and a player start has none of them.
    /// </summary>
    public sealed class ManaLevelNode
    {
        public string? Id { get; set; }
        public Assets.ManaPrefabReference? Prefab { get; set; }
        public string Name { get; set; } = string.Empty;

        public ManaLevelSourceKind Kind { get; set; }

        public float[] Position { get; set; } = new float[3];

        /// <summary>Euler angles in radians.</summary>
        public float[] Rotation { get; set; } = new float[3];

        public float[] Scale { get; set; } = { 1.0f, 1.0f, 1.0f };

        public string? Shape { get; set; }

        public string? Asset { get; set; }

        /// <summary>On a level instance: the level placed here, content-relative (<c>@BrindleBay/Levels/Glasshouse Cafe.manalevel</c>).</summary>
        public string? Level { get; set; }

        /// <summary>On a level instance: the point of the placed level that lands on this node's position (and that it
        /// turns about) -- a story set's stage centre, [48, 0, 48]. Zero when left out.</summary>
        public float[]? LevelOrigin { get; set; }

        public float[]? Color { get; set; }

        /// <summary>
        /// Visual size passed to the shape factory; see the note on <see cref="ManaLevelSource"/>.
        /// </summary>
        public float[]? Size { get; set; }

        public ManaLevelCollision? Collision { get; set; }

        /// <summary>On a shape: its material, where it differs from the one the shape is built with.</summary>
        public ManaLevelMaterial? Material { get; set; }
        public Dictionary<int, ManaLevelMaterial>? MeshMaterials { get; set; }

        /// <summary>On a mesh: allow the renderer to batch compatible static parts without changing the editable hierarchy.</summary>
        public bool? MergeParts { get; set; }

        public ManaLevelVoxels? Voxels { get; set; }

        public ManaLevelPlanet? Planet { get; set; }

        public ManaLevelWater? Water { get; set; }

        public ManaLevelGridMap? GridMap { get; set; }

        public ManaLevelTerrain? Terrain { get; set; }

        /// <summary>On a Player Start: which character the player is, when the level cares.</summary>
        public ManaLevelCharacter? Character { get; set; }

        public List<ManaLevelScript>? Scripts { get; set; }

        /// <summary>Scene-local box colliders on descendants recreated from a mesh asset.</summary>
        public List<ManaLevelChildColliders>? ChildColliders { get; set; }

        public List<ManaLevelMeshPart>? MeshParts { get; set; }

        public List<ManaLevelNode>? Children { get; set; }
    }

    public sealed class ManaLevelMeshPart
    {
        public int[] Path { get; set; } = [];
        public string[] Names { get; set; } = [];
        public string? Name { get; set; }
        public bool Deleted { get; set; }
        public List<ManaLevelMaterial>? Materials { get; set; }
        public Vector3 Position { get; set; }
        public Vector3 Rotation { get; set; }
        public Vector3 Scale { get; set; } = Vector3.One;
        public List<ManaLevelScript>? Scripts { get; set; }
    }

    public sealed class ManaLevelChildColliders
    {
        public int[] Path { get; set; } = [];
        public string[] Names { get; set; } = [];
        public List<ManaLevelBoxCollider> Boxes { get; set; } = [];
    }

    public sealed class ManaLevelBoxCollider
    {
        public Vector3 Size { get; set; } = Vector3.One;
        public Vector3 Center { get; set; }
    }

    /// <summary>
    /// The character a level wants its player to be: a model by pack and name, and how tall to make it.
    /// Kenney's packs differ a lot in scale (a mini-dungeon hero is under a metre), and a course is built for
    /// a particular height, so the level says what height it was built for.
    /// </summary>
    public sealed class ManaLevelCharacter
    {
        /// <summary>The asset pack, as the character catalog names it -- the zip's file name without its extension.</summary>
        public string Pack { get; set; } = string.Empty;

        /// <summary>The model's name within the pack, e.g. <c>character-human</c>.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Height to scale the model to, in world units; zero keeps its own size. A start with no character
        /// entry at all gets ManaPlayerStartNode.DefaultCharacterHeight.
        /// </summary>
        public float Height { get; set; }
    }

    /// <summary>A kinematic collider, so authored terrain is still solid after loading.</summary>
    public sealed class ManaLevelCollision
    {
        /// <summary>
        /// When true, the box is rebuilt from the rendered mesh bounds instead of a separate size.
        /// This keeps platform-style collision authored as part of the visual object.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool UseVisualBounds { get; set; }

        /// <summary>When true, collision is rebuilt as a convex hull of the rendered mesh.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool UseVisualHull { get; set; }

        /// <summary>Full extent, as Bepu's Box takes it. Explicit colliders require this.</summary>
        public float[]? Size { get; set; }

        /// <summary>Local offset. Omitted visual-bounds colliders use the visual bounds center.</summary>
        public float[]? Offset { get; set; }
    }

    /// <summary>Scene-node behavior data, like a tiny Godot-style script attachment.</summary>
    public sealed class ManaLevelScript
    {
        public string? Id { get; set; }
        public string Type { get; set; } = string.Empty;

        /// <summary>The name a person gave this component, when they did; see <c>ManaComponent.Label</c>.</summary>
        public string? Name { get; set; }

        public Dictionary<string, JsonElement> Properties { get; set; } = new();
    }

    /// <summary>Construction settings for a streamed cube-sphere planet.</summary>
    public sealed class ManaLevelPlanet
    {
        public int PatchesPerFaceEdge { get; set; } = 6;

        public float Radius { get; set; } = 40.0f;

        public int Resolution { get; set; } = 24;

        public float HeightExaggeration { get; set; } = 1.0f;

        public int OceanResolution { get; set; } = 97;

        public bool AutoLodEnabled { get; set; }

        public bool NearOceanEnabled { get; set; } = true;
    }

    /// <summary>Construction settings for a ripple-capable water surface.</summary>
    public sealed class ManaLevelWater
    {
        public float[] Size { get; set; } = new[] { 16.0f, 16.0f };

        public int Resolution { get; set; } = 64;
    }

    /// <summary>
    /// A grid map: the palette of mesh assets it paints with, and its cells as one base64 blob of 10-byte
    /// records (three int16 cell coordinates, a uint16 palette index, a byte of quarter turns and a layer byte)
    /// -- the same reasoning as <see cref="ManaLevelVoxels"/>, since a painted dungeon runs to thousands of cells.
    /// </summary>
    public sealed class ManaLevelGridMap
    {
        public float[] CellSize { get; set; } = { 1.0f, 1.0f, 1.0f };

        public List<string> Palette { get; set; } = new();

        /// <summary>Each palette item's settings, in palette order. Absent when every one is the default.</summary>
        public List<ManaLevelGridMapTile>? Tiles { get; set; }

        /// <summary>The layers the cells' layer bytes index. Absent on a map with just the one default layer.</summary>
        public List<ManaLevelGridMapLayer>? Layers { get; set; }

        /// <summary>Auto-tile sets (roads and the like), by palette index. Absent when there are none.</summary>
        public List<ManaLevelGridMapAutoTile>? AutoTiles { get; set; }

        public bool Collision { get; set; } = true;

        public int Count { get; set; }

        public string Data { get; set; } = string.Empty;
    }

    /// <summary>A grid map auto-tile set; see GridMapAutoTileSet.</summary>
    public sealed class ManaLevelGridMapAutoTile
    {
        public string Name { get; set; } = string.Empty;

        public List<ManaLevelGridMapAutoTilePiece> Pieces { get; set; } = new();
    }

    public sealed class ManaLevelGridMapAutoTilePiece
    {
        public int Item { get; set; }

        /// <summary>The sides it joins on, unturned: "E+W", "none". E is +X, N is -Z.</summary>
        public string Sides { get; set; } = "none";
    }

    public sealed class ManaLevelGridMapLayer
    {
        public string Name { get; set; } = "Base";

        public bool Visible { get; set; } = true;
    }

    /// <summary>How one grid map palette item is laid in; see GridMapItemSettings.</summary>
    public sealed class ManaLevelGridMapTile
    {
        public int Width { get; set; } = 1;

        public int Depth { get; set; } = 1;

        /// <summary>Zero fits the model to its cells.</summary>
        public float Scale { get; set; }

        public int Turn { get; set; }

        public string Align { get; set; } = "Model";

        /// <summary>Collider flat below this height, in the model's units; see GridMapItemSettings.Smooth.</summary>
        public float Smooth { get; set; }

        /// <summary>The model's shift within its tile, in cells; see GridMapItemSettings.Offset. Absent when none.</summary>
        public float[]? Offset { get; set; }
    }

    /// <summary>
    /// A heightfield terrain (ManaTerrainNode): its grid, and its heights and paint as deflated base64 blobs --
    /// heights as float32s, paint as four weight bytes a sample -- so a level stays small and diffs quiet.
    /// </summary>
    public sealed class ManaLevelTerrain
    {
        /// <summary>Samples across x and z.</summary>
        public int[] Samples { get; set; } = { 129, 129 };

        /// <summary>Metres between samples.</summary>
        public float Spacing { get; set; } = 1.0f;

        public string Heights { get; set; } = string.Empty;

        public string Splat { get; set; } = string.Empty;

        /// <summary>The four paint layers' colours.</summary>
        public List<float[]>? Layers { get; set; }

        /// <summary>False draws each layer as its flat colour; absent (the default) draws the ground pictures.</summary>
        public bool? Textured { get; set; }
    }

    /// <summary>
    /// A voxel grid. The colours go in a palette and the voxels in one base64 blob of 8-byte records
    /// (three int16 grid coordinates plus a uint16 palette index), because a model imported from
    /// MagicaVox routinely runs to six figures and as JSON objects that is tens of megabytes of braces.
    /// </summary>
    public sealed class ManaLevelVoxels
    {
        public List<float[]> Palette { get; set; } = new();

        public int Count { get; set; }

        public string Data { get; set; } = string.Empty;
    }
}
