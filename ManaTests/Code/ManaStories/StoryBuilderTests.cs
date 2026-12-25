using System.Text.Json.Nodes;
using ManaStories;
using ManaUI;

namespace ManaTests;

/// <summary>
/// The story builder (ManaStories, the C# port of Tools/Stories/story.py): its random numbers are Python's, so idle
/// life and camera sway match stories filmed before; the checker finds what is wrong; a script films each shot for
/// exactly its frames; --shot carries the set of the shots before.
/// </summary>
public static class StoryBuilderChecks
{
    private const string Stage = "Content/Levels/Stages/Empty Stage.manalevel";
    private const string Person = "zip:kenney_blocky-characters_20.zip/Models/GLB format/character-a.glb";

    public static void Run(ManaFontManager fonts, Action<string, bool, string> report)
    {
        void check(string what, bool ok, string detail = "") => report(what, ok, detail);

        // ---- Python's random, against values CPython gives
        check("random.Random(42).random() and uniform match CPython",
            new StoryRandom(42) is var r42 && r42.Random() == 0.6394267984578837 && r42.Uniform(3.4, 4.2) == 3.4200086041781335);
        check("random.Random(0).random() matches CPython", new StoryRandom(0).Random() == 0.8444218515250481);
        check("CRC-32 is zlib's", StoryRandom.Crc32("hello"u8) == 0x3610a686u, $"{StoryRandom.Crc32("hello"u8):x8}");
        check("rng(\"mia\", \"idle\") seeds as life.py did", StoryRandom.For("mia", "idle").Random() == 0.4648661822851734);
        check("floats print as Python's repr", StoryRandom.PythonFloat(3.0) == "3.0" && StoryRandom.PythonFloat(4.38) == "4.38"
            && StoryRandom.PythonFloat(1e-05) == "1e-05", StoryRandom.PythonFloat(1e-05));
        check("an integer seconds keys the camera as 3, a float as 3.0",
            StoryLife.PythonText(JsonNode.Parse("3")) == "3" && StoryLife.PythonText(JsonNode.Parse("3.0")) == "3.0");
        var keys = new JsonArray(new JsonArray(0, 0), new JsonArray(1, 1));
        check("keys ease by smoothstep, round halves to even as Python does, and hold their ends", StoryJson.SampleKeys(keys, 0.5) == 0.5 && StoryJson.SampleKeys(keys, 0.25) == 0.1562
            && StoryJson.SampleKeys(keys, 2) == 1);

        var wrapped = StoryEncoder.Wrap("The fountains never clock out.", 26);
        check("captions wrap balanced, never leaving one word alone on the last line",
            wrapped.Count == 2 && wrapped.All(line => line.Split(' ').Length > 1), string.Join(" / ", wrapped));
        check("a caption that fits stays on one line", StoryEncoder.Wrap("Worth it.", 26).Count == 1);

        var root = StoryWorkspace.FindEngine(Environment.CurrentDirectory);
        var workspace = new StoryWorkspace(root, root);

        // ---- the checker
        var good = Story(Shot(3, Walk(0.5, 1.0)));
        var problems = StoryChecker.Validate(good, workspace);
        check("a plain story checks out", problems.Count == 0, string.Join(" | ", problems));
        var bad = Story(Shot(3, Walk(0.5, 1.0), Talk(2.5, 1.0), Pose(1.0, "no_such_pose")));
        ((JsonObject)bad["shots"]![0]!)["level"] = "Content/Levels/Nowhere.manalevel";
        problems = StoryChecker.Validate(bad, workspace);
        check("a missing level is reported", problems.Any(p => p.Contains("level") && p.Contains("does not exist")), string.Join(" | ", problems));
        check("a line past the shot's end is reported", problems.Any(p => p.Contains("extends past the shot")), string.Join(" | ", problems));
        check("an unknown pose is reported", problems.Any(p => p.Contains("no pose 'no_such_pose'")), string.Join(" | ", problems));
        var stray = Story(Shot(3, new JsonObject { ["type"] = "walk", ["name"] = "Nobody", ["position"] = new JsonArray(48, 0, 48) }));
        check("an action naming nobody on stage is reported",
            StoryChecker.Validate(stray, workspace).Any(p => p.Contains("not on stage")));

        // ---- the script: every shot recorded for exactly its frames
        var two = Story(Shot(2, Walk(0.2, 1.0)), Shot(1.5, Walk(0.1, 0.5)));
        ((JsonObject)two["shots"]![1]!).Remove("clear");
        ((JsonObject)two["shots"]![1]!)["set"] = new JsonArray();
        var script = StoryScript.Build(two, Path.Combine(root, "Artifacts", "Scratch", "story-test"), new(), workspace, null);
        var commands = script.Select(c => (JsonObject)c!).ToList();
        check("the script opens the level once and ends by quitting",
            commands.Count(c => (string?)c["type"] == "open_level") == 1 && (string?)commands[^1]["type"] == "quit");
        var filmed = FramesBetweenRecords(commands);
        check("each shot films its own frames (60 and 45 at 30 fps)", filmed.SequenceEqual([60, 45]), string.Join(", ", filmed));

        // ---- --shot: a shot that builds on the one before brings its set along
        var cut = StoryMaker.OnlyShots(two, "2");
        var set = cut["shots"]![0]!["set"]!.AsArray();
        check("--shot 2 carries shot 1's set and stands alone",
            set.Count == 1 && (string?)set[0]!["name"] == "Mio" && (bool?)cut["shots"]![0]!["clear"] == true
            && ((string?)cut["title"])!.EndsWith(" shot 2", StringComparison.Ordinal));
    }

    private static JsonObject Story(params JsonObject[] shots) =>
        StoryChecker.Normalize(new JsonObject { ["title"] = "Test", ["fps"] = 30, ["shots"] = new JsonArray(shots) });

    private static JsonObject Shot(double seconds, params JsonObject[] actions) => new()
    {
        ["level"] = Stage,
        ["clear"] = true,
        ["seconds"] = seconds,
        ["from"] = new JsonObject { ["position"] = new JsonArray(48, 1.6, 53), ["target"] = new JsonArray(48, 1, 48) },
        ["set"] = new JsonArray(new JsonObject { ["name"] = "Mio", ["asset"] = Person, ["position"] = new JsonArray(46, 0, 48) }),
        ["actions"] = new JsonArray(actions),
    };

    private static JsonObject Walk(double at, double seconds) => new()
    {
        ["type"] = "walk", ["name"] = "Mio", ["at"] = at, ["seconds"] = seconds, ["position"] = new JsonArray(48, 0, 48),
    };

    private static JsonObject Talk(double at, double seconds) => new()
    {
        ["type"] = "talk", ["name"] = "Mio", ["at"] = at, ["seconds"] = seconds,
        ["keys"] = new JsonObject { ["brow"] = new JsonArray(new JsonArray(0, 0.5)) },
    };

    private static JsonObject Pose(double at, string pose) => new() { ["type"] = "pose", ["name"] = "Mio", ["at"] = at, ["pose"] = pose };

    // A take's length as story.py counts it: each wait holds its own frame and that many more.
    private static List<int> FramesBetweenRecords(List<JsonObject> commands)
    {
        var takes = new List<int>();
        int? frames = null;
        foreach (var command in commands)
        {
            var type = (string?)command["type"];
            if (type == "record" && command["path"] == null)
            {
                frames = 0;
            }
            else if (type == "stop_record" && frames != null)
            {
                takes.Add(frames.Value);
                frames = null;
            }
            else if (frames != null && type == "wait")
            {
                frames += (int)command["frames"]! + 1;
            }
        }
        return takes;
    }
}
