using System.Text.Json;

namespace Mana.Code.Automation
{
    /// <summary>
    /// One step of a <c>--command-file</c> script (see <see cref="ManaCommandRunner"/>). A single class
    /// covers every command kind rather than a discriminated hierarchy -- the set is small and flat, and
    /// each field is simply left null/default for commands that don't use it.
    /// </summary>
    public sealed class ManaCommand
    {
        /// <summary>
        /// The command; AGENTS.md ("Testing levels with scripts") says what each does. Levels and assets: open_level,
        /// open_prefab, open_asset, open_panel, open_tools, select_node, review_changes. View: move_camera, sky,
        /// wind, emission, screenshot. Play: play, stop_play, teleport_player, log_player, bow (hold / hold_up / release the bow's fire key). UI: import_filter (the Import panel's filter text). Checks: dirty_report, profile_reset,
        /// profile_dump. Pictures: gizmos. Editing: drop_to_floor, grid_autotile, grid_generate. Flow: wait, quit.
        /// </summary>
        public string Type { get; set; } = "";

        /// <summary>open_level: level path, relative to the working directory.</summary>
        public string? Path { get; set; }

        /// <summary>select_node: the name of the scene node to select, which is what brings up the transform gizmo.</summary>
        public string? Name { get; set; }

        /// <summary>wait: number of rendered frames to hold before the next command. move_camera, sky: glide there over this many frames.</summary>
        public int Frames { get; set; }

        /// <summary>wait, profile_report: this many seconds, whatever the frame rate.</summary>
        public double Seconds { get; set; }

        /// <summary>wait: until the script has run this many seconds, so a run's steps keep their times.</summary>
        public double? Until { get; set; }

        /// <summary>talk: one face pose per recorded frame.</summary>
        public Mana.Code.Components.ManaFacePose[]? Poses { get; set; }

        /// <summary>move: per part name ("" the actor itself), one [dx, dy, dz, pitch, yaw, roll] per recorded frame --
        /// metres and degrees added to where the part stood when the move began. camera_track: "camera", one
        /// [x, y, z, target x, target y, target z, fov] per recorded frame.</summary>
        public Dictionary<string, float[][]>? Motion { get; set; }

        /// <summary>light: its colour, [r, g, b] (linear, 0..1).</summary>
        public float[]? Color { get; set; }

        /// <summary>light: casts point shadows.</summary>
        public bool? Shadows { get; set; }

        /// <summary>attach: the story node to hold the prop, and the part of it (by name) the prop rides on.</summary>
        public string? Parent { get; set; }

        public string? Part { get; set; }

        /// <summary>attach: keep the prop level (turning only with the holder's heading), as a hand keeps a glass.</summary>
        public bool? Upright { get; set; }

        /// <summary>show / hide: a pixelfx effect id played where the node is (explosions/smoke-bomb for a poof).</summary>
        public string? Effect { get; set; }

        /// <summary>gpu_particles: desired live count on the named GPU emitter.</summary>
        public int Count { get; set; }

        /// <summary>move_camera: world-space camera position.</summary>
        public float[]? Position { get; set; }

        /// <summary>transform_node, attach: optional local Euler rotation in radians.</summary>
        public float[]? Rotation { get; set; }

        /// <summary>move_camera: optional world-space point to face; omit to leave rotation untouched.</summary>
        public float[]? Target { get; set; }

        /// <summary>grid_autotile: the auto-tile preset to add to the map named by <see cref="Name"/> ("Road").</summary>
        public string? Preset { get; set; }

        /// <summary>grid_autotile: [x, z] cells to drag the set through, in order, on floor 0.</summary>
        public int[][]? Cells { get; set; }

        /// <summary>grid_generate: the seed, and [width, depth] of the area from cell (0, 0).</summary>
        public int Seed { get; set; } = 1;

        public int[]? Size { get; set; }

        /// <summary>grid_generate: big rooms' cells a side, when set; they are otherwise the preset's.</summary>
        public int BigSize { get; set; }

        /// <summary>move_camera, sky with frames: run the glide alongside the commands after it instead of holding them. profile_report: record while the script goes on.</summary>
        public bool Background { get; set; }

        /// <summary>screenshot: the scene alone across the whole window, without the editor's panels or the HUD.</summary>
        public bool Clean { get; set; }

        // record: Path is a new folder of frames (omit it while recording to change clean/visible), Frames the frame
        // rate (30), Clean drops the panels, Visible false holds capture (a level loading) without ending the take.

        /// <summary>record: film each frame only once nothing is still loading in the background (a planet's ground, lines and pictures).</summary>
        public bool Settle { get; set; }

        /// <summary>gizmos: whether editor helpers (axes, selection, markers) show -- off for a picture.</summary>
        public bool? Visible { get; set; }

        /// <summary>sky: exact simulated local date/time, in ISO 8601 form.</summary>
        public DateTimeOffset? SkyDateTime { get; set; }

        /// <summary>sky: where in the day to hold a day-night cycle, 0..1 (0 sunrise, 0.25 noon, 0.5 sunset).</summary>
        public float? TimeOfDay { get; set; }

        /// <summary>move_camera: the vertical field of view in degrees, to match another renderer's camera.</summary>
        public float? Fov { get; set; }

        /// <summary>ambient_occlusion: its strength (0 off, 1 the default).</summary>
        public float? Value { get; set; }

        /// <summary>ambient_occlusion: how far it reaches, in metres.</summary>
        public float? Radius { get; set; }

        // Story commands (place, animate, walk, face, remove, title -- StoryCommands in ManaEditor).

        /// <summary>animate, walk: the animation clip to play ("idle", "walk", "sit", "emote-yes"...).</summary>
        public string? Clip { get; set; }

        /// <summary>place: which way it faces, in degrees turned from facing +Z (toward the default camera) round +Y.</summary>
        public float? Yaw { get; set; }

        /// <summary>place: uniform scale. title: the picture's height as a share of the screen's.</summary>
        public float? Scale { get; set; }

        /// <summary>animate: false plays a clip once and holds its last pose; loops by default.</summary>
        public bool? Loop { get; set; }

        /// <summary>animate, walk: animation playback speed (1 as authored).</summary>
        public float? Speed { get; set; }

        /// <summary>view: x, y, width and height as shares of the window, from its top left.</summary>
        public float[]? Rect { get; set; }
    }

    public static class ManaCommandFile
    {
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        public static List<ManaCommand> Load(string path)
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<ManaCommand>>(json, SerializerOptions)
                ?? throw new InvalidDataException($"Command file '{path}' did not contain a JSON array.");
        }
    }
}
