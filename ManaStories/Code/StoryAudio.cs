using System.Text.Json.Nodes;
using static ManaStories.StoryJson;

namespace ManaStories
{
    /// <summary>One sound a shot plays: a file, seconds into the shot, its volume; a line also carries its length (cut there).</summary>
    public sealed record StorySound(string Path, double At, double Volume, double? LineSeconds = null);

    /// <summary>What a story sounds like: its music, every shot's sounds and lines, and the music ducked under the lines.</summary>
    public static class StoryAudio
    {
        /// <summary>Every sound a shot plays: its own "sounds" (a path or a library name) and the ones things make by
        /// themselves -- a card's chime, a poof's puff, a zoom or shake that names one. "sound": false keeps one quiet.</summary>
        public static List<StorySound> ShotSounds(JsonObject story, JsonObject shot, StoryWorkspace workspace)
        {
            var library = workspace.SoundLibrary(story);
            var wanted = new List<(JsonNode? Sound, JsonNode? Path, double At, double Volume)>();
            foreach (var sound in Objects(shot.Get("sounds")))
            {
                wanted.Add((sound.Get("sound"), sound.Get("path"), Num(sound.Get("at")), Num(sound.Get("volume"), 1.0)));
            }
            foreach (var card in Objects(shot.Get("cards")))
            {
                string? fallback = (Str(card.Get("style")) ?? "banner") switch
                {
                    "banner" => "notify",
                    "bubble" => "message",
                    "label" => "pop",
                    _ => null,
                };
                JsonNode? name = fallback;
                if (card.Has("sound"))
                {
                    name = card.Get("sound");
                }
                wanted.Add((name, null, Num(card.Get("at")), Num(card.Get("volume"), 0.8)));
            }
            foreach (var action in Objects(shot.Get("actions")))
            {
                var kind = Str(action.Get("type"));
                var effect = Str(action.Get("effect"));
                if (kind is "show" or "hide" && effect != null && StoryChecker.Effects.ContainsKey(effect))
                {
                    JsonNode? name = effect;
                    if (action.Has("sound"))
                    {
                        name = action.Get("sound");
                    }
                    wanted.Add((name, null, Num(action.Get("at")), 0.7));
                }
                else if (Truthy(action.Get("sound")))
                {
                    wanted.Add((action.Get("sound"), null, Num(action.Get("at")), 1.0));
                }
            }
            foreach (var shotEvent in Objects(shot.Get("zoom")).Concat(Objects(shot.Get("shake"))))
            {
                if (Truthy(shotEvent.Get("sound")))
                {
                    wanted.Add((shotEvent.Get("sound"), null, Num(shotEvent.Get("at")), 1.0));
                }
            }
            var output = new List<StorySound>();
            foreach (var (sound, path, at, volume) in wanted)
            {
                if (IsFalse(sound) || (sound == null && !Truthy(path)))
                {
                    continue;
                }
                var file = Str(path) ?? "";
                if (sound != null)
                {
                    var name = Str(sound) ?? sound.ToJsonString();
                    file = library.GetValueOrDefault(name, name);
                }
                output.Add(new StorySound(file, at, volume));
            }
            return output;
        }

        /// <summary>A shot's recorded lines, as sounds cut at their action's length.</summary>
        public static List<StorySound> Lines(JsonObject shot)
        {
            return Objects(shot.Get("actions"))
                .Where(a => Str(a.Get("type")) == "talk" && Truthy(a.Get("path")))
                .Select(a => new StorySound(a.Get("path")!.ToString(), Num(a.Get("at")), Num(a.Get("volume"), 1.0), Num(a.Get("seconds"))))
                .ToList();
        }

        /// <summary>ffmpeg volume: 1, easing down to <paramref name="duck"/> under every line and back up after it.</summary>
        public static string? DuckExpression(JsonObject story, IReadOnlyList<double> starts, double duck)
        {
            var spans = new List<(double, double)>();
            var shots = story.Get("shots") as JsonArray ?? [];
            for (var index = 0; index < shots.Count; index++)
            {
                foreach (var line in Lines((JsonObject)shots[index]!))
                {
                    var begin = starts[index] + line.At;
                    spans.Add((begin, begin + line.LineSeconds!.Value));
                }
            }
            if (spans.Count == 0 || duck >= 1)
            {
                return null;
            }
            var ramps = spans.Select(s => $"min(1\\,max(0\\,(t-{F(s.Item1 - 0.25, 3)})/0.25))*min(1\\,max(0\\,({F(s.Item2 + 0.35, 3)}-t)/0.35))").ToList();
            var level = ramps[0];
            foreach (var ramp in ramps.Skip(1))
            {
                level = $"max({level}\\,{ramp})";
            }
            return $"1-{F(1 - duck, 3)}*{level}";
        }

        /// <summary>What the editor's live preview plays: the music, and each shot's lines and sounds by seconds into that shot.</summary>
        public static JsonObject Cues(JsonObject story, StoryWorkspace workspace)
        {
            var cues = new JsonObject();
            var shotsCues = new JsonArray();
            cues["shots"] = shotsCues;
            if (Truthy(story.Get("music")))
            {
                var music = story.Get("music")!;
                var path = Str(music) ?? Str(music.Get("path")) ?? "";
                var volume = 0.6;
                if (music is JsonObject)
                {
                    volume = Num(music.Get("volume"), 0.6);
                }
                cues["music"] = new JsonObject { ["path"] = Path.GetFullPath(workspace.MediaPath(path)), ["volume"] = volume };
            }
            foreach (var shot in Objects(story.Get("shots")))
            {
                var list = new JsonArray();
                foreach (var sound in ShotSounds(story, shot, workspace).Concat(Lines(shot)))
                {
                    list.Add(new JsonObject
                    {
                        ["at"] = sound.At,
                        ["path"] = Path.GetFullPath(workspace.MediaPath(sound.Path)),
                        ["volume"] = sound.Volume,
                    });
                }
                shotsCues.Add(list);
            }
            return cues;
        }

        /// <summary>(start, end, word) for every word said in the shot, in shot seconds: aligned times when the transcript
        /// has them, else each segment's span shared out by letters.</summary>
        public static List<(double Start, double End, string Text)> SpokenWords(JsonObject shot)
        {
            var words = new List<(double, double, string)>();
            foreach (var action in Objects(shot.Get("actions")))
            {
                if (Str(action.Get("type")) != "talk" || action.Get("dialogue") is not JsonObject dialogue)
                {
                    continue;
                }
                var at = Num(action.Get("at"));
                foreach (var segment in Objects(dialogue.Get("transcript")))
                {
                    if (segment.Get("words") is JsonArray timed && timed.Count > 0)
                    {
                        foreach (var word in timed)
                        {
                            // ManaVoices and voices.py write [start, end, text].
                            if (word is JsonArray triple && triple.Count >= 3)
                            {
                                words.Add((at + Num(triple[0]), at + Num(triple[1]), triple[2]?.ToString() ?? ""));
                            }
                            else if (word is JsonObject named)
                            {
                                words.Add((at + Num(named.Get("start")), at + Num(named.Get("end")), named.Get("text")?.ToString() ?? ""));
                            }
                        }
                        continue;
                    }
                    var pieces = (Str(segment.Get("text")) ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    var total = pieces.Sum(p => p.Length + 1);
                    if (total == 0)
                    {
                        total = 1;
                    }
                    var start = Num(segment.Get("start"));
                    var span = Num(segment.Get("end")) - start;
                    var used = 0;
                    foreach (var piece in pieces)
                    {
                        var begin = start + span * used / total;
                        used += piece.Length + 1;
                        words.Add((at + begin, at + start + span * used / total, piece));
                    }
                }
            }
            return words.OrderBy(w => w.Item1).ThenBy(w => w.Item2).ThenBy(w => w.Item3, StringComparer.Ordinal).ToList();
        }
    }
}
