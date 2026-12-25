using System.Text.Json.Nodes;
using static ManaStories.StoryJson;

namespace ManaStories
{
    /// <summary>
    /// A shot's captions and cards as <c>overlay</c> commands for the engine to draw over the picture while it films:
    /// each a picture drawn here (StoryCaptions, StoryCards) and one [centre x, centre y, scale, opacity] a frame in the
    /// story's own pixels -- a word popping in and settling, a line fading in and out, a banner sliding down.
    /// </summary>
    public static class StoryOverlays
    {
        private const double Slide = 0.28;

        /// <summary>The shot's overlay commands, each with the "at" it starts (seconds into the shot).</summary>
        public static List<JsonObject> ForShot(JsonObject story, JsonObject shot, int index, string pictures, StoryWorkspace workspace)
        {
            var commands = new List<JsonObject>();
            var size = Point(story.Get("size"));
            var width = size[0];
            var height = size[1];
            var fps = (int)Num(story.Get("fps"), 30);
            var seconds = Num(shot.Get("seconds"));
            var frames = Math.Max(1, RoundInt(seconds * fps));
            var fontPath = workspace.InEngine(Str(story.Get("font")) ?? StoryScript.DefaultFont);
            var captionSize = (int)Num(story.Get("captionSize"), RoundInt(width * 0.062));
            Directory.CreateDirectory(pictures);

            JsonObject Command(string name, string picture, (int Width, int Height) pictureSize, double at, JsonArray rows) => new()
            {
                ["type"] = "overlay",
                ["name"] = name,
                ["at"] = at,
                ["path"] = Path.GetFullPath(picture).Replace('\\', '/'),
                ["position"] = new JsonArray(pictureSize.Width, pictureSize.Height),
                ["size"] = new JsonArray((int)width, (int)height),
                ["motion"] = new JsonObject { ["overlay"] = rows },
            };
            static JsonArray Row(double x, double y, double scale, double opacity) =>
                new(Round(x, 2), Round(y, 2), Round(scale, 4), Round(opacity, 3));

            // ---- one spoken word at a time, popping in at Pop times its size and settling over a tenth of a second
            var captions = Str(shot.Get("captions")) ?? Str(story.Get("captions"));
            if (shot.Has("captions"))
            {
                captions = Str(shot.Get("captions"));
            }
            if (captions == "words")
            {
                var words = StoryAudio.SpokenWords(shot);
                for (var number = 0; number < words.Count; number++)
                {
                    var (start, end, text) = words[number];
                    var stop = end + 0.25;
                    if (number + 1 < words.Count && words[number + 1].Start - end < 0.4)
                    {
                        stop = Math.Min(stop, words[number + 1].Start);
                    }
                    stop = Math.Min(Math.Max(stop, start + 0.12), seconds);
                    var picture = Path.Combine(pictures, $"{index + 1:00}-w{number + 1}.png");
                    var pictureSize = StoryCaptions.RenderWord(text.ToUpperInvariant(), fontPath, (int)(captionSize * 1.6), picture);
                    var first = Math.Min(frames, RoundInt(start * fps));
                    var last = Math.Max(first, Math.Min(frames, RoundInt(stop * fps)));
                    var rows = new JsonArray();
                    for (var f = first; f <= last; f++)
                    {
                        var t = (double)f / fps;
                        var grow = (1 + (StoryCaptions.Pop - 1) * Math.Max(0, 1 - (t - start) / 0.1)) / StoryCaptions.Pop;
                        rows.Add(Row(width / 2, height * 0.68, grow, f < last ? 1 : 0));
                    }
                    commands.Add(Command($"w{number + 1}", picture, pictureSize, (double)first / fps, rows));
                }
            }

            // ---- a subtitle over the first shot and caption lines, on boxes, fading in and out across the shot
            var lines = new List<(string Text, int Size, double Top)>();
            if (index == 0 && Truthy(story.Get("subtitle")) && !Truthy(shot.Get("title")))
            {
                lines.Add((story.Get("subtitle")!.ToString(), (int)(captionSize * 0.7), height * 0.12));
            }
            if (Truthy(shot.Get("caption")))
            {
                var wrapped = StoryEncoder.Wrap(shot.Get("caption")!.ToString(), (int)Num(story.Get("captionWidth"), 26));
                var top = height * 0.74 - RoundInt(wrapped.Count * captionSize * 0.6);
                for (var number = 0; number < wrapped.Count; number++)
                {
                    lines.Add((wrapped[number], captionSize, top + number * (int)(captionSize * 1.2)));
                }
            }
            for (var number = 0; number < lines.Count; number++)
            {
                var (text, textSize, top) = lines[number];
                var picture = Path.Combine(pictures, $"{index + 1:00}-t{number + 1}.png");
                var pictureSize = StoryCaptions.RenderLine(text, fontPath, textSize, picture);
                var pad = Math.Max(8, textSize / 5);
                var rows = new JsonArray();
                for (var f = 0; f <= frames; f++)
                {
                    var t = (double)f / fps;
                    var fade = Math.Clamp((t - 0.25) / 0.35, 0, 1) * Math.Clamp((seconds - 0.2 - t) / 0.35, 0, 1);
                    rows.Add(Row(width / 2, top - pad + pictureSize.Height / 2.0, 1, fade));
                }
                commands.Add(Command($"t{number + 1}", picture, pictureSize, 0, rows));
            }

            // ---- cards: a banner slides down and back, a bubble pops in at its side, a label sits; each fades
            var cards = Objects(shot.Get("cards")).ToList();
            for (var number = 0; number < cards.Count; number++)
            {
                var card = cards[number];
                var style = Str(card.Get("style")) ?? "banner";
                var picture = Path.Combine(pictures, $"{index + 1:00}-c{number + 1}.png");
                var pictureSize = StoryCards.Render(card, (int)width, picture, workspace);
                var at = Num(card.Get("at"));
                var end = Math.Min(seconds, at + Num(card.Get("seconds"), 2.5));
                var share = Num(card.Get("y"), style switch { "banner" => 0.05, "bubble" => 0.3, _ => 0.16 });
                var x = width / 2;
                if (style == "bubble")
                {
                    if ((Str(card.Get("side")) ?? "right") == "right")
                    {
                        x = width - 0.05 * width - pictureSize.Width / 2.0;
                    }
                    else
                    {
                        x = 0.05 * width + pictureSize.Width / 2.0;
                    }
                }
                var first = Math.Min(frames, RoundInt(at * fps));
                var last = Math.Max(first, Math.Min(frames, RoundInt(end * fps)));
                var rows = new JsonArray();
                for (var f = first; f <= last; f++)
                {
                    var t = (double)f / fps;
                    var top = share * height;
                    if (style == "banner")
                    {
                        // Slides down from above the frame, and back up as it goes.
                        var drop = Math.Clamp((t - at) / Slide, 0, 1) * Math.Clamp((end - t) / Slide, 0, 1);
                        top = share * height - (1 - drop) * (share * height + pictureSize.Height);
                    }
                    var fade = Math.Clamp((t - at) / 0.15, 0, 1) * Math.Clamp((end - t) / 0.2, 0, 1);
                    if (f == last)
                    {
                        fade = 0;
                    }
                    rows.Add(Row(x, top + pictureSize.Height / 2.0, 1, fade));
                }
                commands.Add(Command($"c{number + 1}", picture, pictureSize, (double)first / fps, rows));
            }
            return commands;
        }
    }
}
