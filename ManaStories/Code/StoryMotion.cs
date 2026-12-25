using System.Diagnostics;
using System.Text.Json.Nodes;
using ManaCore.Audio;
using static ManaStories.StoryJson;

namespace ManaStories
{
    /// <summary>
    /// A shot's actions turned into what the engine plays: each actor's poses, moves, idle life and walk swing folded
    /// into one move, and its lines and blinks into one face track. Poses blend into a base and everything else adds on
    /// top, holding its last value, so none of them fights another for a part.
    /// </summary>
    public static class StoryMotion
    {
        private sealed class Timeline
        {
            public JsonNode? Start;
            public readonly List<JsonObject> Poses = new();
            public readonly List<JsonObject> Moves = new();
            public readonly List<JsonObject> Walks = new();
            public readonly List<JsonObject> Talks = new();
        }

        /// <summary>Mono loudness at film cadence, gated against room tone and scaled to a loud syllable: one mouth
        /// opening (0..1) a frame for <paramref name="frames"/> frames of the recording.</summary>
        public static double[] MouthOpenings(string path, int fps, int frames, string? ffmpeg = null)
        {
            var samples = ReadMono16k(path, (double)frames / fps, ffmpeg);
            var levels = new double[frames];
            for (var i = 0; i < frames; i++)
            {
                var from = Math.Min(samples.Length, RoundInt(i * 16000.0 / fps));
                var to = Math.Min(samples.Length, RoundInt((i + 1) * 16000.0 / fps));
                double sum = 0;
                for (var s = from; s < to; s++)
                {
                    sum += samples[s] * samples[s];
                }
                levels[i] = Math.Sqrt(sum / Math.Max(1, to - from));
            }
            var sorted = levels.Order().ToArray();
            var peak = Math.Max(1, Math.Max(levels.Max() * 0.25, sorted[(int)(0.95 * (frames - 1))]));
            for (var i = 0; i < frames; i++)
            {
                levels[i] = Math.Min(1, Math.Pow(Math.Max(0, (levels[i] / peak - 0.055) / 0.945), 0.65));
            }
            var openings = new double[frames];
            for (var i = 0; i < frames; i++)
            {
                var before = 0.0;
                var after = 0.0;
                if (i > 0)
                {
                    before = levels[i - 1];
                }
                if (i + 1 < frames)
                {
                    after = levels[i + 1];
                }
                openings[i] = Round((before + 4 * levels[i] + after) / 6, 3);
            }
            return openings;
        }

        /// <summary>A recording as 16 kHz mono on the int16 scale, cut at <paramref name="seconds"/>: WAV read here,
        /// anything else decoded by ffmpeg.</summary>
        private static double[] ReadMono16k(string path, double seconds, string? ffmpeg)
        {
            ManaAudioClip clip;
            try
            {
                clip = ManaAudioClip.FromWav(File.ReadAllBytes(path));
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
                return DecodeWithFfmpeg(path, seconds, ffmpeg ?? "ffmpeg");
            }
            var source = clip.Samples.Span;
            var channels = clip.Channels;
            var count = source.Length / channels;
            var mono = new double[count];
            for (var i = 0; i < count; i++)
            {
                double sum = 0;
                for (var c = 0; c < channels; c++)
                {
                    sum += source[i * channels + c];
                }
                mono[i] = sum / channels;
            }
            var wanted = Math.Min((int)Math.Ceiling(seconds * 16000), (int)((long)count * 16000 / clip.SampleRate));
            var output = new double[Math.Max(0, wanted)];
            var step = (double)clip.SampleRate / 16000;
            for (var i = 0; i < output.Length; i++)
            {
                var at = i * step;
                var index = (int)at;
                var fraction = at - index;
                var a = mono[Math.Min(index, count - 1)];
                var b = mono[Math.Min(index + 1, count - 1)];
                output[i] = a + (b - a) * fraction;
            }
            return output;
        }

        private static double[] DecodeWithFfmpeg(string path, double seconds, string ffmpeg)
        {
            var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-v", "error", "-i", path, "-t", F(seconds), "-ac", "1", "-ar", "16000", "-f", "s16le", "-" })
            {
                start.ArgumentList.Add(arg);
            }
            using var process = Process.Start(start) ?? throw new IOException($"Could not start {ffmpeg} to read {path}.");
            using var memory = new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(memory);
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new IOException($"ffmpeg could not read {path}: {process.StandardError.ReadToEnd().Trim()}");
            }
            var bytes = memory.ToArray();
            var output = new double[bytes.Length / 2];
            for (var i = 0; i < output.Length; i++)
            {
                output[i] = BitConverter.ToInt16(bytes, i * 2);
            }
            return output;
        }

        public static JsonObject PlaceCommand(JsonObject item)
        {
            if (item.Has("light"))
            {
                var (color, intensity, range, shadows) = LightSettings(item.Get("light"));
                var light = new JsonObject
                {
                    ["type"] = "light",
                    ["name"] = item.Get("name")?.DeepClone(),
                    ["position"] = item.Get("position")?.DeepClone(),
                    ["color"] = StoryJson.Array(color.Take(3)),
                    ["value"] = intensity,
                    ["radius"] = range,
                };
                if (shadows)
                {
                    light["shadows"] = true;
                }
                return light;
            }
            var command = new JsonObject
            {
                ["type"] = "place",
                ["name"] = item.Get("name")?.DeepClone(),
                ["path"] = item.Get("asset")?.DeepClone(),
                ["position"] = item.Get("position")?.DeepClone(),
            };
            if (item.Has("yaw"))
            {
                command["yaw"] = item.Get("yaw")?.DeepClone();
            }
            if (item.Has("scale"))
            {
                command["scale"] = item.Get("scale")?.DeepClone();
            }
            return command;
        }

        /// <summary>A light's colour, intensity and range: a preset name, or a dict that may name one ("preset") and change it.</summary>
        public static (double[] Color, double Intensity, double Range, bool Shadows) LightSettings(JsonNode? light)
        {
            if (Str(light) is { } preset)
            {
                var (c, i, r) = StoryChecker.Lights[preset];
                return (c, i, r, false);
            }
            if (!StoryChecker.Lights.TryGetValue(Str(light.Get("preset")) ?? "lamp", out var basis))
            {
                basis = StoryChecker.Lights["lamp"];
            }
            var color = basis.Color;
            if (light.Get("color") is JsonArray own)
            {
                color = Point(own);
            }
            var intensity = Num(light.Get("intensity"), basis.Intensity);
            var range = Num(light.Get("range"), basis.Range);
            return (color, intensity, range, Truthy(light.Get("shadows")));
        }

        public static JsonObject AttachCommand(JsonNode attach, JsonNode? name)
        {
            var command = new JsonObject
            {
                ["type"] = "attach",
                ["name"] = name?.DeepClone(),
                ["parent"] = attach.Get("to")?.DeepClone(),
            };
            if (Truthy(attach.Get("part")))
            {
                command["part"] = attach.Get("part")?.DeepClone();
            }
            if (attach.Has("position"))
            {
                command["position"] = attach.Get("position")?.DeepClone();
            }
            if (attach.Has("rotation"))
            {
                command["rotation"] = StoryJson.Array(Point(attach.Get("rotation")).Select(v => v * Math.PI / 180));
            }
            if (Truthy(attach.Get("upright")))
            {
                command["upright"] = true;
            }
            return command;
        }

        public static JsonObject ActionCommand(JsonObject action, int fps, StoryWorkspace workspace, string? ffmpeg)
        {
            var kind = Str(action.Get("type"));
            if (kind == "place")
            {
                return PlaceCommand(action);
            }
            if (kind == "overlay")
            {
                // Made whole by StoryOverlays; the engine takes it as it is, less its time.
                var overlay = Clone(action);
                overlay.Remove("at");
                return overlay;
            }
            var command = new JsonObject { ["type"] = kind, ["name"] = action.Get("name")?.DeepClone() };
            if (kind == "talk" && action.Has("poses"))
            {
                command["poses"] = action.Get("poses")?.DeepClone();
            }
            else if (kind == "talk")
            {
                var start = Num(action.Get("at"));
                var frames = Math.Max(1, RoundInt((start + Num(action.Get("seconds"))) * fps) - RoundInt(start * fps));
                var keys = action.Get("keys") as JsonObject ?? new JsonObject();
                double[]? mouth = null;
                if (Truthy(action.Get("path")) && !keys.ContainsKey("open"))
                {
                    mouth = MouthOpenings(workspace.InRoot(action.Get("path")!.ToString()), fps, frames, ffmpeg);
                }
                var poses = new JsonArray();
                for (var i = 0; i < frames; i++)
                {
                    var pose = new JsonObject();
                    foreach (var (key, points) in keys)
                    {
                        pose[key] = SampleKeys((JsonArray)points!, (double)i / fps);
                    }
                    if (mouth != null)
                    {
                        pose["open"] = mouth[i];
                    }
                    poses.Add(pose);
                }
                command["poses"] = poses;
            }
            else if (kind == "move" && action.Has("motion"))
            {
                command["motion"] = action.Get("motion")?.DeepClone();
            }
            else if (kind == "move")
            {
                var frames = Math.Max(1, RoundInt(Num(action.Get("seconds")) * fps));
                var motion = new JsonObject();
                foreach (var (part, channels) in action.Get("parts") as JsonObject ?? [])
                {
                    var rows = new JsonArray();
                    for (var i = 0; i <= frames; i++)
                    {
                        var row = new JsonArray();
                        foreach (var channel in StoryChecker.MoveChannels)
                        {
                            if (channels.Get(channel) is JsonArray points)
                            {
                                row.Add(SampleKeys(points, (double)i / fps));
                            }
                            else
                            {
                                row.Add(0);
                            }
                        }
                        rows.Add(row);
                    }
                    motion[part] = rows;
                }
                command["motion"] = motion;
            }
            else if (kind == "walk")
            {
                command["position"] = action.Get("position")?.DeepClone();
                command["background"] = true;
                if (action.Has("seconds"))
                {
                    command["frames"] = Math.Max(1, RoundInt(Num(action.Get("seconds")) * fps));
                }
                if (Truthy(action.Get("clip")))
                {
                    command["clip"] = action.Get("clip")?.DeepClone();
                }
            }
            else if (kind == "face")
            {
                command["target"] = action.Get("target")?.DeepClone();
                command["frames"] = Math.Max(1, RoundInt(Num(action.Get("seconds"), 0.4) * fps));
                command["background"] = true;
            }
            else if (kind == "attach")
            {
                foreach (var (key, value) in AttachCommand(action, action.Get("name")))
                {
                    command[key] = value?.DeepClone();
                }
            }
            else if (kind is "show" or "hide")
            {
                if (Truthy(action.Get("effect")))
                {
                    command["effect"] = StoryChecker.EffectId(Str(action.Get("effect")));
                    command["scale"] = EffectScale * Num(action.Get("effectScale"), 1);
                    if (action.Has("effectOffset"))
                    {
                        command["position"] = action.Get("effectOffset")?.DeepClone();
                    }
                }
            }
            else if (kind == "animate")
            {
                command["clip"] = action.Get("clip")?.DeepClone();
                if (action.Has("loop"))
                {
                    command["loop"] = Truthy(action.Get("loop"));
                }
                if (action.Has("speed"))
                {
                    command["speed"] = action.Get("speed")?.DeepClone();
                }
            }
            return command;
        }

        // Effects are drawn 20 pixels to the metre, a few metres across; effectScale 1 is about a prop's size.
        private const double EffectScale = 0.1;

        /// <summary>The shot's actions with each actor's tracks folded in (see the class), then everything else.</summary>
        public static List<JsonObject> Compile(JsonObject shot, JsonObject story, int fps, StoryWorkspace workspace, string? ffmpeg)
        {
            var poses = workspace.PoseLibrary(story);
            var seconds = Num(shot.Get("seconds"));
            var frames = Math.Max(1, RoundInt(seconds * fps));
            var items = new Dictionary<string, JsonObject>();
            foreach (var item in Objects(shot.Get("set")))
            {
                items[Str(item.Get("name")) ?? ""] = item;
            }
            var idleOn = !IsFalse(shot.Get("idle") ?? story.Get("idle"));
            if (shot.Has("idle"))
            {
                idleOn = !IsFalse(shot.Get("idle"));
            }
            var timelines = new List<(string Name, Timeline Track)>();
            Timeline TimelineFor(string name)
            {
                foreach (var (known, track) in timelines)
                {
                    if (known == name)
                    {
                        return track;
                    }
                }
                var made = new Timeline();
                timelines.Add((name, made));
                return made;
            }
            bool HasTimeline(string name) => timelines.Any(t => t.Name == name);

            foreach (var item in Objects(shot.Get("set")))
            {
                var name = Str(item.Get("name")) ?? "";
                if (item.Has("pose"))
                {
                    TimelineFor(name).Start = item.Get("pose");
                }
                if (idleOn && !IsFalse(item.Get("idle")) && StoryLife.IsCharacter(workspace.PartNames(Str(item.Get("asset")))))
                {
                    TimelineFor(name);
                }
            }
            var others = new List<JsonObject>();
            foreach (var action in Objects(shot.Get("actions")))
            {
                var kind = Str(action.Get("type"));
                var name = Str(action.Get("name")) ?? "";
                if (kind is "pose")
                {
                    TimelineFor(name).Poses.Add(action);
                    continue;
                }
                if (kind is "move")
                {
                    TimelineFor(name).Moves.Add(action);
                    continue;
                }
                if (kind == "walk" && HasTimeline(name) && !IsFalse(action.Get("cycle")))
                {
                    TimelineFor(name).Walks.Add(action);
                }
                if (kind == "talk" && workspace.PartNames(Str(items.GetValueOrDefault(name)?.Get("asset"))) != null)
                {
                    TimelineFor(name).Talks.Add(action);
                    continue;
                }
                others.Add(action);
            }

            var folded = new List<JsonObject>();
            foreach (var (name, track) in timelines)
            {
                var item = items.GetValueOrDefault(name) ?? new JsonObject();
                var asset = Str(item.Get("asset"));
                var positions = workspace.PartPositions(asset) ?? new Dictionary<string, double[]>();
                var names = workspace.PartNames(asset);
                var alive = idleOn && !IsFalse(item.Get("idle")) && StoryLife.IsCharacter(names);
                bool Has(string part) => part == "" || names == null || names.Contains(part);
                JsonObject? fitted = null;
                if (asset != null && asset.StartsWith('@') && asset.Contains('/'))
                {
                    fitted = StoryLife.FittedPoses(workspace.PrefabRoot(asset));
                }
                JsonObject? start = null;
                if (Truthy(track.Start))
                {
                    start = StoryChecker.CombinedPose(poses, track.Start, fitted);
                }
                var steps = new List<(double At, double Blend, JsonObject? Pose)> { (0.0, 0.0, start) };
                steps.AddRange(track.Poses
                    .Select(a => (Num(a.Get("at")), Num(a.Get("seconds"), 0.3), StoryChecker.CombinedPose(poses, a.Get("pose"), fitted)))
                    .OrderBy(step => step.Item1));
                double[]? startPosition = null;
                if (item.Has("position"))
                {
                    startPosition = Point(item.Get("position"));
                }
                var spans = StoryLife.Walks(track.Walks, startPosition);
                var scale = Num(item.Get("scale"), 1);

                // Faces: every line and the idle blinks in one track; nods and tilts move to the head.
                List<(double Nod, double Tilt)>? head = null;
                if (names != null && names.Contains("Mouth") && (track.Talks.Count > 0 || alive))
                {
                    var openings = new List<double[]?>();
                    foreach (var talk in track.Talks)
                    {
                        var at = Num(talk.Get("at"));
                        var length = Math.Max(1, RoundInt((at + Num(talk.Get("seconds"))) * fps) - RoundInt(at * fps));
                        double[]? mouth = null;
                        if (Truthy(talk.Get("path")) && !(talk.Get("keys") as JsonObject ?? new JsonObject()).ContainsKey("open"))
                        {
                            mouth = MouthOpenings(workspace.InRoot(talk.Get("path")!.ToString()), fps, length, ffmpeg);
                        }
                        openings.Add(mouth);
                    }
                    List<double>? blinks = null;
                    if (alive && (names.Contains("Left Eye") || names.Contains("Right Eye")))
                    {
                        blinks = StoryLife.BlinkTimes(name, seconds);
                    }
                    var (face, headTrack) = StoryLife.FaceTrack(track.Talks, frames, fps, blinks, openings);
                    head = headTrack;
                    folded.Add(new JsonObject { ["type"] = "talk", ["name"] = name, ["at"] = 0, ["poses"] = new JsonArray(face.ToArray<JsonNode?>()) });
                }

                var parts = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (_, _, pose) in steps)
                {
                    if (pose == null)
                    {
                        continue;
                    }
                    foreach (var (part, _) in pose)
                    {
                        if (Has(part))
                        {
                            parts.Add(part);
                        }
                    }
                }
                foreach (var move in track.Moves)
                {
                    foreach (var (part, _) in move.Get("parts") as JsonObject ?? [])
                    {
                        parts.Add(part);
                    }
                }
                var noNames = new HashSet<string>();
                var extras = new List<Dictionary<string, double[]>>();
                for (var i = 0; i <= frames; i++)
                {
                    var t = (double)i / fps;
                    var extra = new Dictionary<string, double[]>();
                    if (alive)
                    {
                        foreach (var (part, values) in StoryLife.IdleOffsets(name, names!, t, Num(item.Get("idleStrength"), 1)))
                        {
                            extra[part] = values;
                        }
                    }
                    foreach (var (part, values) in StoryLife.WalkOffsets(names ?? noNames, positions, spans, t, scale))
                    {
                        extra[part] = Add(extra.GetValueOrDefault(part), values);
                    }
                    if (head != null && names != null && names.Contains("Head"))
                    {
                        var (nod, tilt) = head[Math.Min(i, head.Count - 1)];
                        if (nod != 0 || tilt != 0)
                        {
                            extra["Head"] = Add(extra.GetValueOrDefault("Head"), [0, 0, 0, nod, 0, tilt]);
                        }
                    }
                    parts.UnionWith(extra.Keys);
                    extras.Add(extra);
                }

                var motion = new JsonObject();
                foreach (var part in parts.Order(StringComparer.Ordinal))
                {
                    var rows = new JsonArray();
                    for (var i = 0; i <= frames; i++)
                    {
                        var t = (double)i / fps;
                        var row = new JsonArray();
                        for (var c = 0; c < StoryChecker.MoveChannels.Length; c++)
                        {
                            var channel = StoryChecker.MoveChannels[c];
                            var value = PoseValue(steps[0].Pose, part, channel);
                            foreach (var (at, blend, pose) in steps.Skip(1))
                            {
                                if (t < at)
                                {
                                    break;
                                }
                                var target = PoseValue(pose, part, channel);
                                var share = 1.0;
                                if (blend > 0 && t < at + blend)
                                {
                                    share = (t - at) / blend;
                                    share = share * share * (3 - 2 * share);
                                }
                                value += (target - value) * share;
                            }
                            foreach (var move in track.Moves)
                            {
                                var keys = move.Get("parts").Get(part).Get(channel) as JsonArray;
                                var begin = Num(move.Get("at"));
                                if (keys != null && keys.Count > 0 && t >= begin)
                                {
                                    value += SampleKeys(keys, t - begin);
                                }
                            }
                            if (extras[i].TryGetValue(part, out var offsets))
                            {
                                value += offsets[c];
                            }
                            row.Add(Round(value, 4));
                        }
                        rows.Add(row);
                    }
                    motion[part] = rows;
                }
                if (motion.Count > 0)
                {
                    // The engine runs the newest glide first, so the move goes in ahead of the face track and has the last word.
                    folded.Insert(0, new JsonObject { ["type"] = "move", ["name"] = name, ["at"] = 0, ["motion"] = motion });
                }
            }
            folded.AddRange(others);
            return folded;
        }

        private static double[] Add(double[]? a, double[] b)
        {
            a ??= new double[6];
            var sum = new double[6];
            for (var i = 0; i < 6; i++)
            {
                sum[i] = a[i] + b[i];
            }
            return sum;
        }

        private static double PoseValue(JsonObject? pose, string part, string channel)
        {
            if (pose == null)
            {
                return 0.0;
            }
            return Num(pose.Get(part).Get(channel), 0.0);
        }
    }
}
