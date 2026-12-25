using System.Text.Json.Nodes;
using static ManaStories.StoryJson;

namespace ManaStories
{
    /// <summary>
    /// What a story gets without asking: characters breathe, drift their gaze and blink, legs swing while they walk,
    /// and the camera can shake, punch in or sway handheld. The compiler folds all of it into per-frame tracks.
    /// </summary>
    public static class StoryLife
    {
        public static readonly string[] FaceChannels = ["open", "round", "blink", "brow", "gaze"];
        // ManaFaceRig turns the head by these for a nod or tilt of 1; a story folds them into the head's move instead.
        public static readonly double NodDegrees = 0.18 * 180.0 / Math.PI;
        public static readonly double TiltDegrees = 0.16 * 180.0 / Math.PI;
        public const double DefaultFov = 55.0;
        private const double Tau = Math.PI * 2;

        public static bool IsCharacter(IReadOnlySet<string>? names) => names != null && names.Contains("Head");

        /// <summary>Additive [x, y, z, pitch, yaw, roll] per part at time t: breath, a wandering gaze, a dog's tail sway.</summary>
        public static Dictionary<string, double[]> IdleOffsets(string name, IReadOnlySet<string> names, double t, double strength = 1.0)
        {
            var r = StoryRandom.For(name, "idle");
            var phases = new double[6];
            for (var i = 0; i < 6; i++)
            {
                phases[i] = r.Uniform(0, Tau);
            }
            // The draws come in the order life.py made them: breath's period first, then each wave's.
            var breathPeriod = r.Uniform(3.4, 4.2);
            var breath = Math.Sin(Tau * t / breathPeriod + phases[0]);
            var output = new Dictionary<string, double[]>();
            if (names.Contains("Head"))
            {
                var p1 = r.Uniform(7.5, 9.5);
                var p2 = r.Uniform(2.8, 3.6);
                var p3 = r.Uniform(5.5, 7.0);
                output["Head"] =
                [
                    0, 0, 0,
                    strength * (1.2 * breath),
                    strength * (3.0 * Math.Sin(Tau * t / p1 + phases[1]) + 1.2 * Math.Sin(Tau * t / p2 + phases[2])),
                    strength * 1.0 * Math.Sin(Tau * t / p3 + phases[3]),
                ];
            }
            // Arms ease out a touch on each breath in.
            var lift = strength * 1.6 * (breath + 1) / 2;
            if (names.Contains("Left Arm"))
            {
                output["Left Arm"] = [0, 0, 0, 0, 0, -lift];
            }
            if (names.Contains("Right Arm"))
            {
                output["Right Arm"] = [0, 0, 0, 0, 0, lift];
            }
            if (names.Contains("Tail"))
            {
                var period = r.Uniform(1.1, 1.5);
                output["Tail"] = [0, 0, 0, 0, 0, strength * 7.0 * Math.Sin(Tau * t / period + phases[4])];
            }
            return output;
        }

        public static List<double> BlinkTimes(string name, double seconds)
        {
            var r = StoryRandom.For(name, "blink");
            var times = new List<double>();
            var t = r.Uniform(0.6, 1.8);
            while (t < seconds)
            {
                times.Add(t);
                // Now and then a double blink.
                if (r.Random() < 0.15)
                {
                    times.Add(t + 0.22);
                }
                t += r.Uniform(2.2, 4.6);
            }
            return times;
        }

        public static double BlinkAt(List<double> times, double t)
        {
            foreach (var start in times)
            {
                var u = (t - start) / 0.14;
                if (u >= 0 && u <= 1)
                {
                    return 1 - Math.Abs(2 * u - 1);
                }
            }
            return 0.0;
        }

        /// <summary>An actor's walks in order, following on from where it stands: (start, end, distance).</summary>
        public static List<(double Start, double End, double Distance)> Walks(IEnumerable<JsonObject> walks, double[]? startPosition)
        {
            var spans = new List<(double, double, double)>();
            var at = startPosition;
            foreach (var action in walks.OrderBy(a => Num(a.Get("at"))))
            {
                var to = Point(action.Get("position"));
                var distance = 0.0;
                if (at != null && at.Length == to.Length)
                {
                    distance = Math.Sqrt(at.Zip(to, (a, b) => (a - b) * (a - b)).Sum());
                }
                double seconds;
                if (action.Has("seconds"))
                {
                    seconds = Num(action.Get("seconds"));
                }
                else
                {
                    seconds = Math.Max(1, RoundInt(distance / 1.4 * 30)) / 30.0;
                }
                var start = Num(action.Get("at"));
                spans.Add((start, start + seconds, distance));
                at = to;
            }
            return spans;
        }

        /// <summary>Poses worked out from a rig's own proportions: a dog's lie_down (belly on the floor, front legs out
        /// ahead, hind legs folded along its sides with the feet forward). Empty for anything else.</summary>
        public static JsonObject FittedPoses(JsonObject? root)
        {
            var empty = new JsonObject();
            if (root == null)
            {
                return empty;
            }
            var body = Objects(root.Get("children")).FirstOrDefault(c => Str(c.Get("name")) == "Body");
            if (body == null)
            {
                return empty;
            }
            var parts = new Dictionary<string, JsonObject>();
            foreach (var child in Objects(body.Get("children")))
            {
                if (Str(child.Get("kind")) == "Shape")
                {
                    parts[Str(child.Get("name")) ?? ""] = child;
                }
            }
            if (!parts.ContainsKey("Left Front leg"))
            {
                return empty;
            }
            var scale = 1.0;
            if (body.Get("scale") is JsonArray scaleArray && scaleArray.Count > 1)
            {
                scale = Num(scaleArray[1]);
            }

            static double Bottom(JsonObject node) => Point(node.Get("position"))[1] - Point(node.Get("size"))[1] / 2;

            var legs = new[] { "leg", "paw", "fringe" };
            var torso = parts.Where(p => !legs.Any(piece => p.Key.EndsWith(piece, StringComparison.Ordinal))).Select(p => Bottom(p.Value)).ToList();
            if (torso.Count == 0)
            {
                return empty;
            }
            var floor = Math.Max(0.0, torso.Min());
            // The whole body drops until its lowest fur meets the floor; legs then lie in Body's own units on that floor.
            var pose = new JsonObject { ["Body"] = new JsonObject { ["y"] = Round(-floor * scale, 4) } };
            foreach (var (side, sign) in new[] { ("Left", -1), ("Right", 1) })
            {
                foreach (var end in new[] { "Front", "Back" })
                {
                    if (!parts.TryGetValue($"{side} {end} leg", out var leg))
                    {
                        continue;
                    }
                    parts.TryGetValue($"{side} {end} paw", out var paw);
                    var position = Point(leg.Get("position"));
                    var size = Point(leg.Get("size"));
                    double y = position[1], z = position[2];
                    double width = size[0], length = size[1], depth = size[2];
                    var outward = 0.0;
                    if (end == "Back")
                    {
                        outward = sign * width * 0.35;
                    }
                    // Turned flat along the floor, pointing forward, its far end out past where it stood.
                    var lieZ = z + length * 0.35;
                    if (end == "Back")
                    {
                        lieZ = z + length * 0.15;
                    }
                    pose[Str(leg.Get("name"))!] = new JsonObject
                    {
                        ["x"] = Round(outward, 4),
                        ["y"] = Round(floor + depth / 2 + 0.003 - y, 4),
                        ["z"] = Round(lieZ - z, 4),
                        ["pitch"] = 90,
                    };
                    if (paw != null)
                    {
                        var pp = Point(paw.Get("position"));
                        var ps = Point(paw.Get("size"));
                        pose[Str(paw.Get("name"))!] = new JsonObject
                        {
                            ["x"] = Round(outward, 4),
                            ["y"] = Round(floor + ps[1] / 2 + 0.004 - pp[1], 4),
                            ["z"] = Round(lieZ + length / 2 + ps[2] * 0.25 - pp[2], 4),
                        };
                    }
                }
                if (parts.TryGetValue($"{side} Leg fringe", out var fringe))
                {
                    var fs = Point(fringe.Get("size"));
                    var fp = Point(fringe.Get("position"));
                    pose[Str(fringe.Get("name"))!] = new JsonObject
                    {
                        ["x"] = Round(sign * fs[0] * 0.3, 4),
                        ["y"] = Round(floor + fs[1] / 2 - fp[1], 4),
                    };
                }
            }
            if (parts.TryGetValue("Tail", out var tail))
            {
                // The tail drops to rest along the floor behind.
                var ts = Point(tail.Get("size"));
                var tp = Point(tail.Get("position"));
                pose["Tail"] = new JsonObject { ["y"] = Round(floor + ts[2] - tp[1] + 0.1, 4), ["pitch"] = -40 };
            }
            return new JsonObject { ["lie_down"] = pose };
        }

        /// <summary>Additive limb swing for whichever walk is under way at time t: a biped's legs and arms, or a dog's trot.</summary>
        public static Dictionary<string, double[]> WalkOffsets(IReadOnlySet<string> names, IReadOnlyDictionary<string, double[]> positions,
            List<(double Start, double End, double Distance)> spans, double t, double scale = 1.0)
        {
            var output = new Dictionary<string, double[]>();
            foreach (var (start, end, distance) in spans)
            {
                if (!(start <= t && t <= end) || end <= start)
                {
                    continue;
                }
                var ease = Math.Min(1.0, Math.Min((t - start) / 0.15, (end - t) / 0.15));
                var travelled = distance * (t - start) / (end - start);
                if (names.Contains("Left Leg") && names.Contains("Right Leg"))
                {
                    var leg = PositionY(positions, "Left Leg", 0.58) * scale;
                    var phase = Tau * travelled / Math.Max(0.3, 2.4 * leg);
                    var swing = 26 * ease * Math.Sin(phase);
                    output["Left Leg"] = [0, 0, 0, -swing, 0, 0];
                    output["Right Leg"] = [0, 0, 0, swing, 0, 0];
                    if (names.Contains("Left Arm"))
                    {
                        output["Left Arm"] = [0, 0, 0, 0.6 * swing, 0, 0];
                    }
                    if (names.Contains("Right Arm"))
                    {
                        output["Right Arm"] = [0, 0, 0, -0.6 * swing, 0, 0];
                    }
                    if (names.Contains("Head"))
                    {
                        output["Head"] = [0, 0, 0, 1.5 * ease * Math.Abs(Math.Sin(phase)), 0, 0];
                    }
                }
                else if (names.Contains("Left Front leg"))
                {
                    var leg = PositionY(positions, "Left Front leg", 0.32) * scale;
                    var phase = Tau * travelled / Math.Max(0.2, 2.6 * leg);
                    var s = Math.Sin(phase);
                    // Diagonal pairs trot together: each lifts and reaches forward on its half of the cycle.
                    foreach (var (side, front, sign) in new[] { ("Left", "Front", 1), ("Right", "Back", 1), ("Right", "Front", -1), ("Left", "Back", -1) })
                    {
                        var lift = 0.2 * leg * ease * Math.Max(0.0, sign * s);
                        var reach = 0.12 * leg * ease * sign * Math.Cos(phase);
                        foreach (var piece in new[] { "leg", "paw" })
                        {
                            var part = $"{side} {front} {piece}";
                            if (names.Contains(part))
                            {
                                output[part] = [0, lift, reach, 0, 0, 0];
                            }
                        }
                    }
                    if (names.Contains("Head"))
                    {
                        output["Head"] = [0, 0, 0, 3 * ease * Math.Sin(2 * phase), 0, 0];
                    }
                    if (names.Contains("Tail"))
                    {
                        output["Tail"] = [0, 0, 0, 0, 0, 16 * ease * Math.Sin(2 * phase)];
                    }
                }
            }
            return output;
        }

        /// <summary>str() of a JSON number as Python read it: an integer token prints bare, anything else as a float.</summary>
        public static string PythonText(JsonNode? node)
        {
            var raw = node?.ToJsonString() ?? "None";
            if (IsNumber(node) && !raw.Contains('.') && !raw.Contains('e') && !raw.Contains('E'))
            {
                return raw;
            }
            if (IsNumber(node))
            {
                return StoryRandom.PythonFloat(Num(node));
            }
            return raw;
        }

        private static double PositionY(IReadOnlyDictionary<string, double[]> positions, string part, double fallback)
        {
            if (positions.TryGetValue(part, out var position) && position.Length > 1)
            {
                return position[1];
            }
            return fallback;
        }

        /// <summary>One face pose a frame for the whole shot -- every line's keys and mouth plus idle blinks -- and the nod
        /// and tilt taken out as head (pitch, roll) degrees a frame, for the head's move.</summary>
        public static (List<JsonObject> Poses, List<(double Nod, double Tilt)> Head) FaceTrack(
            IReadOnlyList<JsonObject> talks, int frames, int fps, List<double>? blinks, IReadOnlyList<double[]?> openings)
        {
            var poses = new List<JsonObject>(frames);
            var head = new List<(double, double)>(frames);
            for (var i = 0; i < frames; i++)
            {
                var t = (double)i / fps;
                var pose = FaceChannels.ToDictionary(c => c, _ => 0.0);
                double nod = 0, tilt = 0;
                for (var n = 0; n < talks.Count; n++)
                {
                    var talk = talks[n];
                    var mouth = openings[n];
                    var at = Num(talk.Get("at"));
                    var start = RoundInt(at * fps);
                    var length = Math.Max(1, RoundInt((at + Num(talk.Get("seconds"))) * fps) - start);
                    var local = i - start;
                    if (local < 0 || local >= length)
                    {
                        continue;
                    }
                    var keys = talk.Get("keys") as JsonObject;
                    foreach (var channel in FaceChannels)
                    {
                        if (keys.Get(channel) is JsonArray points)
                        {
                            pose[channel] = SampleKeys(points, (double)local / fps);
                        }
                    }
                    if (keys.Get("nod") is JsonArray nods)
                    {
                        nod = SampleKeys(nods, (double)local / fps);
                    }
                    if (keys.Get("tilt") is JsonArray tilts)
                    {
                        tilt = SampleKeys(tilts, (double)local / fps);
                    }
                    if (mouth != null && !keys.Has("open") && local < mouth.Length)
                    {
                        pose["open"] = mouth[local];
                    }
                }
                if (blinks != null)
                {
                    pose["blink"] = Math.Max(pose["blink"], BlinkAt(blinks, t));
                }
                var frame = new JsonObject();
                foreach (var channel in FaceChannels)
                {
                    if (Math.Abs(pose[channel]) > 1e-4)
                    {
                        frame[channel] = Round(pose[channel], 3);
                    }
                }
                poses.Add(frame);
                head.Add((NodDegrees * Math.Clamp(nod, -1, 1), TiltDegrees * Math.Clamp(tilt, -1, 1)));
            }
            return (poses, head);
        }

        public static bool WantsCameraTrack(JsonObject shot, JsonObject story)
        {
            return Truthy(shot.Get("shake")) || Truthy(shot.Get("zoom")) || Truthy(shot.Get("handheld") ?? story.Get("handheld"));
        }

        /// <summary>[x, y, z, tx, ty, tz, fov] a frame (frames + 1 rows): the from-to glide eased as move_camera eases it,
        /// with zooms (fov changes), shakes that die away, and a slow handheld sway on top.</summary>
        public static JsonArray CameraTrack(JsonObject shot, JsonObject story, int fps)
        {
            var seconds = Num(shot.Get("seconds"));
            var frames = Math.Max(1, RoundInt(seconds * fps));
            var start = shot.Get("from")!;
            var end = shot.Get("to") ?? start;
            var baseFov = Num(shot.Get("fov"), DefaultFov);
            var handheld = Num(shot.Get("handheld") ?? story.Get("handheld"));
            var zooms = Objects(shot.Get("zoom")).OrderBy(z => Num(z.Get("at"))).ToList();
            var shakes = Objects(shot.Get("shake")).ToList();
            // life.py keyed this on the level and the seconds as Python printed them (3.0, 4.38).
            var r = StoryRandom.For(Str(shot.Get("level")) ?? "", PythonText(shot.Get("seconds")), "camera");
            var waves = new (double Frequency, double Phase)[6];
            for (var i = 0; i < 6; i++)
            {
                var frequency = r.Uniform(0.25, 0.6);
                waves[i] = (frequency, r.Uniform(0, Tau));
            }
            var jitter = new (double Fa, double Fb, double Pa, double Pb)[4];
            for (var i = 0; i < 4; i++)
            {
                var fa = r.Uniform(14, 22);
                var fb = r.Uniform(23, 31);
                var pa = r.Uniform(0, Tau);
                jitter[i] = (fa, fb, pa, r.Uniform(0, Tau));
            }
            var fromPosition = Point(start.Get("position"));
            var fromTarget = Point(start.Get("target"));
            var toPosition = Point(end.Get("position"));
            var toTarget = Point(end.Get("target"));
            var rows = new JsonArray();
            for (var i = 0; i <= frames; i++)
            {
                var t = (double)i / fps;
                var u = Smooth((double)i / frames);
                var position = new double[3];
                var target = new double[3];
                for (var axis = 0; axis < 3; axis++)
                {
                    position[axis] = fromPosition[axis] + (toPosition[axis] - fromPosition[axis]) * u;
                    target[axis] = fromTarget[axis] + (toTarget[axis] - fromTarget[axis]) * u;
                }
                var reach = Math.Sqrt(position.Zip(target, (a, b) => (a - b) * (a - b)).Sum());

                var fov = baseFov;
                foreach (var zoom in zooms)
                {
                    var at = Num(zoom.Get("at"));
                    if (t < at)
                    {
                        break;
                    }
                    var goal = baseFov / Math.Max(0.05, Num(zoom.Get("amount"), 1));
                    if (zoom.Has("fov"))
                    {
                        goal = Num(zoom.Get("fov"));
                    }
                    fov += (goal - fov) * Smooth((t - at) / Math.Max(1e-3, Num(zoom.Get("seconds"), 0.25)));
                }

                var sway = new double[4];
                if (handheld != 0)
                {
                    for (var axis = 0; axis < 4; axis++)
                    {
                        var (f1, p1) = waves[axis];
                        var (f2, p2) = waves[(axis + 2) % 6];
                        sway[axis] = handheld * (Math.Sin(Tau * f1 * t + p1) + 0.5 * Math.Sin(Tau * f2 * 1.7 * t + p2));
                    }
                }
                var shake = new double[4];
                foreach (var shakeEvent in shakes)
                {
                    var at = Num(shakeEvent.Get("at"));
                    var length = Num(shakeEvent.Get("seconds"), 0.5);
                    if (!(at <= t && t <= at + length))
                    {
                        continue;
                    }
                    var amp = Num(shakeEvent.Get("strength"), 1) * Math.Pow(1 - (t - at) / length, 2);
                    for (var axis = 0; axis < 4; axis++)
                    {
                        var (fa, fb, pa, pb) = jitter[axis];
                        shake[axis] += amp * (Math.Sin(Tau * fa * t + pa) + 0.6 * Math.Sin(Tau * fb * t + pb));
                    }
                }
                // Position moves by centimetres; the aim by a share of how far away it looks, so it reads as a turn.
                position[0] += 0.012 * sway[0] + 0.03 * shake[0];
                position[1] += 0.012 * sway[1] + 0.03 * shake[1];
                target[0] += reach * (0.006 * sway[2] + 0.012 * shake[2]);
                target[1] += reach * (0.006 * sway[3] + 0.012 * shake[3]);
                var row = new JsonArray();
                foreach (var value in position.Concat(target))
                {
                    row.Add(Round(value, 4));
                }
                row.Add(Round(fov, 3));
                rows.Add(row);
            }
            return rows;
        }
    }
}
