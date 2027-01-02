using System.Text.Json.Nodes;
using static ManaStories.StoryJson;

namespace ManaStories
{
    /// <summary>Reads a story and finds everything wrong with it, as sentences a person (or a generator's retry) can act on.</summary>
    public static class StoryChecker
    {
        public static readonly string[] RetroLooks = ["Default", "VHS", "Console", "CRT"];
        public static readonly string[] Actions = ["walk", "animate", "face", "remove", "place", "talk", "move", "pose", "attach", "detach", "show", "hide"];
        public static readonly string[] MoveChannels = ["x", "y", "z", "pitch", "yaw", "roll"];
        public static readonly string[] FaceKeys = ["open", "round", "blink", "brow", "gaze", "nod", "tilt"];
        public const double MaxShotSeconds = 20.0;
        public const double MaxStorySeconds = 90.0;

        /// <summary>A shot marked <c>continuous</c> is the whole film in one unbroken take, so it may run as long as a story.</summary>
        private static double MaxSeconds(JsonNode shot)
        {
            if (Truthy(shot.Get("continuous")))
            {
                return MaxStorySeconds;
            }
            return MaxShotSeconds;
        }

        /// <summary>Effect names a show or hide may play; anything with a "/" is taken as a pixelfx id as it is.</summary>
        public static readonly Dictionary<string, string> Effects = new()
        {
            ["poof"] = "impacts/blunt-hit",
            ["sparkle"] = "impacts/hit-spark",
            ["pop"] = "impacts/crit-hit",
        };

        /// <summary>Stage lights by name: colour (linear), intensity and range in metres.</summary>
        public static readonly Dictionary<string, (double[] Color, double Intensity, double Range)> Lights = new()
        {
            ["lamp"] = ([1.0, 0.72, 0.42], 1.2, 4.0),
            ["candle"] = ([1.0, 0.55, 0.25], 0.7, 2.5),
            ["screen"] = ([0.55, 0.75, 1.0], 0.6, 1.6),
            ["moon"] = ([0.45, 0.55, 1.0], 0.5, 10.0),
            ["neon"] = ([1.0, 0.25, 0.7], 1.2, 4.0),
            ["fire"] = ([1.0, 0.45, 0.15], 1.6, 6.0),
        };

        public static JsonObject Load(string path)
        {
            var story = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                ?? throw new InvalidDataException($"{path} is not a JSON object.");
            return Normalize(story, Path.GetFileNameWithoutExtension(path));
        }

        public static JsonObject Normalize(JsonObject story, string fallbackTitle = "story")
        {
            story["title"] ??= fallbackTitle;
            story["size"] ??= new JsonArray(1080, 1920);
            story["fps"] ??= 30;
            story["transition"] ??= 0.4;
            foreach (var shot in Objects(story.Get("shots")))
            {
                // Parsed, not made, so it keeps Python's 3.0 (the camera sway is seeded from its text).
                shot["seconds"] ??= JsonNode.Parse("3.0");
                // Older stories kept the camera on the shot itself.
                if (shot.Get("camera") is JsonObject camera && camera.Count > 0)
                {
                    foreach (var key in new[] { "from", "to", "fov" })
                    {
                        if (camera.ContainsKey(key) && !shot.ContainsKey(key))
                        {
                            shot[key] = camera[key]?.DeepClone();
                        }
                    }
                }
            }
            return story;
        }

        /// <summary>A pose by name, or a list of names layered in order (later ones win per part and channel); null if
        /// unknown. <paramref name="fitted"/> holds poses worked out for one actor's rig, used ahead of the library's.</summary>
        public static JsonObject? CombinedPose(JsonObject poses, JsonNode? pose, JsonObject? fitted = null)
        {
            var names = new List<JsonNode?>();
            if (pose is JsonArray list)
            {
                names.AddRange(list);
            }
            else
            {
                names.Add(pose);
            }
            var merged = new JsonObject();
            foreach (var entry in names)
            {
                var name = Str(entry);
                JsonObject? source = null;
                if (name != null && fitted != null && fitted.Get(name) is JsonObject fit)
                {
                    source = fit;
                }
                else if (name != null && poses.Get(name) is JsonObject known)
                {
                    source = known;
                }
                if (source == null)
                {
                    return null;
                }
                foreach (var (part, channels) in source)
                {
                    if (merged.Get(part) is not JsonObject into)
                    {
                        into = new JsonObject();
                        merged[part] = into;
                    }
                    foreach (var (channel, value) in channels as JsonObject ?? [])
                    {
                        into[channel] = value?.DeepClone();
                    }
                }
            }
            return merged;
        }

        public static string? EffectId(string? name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }
            if (Effects.TryGetValue(name, out var id))
            {
                return id;
            }
            return name;
        }

        public static double ActionTime(JsonObject action)
        {
            var at = action.Get("at");
            if (IsNumber(at))
            {
                return Num(at);
            }
            return 0;
        }

        private static string Repr(JsonNode? node)
        {
            if (node == null)
            {
                return "None";
            }
            if (Str(node) is { } text)
            {
                return $"'{text}'";
            }
            return node.ToJsonString();
        }

        public static List<string> Validate(JsonObject story, StoryWorkspace workspace)
        {
            var problems = new List<string>();
            if (story.Get("shots") is not JsonArray shots || shots.Count == 0)
            {
                return ["The story needs a non-empty \"shots\" list."];
            }
            if (!RetroOk(story.Get("retro")))
            {
                problems.Add($"retro must be one of {string.Join(", ", RetroLooks)} or \"off\", not {Repr(story.Get("retro"))}.");
            }
            if (Truthy(story.Get("music")))
            {
                var music = story.Get("music");
                var path = Str(music.Get("path")) ?? Str(music);
                if (string.IsNullOrEmpty(path) || !File.Exists(workspace.MediaPath(path)))
                {
                    problems.Add($"music file {Repr(music.Get("path") ?? music)} does not exist.");
                }
            }

            var total = 0.0;
            var placed = new Dictionary<string, string>();   // names on stage -> asset, carried from shot to shot on one level
            string? level = null;
            var poses = workspace.PoseLibrary(story);
            for (var index = 0; index < shots.Count; index++)
            {
                if (shots[index] is not JsonObject shot)
                {
                    problems.Add($"shot {index + 1}: a shot must be an object.");
                    continue;
                }
                var where = $"shot {index + 1}";
                var shotLevel = Str(shot.Get("level"));
                if (string.IsNullOrEmpty(shotLevel) || !(File.Exists(workspace.InRoot(shotLevel)) || Directory.Exists(workspace.InRoot(shotLevel))))
                {
                    problems.Add($"{where}: level {Repr(shot.Get("level"))} does not exist.");
                }
                if (shotLevel != level || Truthy(shot.Get("clear")))
                {
                    placed = new Dictionary<string, string>();
                }
                level = shotLevel;
                var seconds = 3.0;
                if (!IsNumber(shot.Get("seconds")) || Num(shot.Get("seconds")) < 0.5 || Num(shot.Get("seconds")) > MaxSeconds(shot))
                {
                    problems.Add($"{where}: seconds must be between 0.5 and {MaxSeconds(shot):0.##}.");
                }
                else
                {
                    seconds = Num(shot.Get("seconds"));
                }
                total += seconds;
                foreach (var poseName in new[] { "from", "to" })
                {
                    var pose = shot.Get(poseName);
                    if (pose == null && poseName == "to")
                    {
                        continue;
                    }
                    if (pose is not JsonObject || !IsPoint(pose.Get("position")) || !IsPoint(pose.Get("target")))
                    {
                        problems.Add($"{where}: \"{poseName}\" needs a position and a target, each [x, y, z].");
                    }
                }
                if (!RetroOk(shot.Get("retro")))
                {
                    problems.Add($"{where}: retro must be one of {string.Join(", ", RetroLooks)} or \"off\".");
                }
                if (shot.Has("exposure") && !(IsNumber(shot.Get("exposure")) && Num(shot.Get("exposure")) >= 0.05 && Num(shot.Get("exposure")) <= 4))
                {
                    problems.Add($"{where}: exposure must be a number from 0.05 to 4.");
                }
                foreach (var item in Objects(shot.Get("set")))
                {
                    problems.AddRange(CheckPlace(item, where, placed, workspace));
                }
                foreach (var item in Objects(shot.Get("set")))
                {
                    if (item.Has("pose") && CombinedPose(poses, item.Get("pose")) == null)
                    {
                        problems.Add($"{where}: {Str(item.Get("name"))}: no pose {Repr(item.Get("pose"))} (poses: {string.Join(", ", poses.Select(p => p.Key).Order(StringComparer.Ordinal))}).");
                    }
                    if (item.Has("attach"))
                    {
                        problems.AddRange(CheckAttach(item.Get("attach"), Str(item.Get("name")), where, placed, workspace));
                    }
                }
                var talkingUntil = new Dictionary<string, double>();
                foreach (var action in Objects(shot.Get("actions")).OrderBy(ActionTime))
                {
                    var kind = Str(action.Get("type"));
                    var atNode = action.Get("at");
                    var at = Num(atNode);
                    if (kind == null || !Actions.Contains(kind))
                    {
                        problems.Add($"{where}: action type {Repr(action.Get("type"))} is not one of {string.Join(", ", Actions)}.");
                        continue;
                    }
                    if (atNode != null && (!IsNumber(atNode) || at < 0 || at > seconds))
                    {
                        problems.Add($"{where}: action at {Repr(atNode)}s is outside the shot's {StoryRandom.PythonFloat(seconds)}s.");
                    }
                    if (kind == "place")
                    {
                        problems.AddRange(CheckPlace(action, where, placed, workspace));
                        continue;
                    }
                    var name = Str(action.Get("name"));
                    if (name == null || !placed.ContainsKey(name))
                    {
                        problems.Add($"{where}: {kind} names {Repr(action.Get("name"))}, which is not on stage (place it in \"set\" first).");
                        continue;
                    }
                    if (kind == "talk")
                    {
                        var durationNode = action.Get("seconds");
                        var duration = Num(durationNode);
                        if (!IsNumber(durationNode) || duration <= 0 || duration > seconds || (atNode != null && !IsNumber(atNode)))
                        {
                            problems.Add($"{where}: talk needs positive seconds within the shot.");
                            continue;
                        }
                        if (at + duration > seconds + 1e-6 || at < talkingUntil.GetValueOrDefault(name) - 1e-6)
                        {
                            problems.Add($"{where}: {name}'s talk overlaps another line or extends past the shot.");
                        }
                        talkingUntil[name] = at + duration;
                        if (action.Has("path") && !File.Exists(workspace.InRoot(action.Get("path")?.ToString() ?? "")))
                        {
                            problems.Add($"{where}: missing voice file {Repr(action.Get("path"))}.");
                        }
                        if (!Truthy(action.Get("path")) && !Truthy(action.Get("keys")))
                        {
                            problems.Add($"{where}: talk needs a voice path or face keys.");
                        }
                        if (action.Has("keys") && action.Get("keys") is not JsonObject)
                        {
                            problems.Add($"{where}: talk keys must map channels to lists of points.");
                            continue;
                        }
                        foreach (var (channel, points) in action.Get("keys") as JsonObject ?? [])
                        {
                            var low = -1.0;
                            if (channel is "open" or "round" or "blink")
                            {
                                low = 0;
                            }
                            if (!FaceKeys.Contains(channel) || !KeysOk(points, duration, low, 1))
                            {
                                problems.Add($"{where}: invalid talk keys for '{channel}'.");
                            }
                        }
                    }
                    if (kind == "move")
                    {
                        var duration = Num(action.Get("seconds"));
                        if (duration <= 0 || at + duration > seconds + 1e-6)
                        {
                            problems.Add($"{where}: move needs positive seconds within the shot.");
                        }
                        if (action.Get("parts") is not JsonObject parts || parts.Count == 0)
                        {
                            problems.Add($"{where}: move needs parts mapping part names (\"\" the actor) to channels.");
                            continue;
                        }
                        foreach (var (part, channels) in parts)
                        {
                            if (channels is not JsonObject channelMap)
                            {
                                problems.Add($"{where}: move part '{part}' must map channels to lists of points.");
                                continue;
                            }
                            foreach (var (channel, points) in channelMap)
                            {
                                if (!MoveChannels.Contains(channel) || !KeysOk(points, duration + 1e-6, double.NegativeInfinity, double.PositiveInfinity))
                                {
                                    problems.Add($"{where}: invalid move keys for '{part}' '{channel}' "
                                        + $"(channels are {string.Join(", ", MoveChannels)}; [seconds, value] in time order).");
                                }
                            }
                        }
                    }
                    if (kind == "pose")
                    {
                        if (CombinedPose(poses, action.Get("pose")) == null)
                        {
                            problems.Add($"{where}: {name}: no pose {Repr(action.Get("pose"))} (poses: {string.Join(", ", poses.Select(p => p.Key).Order(StringComparer.Ordinal))}).");
                        }
                        var blendNode = action.Get("seconds");
                        var blend = 0.3;
                        if (blendNode != null)
                        {
                            blend = Num(blendNode, -1);
                        }
                        if ((blendNode != null && !IsNumber(blendNode)) || blend < 0 || at + blend > seconds + 1e-6)
                        {
                            problems.Add($"{where}: pose {name} blends for {Repr(blendNode ?? 0.3)}s, past the shot's end.");
                        }
                    }
                    if (kind == "attach")
                    {
                        problems.AddRange(CheckAttach(action, name, where, placed, workspace));
                    }
                    var effect = Str(action.Get("effect"));
                    if (kind is "show" or "hide" && !string.IsNullOrEmpty(effect) && !Effects.ContainsKey(effect) && !effect.Contains('/'))
                    {
                        problems.Add($"{where}: {kind} {name}: effect '{effect}' is not one of {string.Join(", ", Effects.Keys)} "
                            + "or a pixelfx id like explosions/smoke-bomb.");
                    }
                    if (kind == "walk" && !IsPoint(action.Get("position")))
                    {
                        problems.Add($"{where}: walk {name} needs a position [x, y, z].");
                    }
                    if (kind == "face" && !IsPoint(action.Get("target")))
                    {
                        problems.Add($"{where}: face {name} needs a target [x, y, z].");
                    }
                    if (kind == "animate" || (kind == "walk" && Truthy(action.Get("clip"))))
                    {
                        var clip = Str(action.Get("clip"));
                        var clips = workspace.ModelClips(placed[name]);
                        if (kind == "animate" && string.IsNullOrEmpty(clip))
                        {
                            problems.Add($"{where}: animate {name} needs a clip.");
                        }
                        else if (clips.Count > 0 && (clip == null || !clips.Contains(clip)))
                        {
                            problems.Add($"{where}: {name} has no clip {Repr(action.Get("clip"))}; it has {string.Join(", ", clips)}.");
                        }
                        else if (clips.Count == 0)
                        {
                            problems.Add($"{where}: {name} ({placed[name]}) has no animations to play.");
                        }
                    }
                    if (kind == "remove")
                    {
                        placed.Remove(name);
                    }
                }
                var title = shot.Get("title");
                if (title != null && !(Str(title) != null || (title is JsonObject && Truthy(title.Get("text")))))
                {
                    problems.Add($"{where}: title must be a string or {{\"text\": ...}}.");
                }
                problems.AddRange(CheckExtras(story, shot, where, seconds, workspace));
            }
            if (total > MaxStorySeconds)
            {
                problems.Add($"The story runs {total:0.###}s; keep it under {MaxStorySeconds:0.##}s.");
            }
            return problems;
        }

        private static bool RetroOk(JsonNode? retro)
        {
            if (retro == null)
            {
                return true;
            }
            var text = Str(retro);
            return text != null && (text == "off" || RetroLooks.Contains(text));
        }

        private static bool KeysOk(JsonNode? points, double duration, double low, double high)
        {
            if (points is not JsonArray list || list.Count == 0)
            {
                return false;
            }
            double? previous = null;
            foreach (var pair in list)
            {
                if (!IsPoint(pair, 2))
                {
                    return false;
                }
                var time = Num(pair![0]);
                var value = Num(pair[1]);
                if (time < 0 || time > duration || value < low || value > high)
                {
                    return false;
                }
                if (previous != null && previous >= time)
                {
                    return false;
                }
                previous = time;
            }
            return true;
        }

        /// <summary>The shot's sounds, cards, camera zooms and shakes.</summary>
        private static List<string> CheckExtras(JsonObject story, JsonObject shot, string where, double seconds, StoryWorkspace workspace)
        {
            var problems = new List<string>();
            var library = workspace.SoundLibrary(story);
            foreach (var sound in Objects(shot.Get("sounds")))
            {
                if (sound.Has("sound") && !library.ContainsKey(Str(sound.Get("sound")) ?? ""))
                {
                    problems.Add($"{where}: no sound named {Repr(sound.Get("sound"))} (the library has {string.Join(", ", library.Keys.Order(StringComparer.Ordinal))}).");
                }
                else if (!sound.Has("sound") && !File.Exists(workspace.MediaPath(sound.Get("path")?.ToString() ?? "")))
                {
                    problems.Add($"{where}: sound {Repr(sound.Get("path"))} does not exist.");
                }
            }
            foreach (var sound in StoryAudio.ShotSounds(story, shot, workspace))
            {
                if (!File.Exists(workspace.MediaPath(sound.Path)))
                {
                    problems.Add($"{where}: sound '{sound.Path}' is neither a library name nor a file.");
                }
            }
            foreach (var node in shot.Get("cards") as JsonArray ?? [])
            {
                var style = Str(node.Get("style")) ?? "banner";
                if (node is not JsonObject card || !StoryCards.Styles.Contains(style))
                {
                    problems.Add($"{where}: a card's style must be one of {string.Join(", ", StoryCards.Styles)}.");
                    continue;
                }
                var atNode = card.Get("at");
                var at = Num(atNode);
                if ((atNode != null && !IsNumber(atNode)) || at < 0 || at >= seconds)
                {
                    problems.Add($"{where}: a card at {Repr(atNode ?? 0)}s is outside the shot.");
                }
                if (!Truthy(card.Get("text")) && !Truthy(card.Get("title")))
                {
                    problems.Add($"{where}: a card needs text (or a title).");
                }
            }
            foreach (var key in new[] { "zoom", "shake" })
            {
                var events = shot.Get(key);
                if (events == null)
                {
                    continue;
                }
                if (events is not JsonArray list || list.Any(e => e is not JsonObject || Num(e.Get("at")) < 0 || Num(e.Get("at")) > seconds))
                {
                    problems.Add($"{where}: {key} must be a list of {{\"at\": seconds, ...}} within the shot.");
                }
            }
            foreach (var zoom in Objects(shot.Get("zoom")))
            {
                if (!zoom.Has("fov") && !zoom.Has("amount"))
                {
                    problems.Add($"{where}: a zoom needs a fov (degrees) or an amount (2 = twice as close).");
                }
            }
            var handheld = shot.Get("handheld") ?? story.Get("handheld");
            if (handheld != null && (!IsNumber(handheld) || Num(handheld) < 0 || Num(handheld) > 5))
            {
                problems.Add($"{where}: handheld must be a number from 0 (still) to 5.");
            }
            return problems;
        }

        private static List<string> CheckAttach(JsonNode? attach, string? name, string where, Dictionary<string, string> placed, StoryWorkspace workspace)
        {
            var problems = new List<string>();
            var to = Str(attach.Get("to"));
            if (attach is not JsonObject || to == null || !placed.ContainsKey(to) || to == name)
            {
                problems.Add($"{where}: attach {name} needs \"to\": something else on stage to hold it.");
                return problems;
            }
            var names = workspace.PartNames(placed[to]);
            var part = Str(attach.Get("part"));
            if (!string.IsNullOrEmpty(part) && names != null && !names.Contains(part))
            {
                problems.Add($"{where}: attach {name}: {to} has no part '{part}'.");
            }
            if (attach.Has("position") && !IsPoint(attach.Get("position")))
            {
                problems.Add($"{where}: attach {name}: position must be [x, y, z].");
            }
            if (attach.Has("rotation") && !IsPoint(attach.Get("rotation")))
            {
                problems.Add($"{where}: attach {name}: rotation must be [pitch, yaw, roll] in degrees.");
            }
            return problems;
        }

        private static List<string> CheckPlace(JsonObject item, string where, Dictionary<string, string> placed, StoryWorkspace workspace)
        {
            var problems = new List<string>();
            var name = Str(item.Get("name"));
            var asset = Str(item.Get("asset"));
            if (string.IsNullOrEmpty(name))
            {
                problems.Add($"{where}: everything placed needs a name.");
            }
            if (item.Has("light"))
            {
                var light = item.Get("light");
                var preset = Str(light);
                if ((preset != null && !Lights.ContainsKey(preset)) || (preset == null && light is not JsonObject))
                {
                    problems.Add($"{where}: {name}: light must be one of {string.Join(", ", Lights.Keys)} or a dict of color, intensity, range.");
                }
                else if (light is JsonObject settings && !Lights.ContainsKey(Str(settings.Get("preset")) ?? "lamp"))
                {
                    problems.Add($"{where}: {name}: no light preset {Repr(settings.Get("preset"))} ({string.Join(", ", Lights.Keys)}).");
                }
                if (!IsPoint(item.Get("position")))
                {
                    problems.Add($"{where}: {name}: position must be [x, y, z].");
                }
                if (!string.IsNullOrEmpty(name))
                {
                    placed[name] = "light";
                }
                return problems;
            }
            if (string.IsNullOrEmpty(asset) || !workspace.AssetExists(asset))
            {
                problems.Add($"{where}: {name}: asset {Repr(item.Get("asset"))} does not exist.");
            }
            if (!IsPoint(item.Get("position")))
            {
                problems.Add($"{where}: {name}: position must be [x, y, z].");
            }
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(asset))
            {
                placed[name] = asset;
            }
            return problems;
        }
    }
}
