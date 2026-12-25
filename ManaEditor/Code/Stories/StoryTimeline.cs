using System.Globalization;
using System.Text.Json.Nodes;
using Mana.Code.Content;

namespace ManaEditor.Code.Stories
{
    /// <summary>The rows a shot's timeline draws its events on.</summary>
    public enum StoryLane
    {
        Lines,
        Actions,
        Camera,
        Cards,
        Sounds,
    }

    /// <summary>One thing that happens in a shot: <see cref="At"/> seconds in, lasting <see cref="Seconds"/>.</summary>
    public sealed record StoryEvent(StoryLane Lane, double At, double Seconds, string Label);

    public sealed record StoryShot(int Number, string Level, double Seconds, bool Night, IReadOnlyList<StoryEvent> Events)
    {
        /// <summary>The level's name without its folder and extension.</summary>
        public string LevelName => Path.GetFileNameWithoutExtension(Level);
    }

    /// <summary>A story file (<c>&lt;content&gt;/Stories/*.json</c>, written for <c>Tools/Stories/story.py</c>) read for
    /// the editor's timeline: its shots and what happens in each, by lane.</summary>
    public sealed class StoryTimeline
    {
        private StoryTimeline(string path, string title, int fps, IReadOnlyList<StoryShot> shots)
        {
            Path = path;
            Title = title;
            Fps = fps;
            Shots = shots;
        }

        public string Path { get; }
        public string Title { get; }
        public int Fps { get; }
        public IReadOnlyList<StoryShot> Shots { get; }
        public double Seconds => Shots.Sum(shot => shot.Seconds);

        /// <summary>Every story in every content mount, by file name (they start with their date).</summary>
        public static IReadOnlyList<string> Find(string contentRoot)
        {
            var found = new List<string>();
            foreach (var mount in ManaContentMounts.For(contentRoot))
            {
                var folder = System.IO.Path.Combine(mount.Root, "Stories");
                if (Directory.Exists(folder))
                {
                    found.AddRange(Directory.EnumerateFiles(folder, "*.json").OrderBy(System.IO.Path.GetFileName, StringComparer.OrdinalIgnoreCase));
                }
            }
            return found;
        }

        public static StoryTimeline Load(string path)
        {
            var story = JsonNode.Parse(File.ReadAllText(path))?.AsObject()
                ?? throw new InvalidDataException($"{System.IO.Path.GetFileName(path)} is not a story.");
            var title = Text(story["title"]) ?? System.IO.Path.GetFileNameWithoutExtension(path);
            var fps = (int)Number(story["fps"], 30);
            var shots = new List<StoryShot>();
            foreach (var node in story["shots"]?.AsArray() ?? [])
            {
                if (node is JsonObject shot)
                {
                    shots.Add(ReadShot(shots.Count + 1, shot));
                }
            }
            return new StoryTimeline(path, title, fps, shots);
        }

        private static StoryShot ReadShot(int number, JsonObject shot)
        {
            var events = new List<StoryEvent>();
            foreach (var node in shot["actions"]?.AsArray() ?? [])
            {
                if (node is JsonObject action)
                {
                    events.Add(ReadAction(action));
                }
            }
            foreach (var node in shot["zoom"]?.AsArray() ?? [])
            {
                events.Add(new StoryEvent(StoryLane.Camera, Number(node?["at"], 0), Number(node?["seconds"], 0.25), "zoom"));
            }
            foreach (var node in shot["shake"]?.AsArray() ?? [])
            {
                events.Add(new StoryEvent(StoryLane.Camera, Number(node?["at"], 0), Number(node?["seconds"], 0.5), "shake"));
            }
            foreach (var node in shot["cards"]?.AsArray() ?? [])
            {
                var label = Text(node?["title"]) ?? Text(node?["text"]) ?? Text(node?["style"]) ?? "card";
                events.Add(new StoryEvent(StoryLane.Cards, Number(node?["at"], 0), Number(node?["seconds"], 2), label));
            }
            foreach (var node in shot["sounds"]?.AsArray() ?? [])
            {
                var label = Text(node?["sound"]) ?? System.IO.Path.GetFileNameWithoutExtension(Text(node?["path"]) ?? "sound");
                events.Add(new StoryEvent(StoryLane.Sounds, Number(node?["at"], 0), 0.4, label));
            }
            var night = shot["night"]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
            return new StoryShot(number, Text(shot["level"]) ?? "", Number(shot["seconds"], 3), night, events);
        }

        private static StoryEvent ReadAction(JsonObject action)
        {
            var type = Text(action["type"]) ?? "action";
            var who = Text(action["characterId"]) ?? Text(action["name"]) ?? "";
            var at = Number(action["at"], 0);
            var seconds = Number(action["seconds"], 0.4);
            if (type == "talk")
            {
                var words = action["dialogue"]?["transcript"]?.AsArray()
                    .Select(line => Text(line?["text"])).Where(text => text != null) ?? [];
                var said = string.Join(" ", words);
                if (said.Length == 0)
                {
                    said = "talks";
                }
                return new StoryEvent(StoryLane.Lines, at, seconds, $"{who}: {said}");
            }
            var what = type;
            if (Text(action["pose"]) is { } pose)
            {
                what = pose;
            }
            else if (action["pose"] is JsonArray poses)
            {
                what = string.Join("+", poses.Select(Text));
            }
            else if (Text(action["clip"]) is { } clip)
            {
                what = clip;
            }
            return new StoryEvent(StoryLane.Actions, at, seconds, $"{who} {what}".Trim());
        }

        private static string? Text(JsonNode? node)
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var text))
            {
                return text;
            }
            return null;
        }

        private static double Number(JsonNode? node, double fallback)
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<double>(out var number))
                {
                    return number;
                }
                if (value.TryGetValue<string>(out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                {
                    return number;
                }
            }
            return fallback;
        }
    }
}
