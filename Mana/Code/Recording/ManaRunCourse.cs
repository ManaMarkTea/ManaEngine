using System.Numerics;
using System.Text.Json.Nodes;
using Mana.Code.Networking;

namespace Mana.Code.Recording
{
    /// <summary>
    /// What a server knows of a timed course, to tell a drive from a made-up time: the places it goes through in order (the
    /// start first, each with every spot that counts, since a road may fork) and the fastest anything moves on it. The game
    /// writes one file a course. The recording must begin each state with its position, three whole numbers of centimetres.
    /// <para>
    /// It proves the recording is a possible drive over the course in the time claimed. It cannot prove that a person drove it.
    /// </para>
    /// </summary>
    public sealed class ManaRunCourse(float maxSpeed, IReadOnlyList<ManaRunCourse.Spot[]> places)
    {
        /// <summary>One place a run may pass through: within the radius, seen from above.</summary>
        public readonly record struct Spot(float X, float Z, float Radius);

        // ---- Tuning ----
        private const int MaxRecordingBytes = 8 * 1024 * 1024;
        /// <summary>How far the claimed time and the recording's may differ, seconds.</summary>
        private const float TimeSlack = 0.05f;
        /// <summary>Rounding and one physics step of slack on a move, metres.</summary>
        private const float MoveSlack = 3.0f;
        /// <summary>Longer than this between two states is a pause, and nothing may have moved farther than the slack.</summary>
        private const float LongestGap = 2.0f;

        /// <summary>What people call it; empty in files from before it was written.</summary>
        public string Name { get; init; } = "";

        public float MaxSpeed { get; } = maxSpeed;

        public IReadOnlyList<Spot[]> Places { get; } = places;

        /// <summary>Why a run cannot be genuine, or null when nothing is wrong with it.</summary>
        public string? Problem(ManaRun run)
        {
            if (run.Splits.Length != Places.Count - 1)
            {
                return "wrong number of splits";
            }
            var before = 0.0f;
            foreach (var split in run.Splits)
            {
                if (!(split > before))
                {
                    return "splits out of order";
                }
                before = split;
            }
            if (MathF.Abs(before - run.Seconds) > TimeSlack)
            {
                return "the last split is not the time";
            }
            var path = new ManaRecording<Vector3>(Vector3.Lerp);
            try
            {
                path.Unpack(run.Data, Position, MaxRecordingBytes);
            }
            catch (InvalidDataException)
            {
                return "a damaged recording";
            }
            if (path.Count < 2 || path.Frames[0].Time > LongestGap || MathF.Abs(path.Duration - run.Seconds) > TimeSlack)
            {
                return "the recording is not as long as the time";
            }
            if (!Near(0, path.Frames[0].State))
            {
                return "does not begin at the start";
            }
            for (var i = 0; i < run.Splits.Length; i++)
            {
                path.Sample(run.Splits[i], out var at);
                if (!Near(i + 1, at))
                {
                    return $"not at gate {i + 1} at its split";
                }
            }
            var passed = 0;
            for (var i = 1; i < path.Count; i++)
            {
                var (from, a) = path.Frames[i - 1];
                var (to, b) = path.Frames[i];
                while (passed < run.Splits.Length && run.Splits[passed] <= from)
                {
                    passed++;
                }
                var allowed = MaxSpeed * (to - from) + MoveSlack;
                if (to - from > LongestGap)
                {
                    allowed = MoveSlack;
                }
                // A reset puts the car back at the last gate it passed; any other leap is not driving.
                if (Vector3.Distance(a, b) > allowed && !Near(passed, b))
                {
                    return $"moved too fast at {to:0.0} s";
                }
            }
            return null;
        }

        private static Vector3 Position(ManaNetReader reader) => new Vector3(reader.ReadInt(), reader.ReadInt(), reader.ReadInt()) / 100.0f;

        private bool Near(int place, Vector3 at)
        {
            foreach (var spot in Places[place])
            {
                if (Vector2.DistanceSquared(new Vector2(at.X, at.Z), new Vector2(spot.X, spot.Z)) <= spot.Radius * spot.Radius)
                {
                    return true;
                }
            }
            return false;
        }

        public string ToJson()
        {
            var all = new JsonArray();
            foreach (var place in Places)
            {
                var spots = new JsonArray();
                foreach (var spot in place)
                {
                    spots.Add((JsonNode)new JsonArray(Rounded(spot.X), Rounded(spot.Z), Rounded(spot.Radius)));
                }
                all.Add((JsonNode)spots);
            }
            var course = new JsonObject();
            if (Name.Length > 0)
            {
                course["name"] = Name;
            }
            course["maxSpeed"] = Rounded(MaxSpeed);
            course["places"] = all;
            return course.ToJsonString() + "\n";
        }

        private static JsonNode Rounded(float value) => JsonValue.Create(Math.Round(value, 1));

        /// <summary>Throws <see cref="InvalidDataException"/> when the text is not a course.</summary>
        public static ManaRunCourse FromJson(string text)
        {
            try
            {
                var root = JsonNode.Parse(text)!;
                var places = new List<Spot[]>();
                foreach (var place in root["places"]!.AsArray())
                {
                    places.Add(place!.AsArray().Select(spot => new Spot((float)spot![0]!.GetValue<double>(), (float)spot[1]!.GetValue<double>(),
                        (float)spot[2]!.GetValue<double>())).ToArray());
                }
                if (places.Count < 2)
                {
                    throw new InvalidDataException("A course needs a start and a finish.");
                }
                return new ManaRunCourse((float)root["maxSpeed"]!.GetValue<double>(), places) { Name = root["name"]?.GetValue<string>() ?? "" };
            }
            catch (Exception error) when (error is System.Text.Json.JsonException or NullReferenceException or InvalidOperationException or ArgumentException or FormatException)
            {
                throw new InvalidDataException("Not a course file.", error);
            }
        }

        /// <summary>Every <c>*.json</c> in a folder, by file name: the course part of its boards.</summary>
        public static Dictionary<string, ManaRunCourse> ReadFolder(string folder)
        {
            var courses = new Dictionary<string, ManaRunCourse>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                courses[Path.GetFileNameWithoutExtension(file)] = FromJson(File.ReadAllText(file));
            }
            return courses;
        }
    }
}
