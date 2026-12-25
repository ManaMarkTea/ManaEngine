using System.Text.Json.Nodes;
using static ManaStories.StoryJson;

namespace ManaStories
{
    /// <summary>A shot's in-world title, drawn to a picture the engine holds in front of the camera.</summary>
    public sealed record StoryTitle(string Path, JsonNode Position, double Scale);

    /// <summary>The ManaEditor command file a story is filmed from: each shot staged, posed, then recorded while its
    /// camera and actions play out.</summary>
    public static class StoryScript
    {
        public const string DefaultFont = "Assets/Fonts/Antonio/Antonio-Bold.ttf";
        // A night shot's defaults: the sky after dark and the set's own light turned well down, so placed lights carry it.
        private const double NightTimeOfDay = 22.5;
        private const double NightStageLight = 0.22;

        public static JsonObject RetroCommand(JsonNode? look, JsonNode? lines)
        {
            // The caller passes "Default" when the story says nothing; a null it was given means off.
            var name = Str(look);
            if (look == null || IsFalse(look) || name is "off" or "Off" or "none")
            {
                return new JsonObject { ["type"] = "retro", ["visible"] = false };
            }
            var command = new JsonObject { ["type"] = "retro", ["name"] = name ?? "Default" };
            if (Truthy(lines))
            {
                command["count"] = (int)Num(lines);
            }
            return command;
        }

        /// <summary>Draws each shot's title to a PNG for the engine's title card.</summary>
        public static Dictionary<int, StoryTitle> RenderTitles(JsonObject story, string folder, StoryWorkspace workspace)
        {
            var titles = new Dictionary<int, StoryTitle>();
            var shots = story.Get("shots") as JsonArray ?? [];
            for (var index = 0; index < shots.Count; index++)
            {
                var title = shots[index].Get("title");
                if (!Truthy(title))
                {
                    continue;
                }
                if (Str(title) is { } plain)
                {
                    title = new JsonObject { ["text"] = plain };
                }
                Directory.CreateDirectory(folder);
                var fontPath = Str(title.Get("font")) ?? Str(story.Get("titleFont")) ?? Str(story.Get("font")) ?? DefaultFont;
                using var font = new StoryFont(workspace.InEngine(fontPath), 200);
                var colour = Rgb(title.Get("color"), (255, 255, 255));
                var shadow = Rgb(title.Get("shadow"), (110, 30, 90));
                var lines = (Str(title.Get("text")) ?? "").Split('\n');
                var boxes = lines.Select(font.InkBox).ToList();
                var lineHeight = (int)boxes.Max(b => b.Bottom - b.Top) + 30;
                var width = (int)boxes.Max(b => b.Right - b.Left) + 60;
                var height = lineHeight * lines.Length + 40;
                var canvas = new StoryCanvas(width, height);
                for (var number = 0; number < lines.Length; number++)
                {
                    var box = boxes[number];
                    var x = Math.Floor((width - (box.Right - box.Left)) / 2) - box.Left;
                    var y = 20 + number * lineHeight - box.Top;
                    font.Draw(canvas, lines[number], x + 10, y + 10, (shadow.R, shadow.G, shadow.B, 255));
                    font.Draw(canvas, lines[number], x, y, (colour.R, colour.G, colour.B, 255));
                }
                var path = Path.Combine(folder, $"{index + 1:00}.png");
                canvas.Save(path);
                var position = title.Get("position")?.DeepClone() ?? new JsonArray(0.0, 0.45);
                titles[index] = new StoryTitle(Path.GetFullPath(path).Replace('\\', '/'), position, Num(title.Get("scale"), 0.08 * lines.Length));
            }
            return titles;
        }

        private static (byte R, byte G, byte B) Rgb(JsonNode? value, (byte, byte, byte) fallback)
        {
            if (value is JsonArray array && array.Count >= 3)
            {
                return ((byte)Num(array[0]), (byte)Num(array[1]), (byte)Num(array[2]));
            }
            return fallback;
        }

        // The window shows the scene alone between takes too (stop_record brings the panels back): a record with no
        // folder, held, captures nothing.
        private static JsonObject CleanHold() => new() { ["type"] = "record", ["clean"] = true, ["visible"] = false };

        public static JsonArray Build(JsonObject story, string framesDir, Dictionary<int, StoryTitle> titles, StoryWorkspace workspace, string? ffmpeg)
        {
            var fps = (int)Num(story.Get("fps"), 30);
            var commands = new JsonArray
            {
                new JsonObject { ["type"] = "gizmos", ["visible"] = false },
                new JsonObject { ["type"] = "floor", ["visible"] = false },
                CleanHold(),
            };
            var shots = Objects(story.Get("shots")).ToList();
            string? currentLevel = null;
            // A shot's sky (or night) holds until changed; another level should get its own, not the last one's.
            var skyChanged = false;
            var usesExposure = story.Has("exposure") || shots.Any(s => s.Has("exposure"));
            var usesStageLight = shots.Any(s => s.Has("stageLight") || Truthy(s.Get("night")));
            for (var index = 0; index < shots.Count; index++)
            {
                var shot = shots[index];
                var folder = Path.Combine(framesDir, $"{index + 1:00}");
                var level = Str(shot.Get("level"));
                if (level != currentLevel)
                {
                    if (skyChanged)
                    {
                        // Day is the engine's default; a level with a sky of its own sets it as it opens.
                        commands.Add(new JsonObject { ["type"] = "sky", ["name"] = "Day" });
                        skyChanged = false;
                    }
                    commands.Add(new JsonObject { ["type"] = "remove", ["name"] = "*" });
                    commands.Add(new JsonObject { ["type"] = "open_level", ["path"] = level });
                    commands.Add(new JsonObject { ["type"] = "wait", ["frames"] = (int)Num(story.Get("loadFrames"), 120) });
                    currentLevel = level;
                }
                else if (Truthy(shot.Get("clear")))
                {
                    commands.Add(new JsonObject { ["type"] = "remove", ["name"] = "*" });
                }
                JsonNode? retro = "Default";
                if (story.Has("retro"))
                {
                    retro = story.Get("retro");
                }
                if (shot.Has("retro"))
                {
                    retro = shot.Get("retro");
                }
                commands.Add(RetroCommand(retro, shot.Get("lines") ?? story.Get("lines")));
                foreach (var raw in shot.Get("commands") as JsonArray ?? [])
                {
                    commands.Add(raw?.DeepClone());
                }
                var set = Objects(shot.Get("set")).ToList();
                foreach (var item in set)
                {
                    commands.Add(StoryMotion.PlaceCommand(item));
                }
                foreach (var item in set.Where(i => i.Has("attach")))
                {
                    commands.Add(StoryMotion.AttachCommand(item.Get("attach")!, item.Get("name")));
                }
                foreach (var item in set.Where(i => Truthy(i.Get("hidden"))))
                {
                    commands.Add(new JsonObject { ["type"] = "hide", ["name"] = item.Get("name")?.DeepClone() });
                }

                // Exposure holds until changed, so once any shot dims, every shot says its own (0.92 is the engine's default).
                var night = Truthy(shot.Get("night"));
                if (usesExposure)
                {
                    commands.Add(new JsonObject { ["type"] = "lighting", ["name"] = "exposure", ["value"] = Num(shot.Get("exposure") ?? story.Get("exposure"), 0.92) });
                }
                if (usesStageLight)
                {
                    var fallback = 1.0;
                    if (night)
                    {
                        fallback = NightStageLight;
                    }
                    commands.Add(new JsonObject { ["type"] = "stage_light", ["value"] = Num(shot.Get("stageLight"), fallback) });
                }
                var sky = shot.Get("sky") as JsonObject;
                if (night && sky == null)
                {
                    sky = new JsonObject { ["name"] = "DayNightCycle", ["timeOfDay"] = NightTimeOfDay };
                }
                if (sky != null && sky.Count > 0)
                {
                    var start = new JsonObject { ["type"] = "sky", ["name"] = Str(sky.Get("name")) ?? "DayNightCycle" };
                    if (sky.Has("timeOfDay"))
                    {
                        start["timeOfDay"] = sky.Get("timeOfDay")?.DeepClone();
                    }
                    commands.Add(start);
                    skyChanged = true;
                }
                if (titles.TryGetValue(index, out var title))
                {
                    commands.Add(new JsonObject
                    {
                        ["type"] = "title", ["name"] = "Story Title", ["path"] = title.Path,
                        ["position"] = title.Position.DeepClone(), ["scale"] = title.Scale,
                    });
                }
                else
                {
                    commands.Add(new JsonObject { ["type"] = "title", ["name"] = "Story Title", ["visible"] = false });
                }

                var pose = new JsonObject
                {
                    ["type"] = "move_camera",
                    ["position"] = shot.Get("from").Get("position")?.DeepClone(),
                    ["target"] = shot.Get("from").Get("target")?.DeepClone(),
                };
                if (shot.Has("fov"))
                {
                    pose["fov"] = shot.Get("fov")?.DeepClone();
                }
                commands.Add(pose);
                commands.Add(new JsonObject { ["type"] = "wait", ["frames"] = 20 });

                // Recording held (visible false) for the clean full-window view to settle, then let go.
                var frames = Math.Max(1, RoundInt(Num(shot.Get("seconds")) * fps));
                // Absolute: the app filming may run from another folder than the story's root (a game repo's app
                // moves to its own).
                var takeFolder = Path.GetFullPath(folder).Replace('\\', '/');
                commands.Add(new JsonObject { ["type"] = "record", ["path"] = takeFolder, ["clean"] = true, ["frames"] = fps, ["visible"] = false });
                commands.Add(new JsonObject { ["type"] = "wait", ["frames"] = 4 });
                commands.Add(new JsonObject { ["type"] = "record", ["clean"] = true });
                if (sky != null && sky.Has("toTimeOfDay"))
                {
                    commands.Add(new JsonObject
                    {
                        ["type"] = "sky", ["name"] = Str(sky.Get("name")) ?? "DayNightCycle", ["timeOfDay"] = sky.Get("toTimeOfDay")?.DeepClone(),
                        ["frames"] = frames, ["background"] = true,
                    });
                }
                if (StoryLife.WantsCameraTrack(shot, story))
                {
                    commands.Add(new JsonObject { ["type"] = "camera_track", ["motion"] = new JsonObject { ["camera"] = StoryLife.CameraTrack(shot, story, fps) } });
                }
                else if (shot.Has("to"))
                {
                    var move = new JsonObject
                    {
                        ["type"] = "move_camera",
                        ["position"] = shot.Get("to").Get("position")?.DeepClone(),
                        ["target"] = shot.Get("to").Get("target")?.DeepClone(),
                        ["frames"] = frames,
                        ["background"] = true,
                    };
                    if (shot.Has("fov"))
                    {
                        move["fov"] = shot.Get("fov")?.DeepClone();
                    }
                    commands.Add(move);
                }

                // wait pauses on its own frame, then skips the requested number of additional frames.
                var elapsed = 0;
                var overlays = StoryOverlays.ForShot(story, shot, index, Path.Combine(framesDir, "overlays"), workspace);
                foreach (var action in StoryMotion.Compile(shot, story, fps, workspace, ffmpeg).Concat(overlays).OrderBy(StoryChecker.ActionTime))
                {
                    var at = Math.Min(frames, Math.Max(0, RoundInt(Num(action.Get("at")) * fps)));
                    if (at > elapsed)
                    {
                        commands.Add(new JsonObject { ["type"] = "wait", ["frames"] = at - elapsed - 1 });
                        elapsed = at;
                    }
                    commands.Add(StoryMotion.ActionCommand(action, fps, workspace, ffmpeg));
                }
                if (frames > elapsed)
                {
                    commands.Add(new JsonObject { ["type"] = "wait", ["frames"] = frames - elapsed - 1 });
                }
                commands.Add(new JsonObject { ["type"] = "stop_record" });
                commands.Add(new JsonObject { ["type"] = "overlay", ["name"] = "*", ["visible"] = false });
                commands.Add(CleanHold());
                commands.Add(new JsonObject { ["type"] = "wait", ["frames"] = 3 });
                if (usesStageLight)
                {
                    // Back to the set's own light before the next shot, which may open another level.
                    commands.Add(new JsonObject { ["type"] = "stage_light", ["value"] = 1.0 });
                }
            }
            commands.Add(new JsonObject { ["type"] = "quit" });
            return commands;
        }
    }
}
