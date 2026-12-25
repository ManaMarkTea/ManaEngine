using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using static ManaStories.StoryJson;

namespace ManaStories
{
    /// <summary>ffmpeg's half: captions and cards over each shot's frames, the shots joined (cut or crossfaded), and the
    /// music, sounds and lines mixed into an H.264 + AAC MP4.</summary>
    public static class StoryEncoder
    {
        /// <summary>A caption in lines of at most <paramref name="width"/> characters, balanced: as many lines as filling
        /// them would take, but each as even as it can be, so no word is left alone on the last (an orphan reads as cut
        /// off).</summary>
        public static List<string> Wrap(string text, int width)
        {
            var greedy = Fill(text, width);
            var balanced = greedy;
            // The narrowest width that still takes no more lines.
            for (var narrower = width - 1; narrower > 0; narrower--)
            {
                var trial = Fill(text, narrower);
                if (trial.Count > greedy.Count || trial.Any(line => line.Length > narrower))
                {
                    break;
                }
                balanced = trial;
            }
            return balanced;
        }

        // Each line filled before the next starts.
        private static List<string> Fill(string text, int width)
        {
            var lines = new List<string>();
            var line = "";
            foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > width)
                {
                    lines.Add(line);
                    line = word;
                }
                else
                {
                    line = $"{line} {word}".Trim();
                }
            }
            if (line.Length > 0)
            {
                lines.Add(line);
            }
            return lines;
        }


        private static double EncodeShot(JsonObject story, int index, JsonObject shot, string folder, string clip, string ffmpeg, int width, int height, StoryWorkspace workspace)
        {
            var fps = (int)Num(story.Get("fps"), 30);
            var count = 0;
            if (Directory.Exists(folder))
            {
                count = Directory.GetFiles(folder, "*.jpg").Length;
            }
            if (count == 0)
            {
                throw new InvalidOperationException($"Shot {index + 1} has no frames in {folder}: render first.");
            }
            var seconds = (double)count / fps;
            // Captions and cards are in the frames already: the engine drew them (StoryOverlays).
            var graph = new List<string> { $"[0:v]scale={width}:{height}:flags=neighbor,setsar=1[base]" };
            var inputs = new List<string>();
            var label = "base";
            graph.Add($"[{label}]format=yuv420p[out]");
            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-framerate", fps.ToString(CultureInfo.InvariantCulture), "-i", Path.Combine(folder, "%05d.jpg") };
            args.AddRange(inputs);
            args.AddRange(["-filter_complex", string.Join(";", graph), "-map", "[out]", "-r", fps.ToString(CultureInfo.InvariantCulture),
                "-c:v", "libx264", "-preset", "medium", "-crf", "16", "-t", F(seconds, 3), clip]);
            Run(ffmpeg, args);
            return seconds;
        }

        /// <summary>ffmpeg inputs and filter pieces mixing the music (ducked under the lines) and every shot's sounds;
        /// null for a silent track. "{n}" in a piece is its input's number.</summary>
        private static (List<string> Inputs, List<string> Parts)? AudioInputs(JsonObject story, IReadOnlyList<double> starts, double total, StoryWorkspace workspace)
        {
            var inputs = new List<string>();
            var parts = new List<string>();
            if (Truthy(story.Get("music")))
            {
                var music = story.Get("music")!;
                var path = Str(music) ?? Str(music.Get("path")) ?? "";
                inputs.AddRange(["-stream_loop", "-1", "-i", workspace.MediaPath(path)]);
                var start = Num(music.Get("start"));
                var volume = Num(music.Get("volume"), 0.6);
                var duck = "";
                var level = StoryAudio.DuckExpression(story, starts, Num(music.Get("duck"), 0.45));
                if (level != null)
                {
                    duck = $",volume='{level}':eval=frame";
                }
                parts.Add($"[{{n}}:a]atrim={F(start)}:{F(start + total, 3)},asetpts=PTS-STARTPTS,aresample=44100,"
                    + $"aformat=channel_layouts=stereo,volume={F(volume)}{duck},afade=t=out:st={F(Math.Max(0, total - 1.5), 3)}:d=1.5[a{{n}}]");
            }
            var shots = Objects(story.Get("shots")).ToList();
            for (var index = 0; index < shots.Count; index++)
            {
                foreach (var sound in StoryAudio.ShotSounds(story, shots[index], workspace).Concat(StoryAudio.Lines(shots[index])))
                {
                    var trim = "";
                    if (sound.LineSeconds is { } length)
                    {
                        // A line cut at the action's length, or starting off zero, clicks: ease both ends.
                        trim = $"atrim=duration={F(length)},asetpts=PTS-STARTPTS,afade=t=in:d=0.006,"
                            + $"afade=t=out:st={F(Math.Max(0.0, length - 0.02), 3)}:d=0.02,";
                    }
                    var at = starts[index] + sound.At;
                    var delay = (int)(at * 1000);
                    inputs.AddRange(["-i", workspace.MediaPath(sound.Path)]);
                    parts.Add($"[{{n}}:a]{trim}aresample=44100,aformat=channel_layouts=stereo,volume={F(sound.Volume)},"
                        + $"adelay={delay}|{delay}[a{{n}}]");
                }
            }
            if (parts.Count == 0)
            {
                return null;
            }
            return (inputs, parts);
        }

        public static void Encode(JsonObject story, string framesDir, string outPath, string ffmpeg, StoryWorkspace workspace, Action<string>? log = null)
        {
            var size = Point(story.Get("size"));
            var width = (int)size[0];
            var height = (int)size[1];
            var fps = (int)Num(story.Get("fps"), 30);
            var clipsDir = Path.Combine(framesDir, "clips");
            Directory.CreateDirectory(clipsDir);
            var clips = new List<(string Clip, double Seconds)>();
            var shots = Objects(story.Get("shots")).ToList();
            for (var index = 0; index < shots.Count; index++)
            {
                var clip = Path.Combine(clipsDir, $"{index + 1:00}.mp4");
                var seconds = EncodeShot(story, index, shots[index], Path.Combine(framesDir, $"{index + 1:00}"), clip, ffmpeg, width, height, workspace);
                clips.Add((clip, seconds));
                log?.Invoke($"shot {index + 1}: {seconds:0.0}s");
            }

            var fade = Num(story.Get("transition"), 0.4);
            if (clips.Count == 1)
            {
                fade = 0.0;
            }
            var inputs = new List<string>();
            foreach (var (clip, _) in clips)
            {
                inputs.AddRange(["-i", clip]);
            }
            var graph = new List<string>();
            var label = "0:v";
            var elapsed = clips[0].Seconds;
            var starts = new List<double> { 0.0 };
            for (var index = 1; index < clips.Count; index++)
            {
                starts.Add(elapsed - fade);
                if (fade > 0)
                {
                    graph.Add($"[{label}][{index}:v]xfade=transition=fade:duration={F(fade)}:offset={F(elapsed - fade, 3)}[v{index}]");
                    elapsed += clips[index].Seconds - fade;
                }
                else
                {
                    graph.Add($"[{label}][{index}:v]concat=n=2:v=1:a=0[v{index}]");
                    elapsed += clips[index].Seconds;
                }
                label = $"v{index}";
            }
            if (clips.Count == 1)
            {
                graph.Add("[0:v]null[v0]");
                label = "v0";
            }

            var audio = AudioInputs(story, starts, elapsed, workspace);
            var firstAudio = clips.Count;
            string audioMap;
            if (audio == null)
            {
                inputs.AddRange(["-f", "lavfi", "-t", F(elapsed, 3), "-i", "anullsrc=channel_layout=stereo:sample_rate=44100"]);
                audioMap = $"{firstAudio}:a";
            }
            else
            {
                inputs.AddRange(audio.Value.Inputs);
                var labels = new List<string>();
                for (var offset = 0; offset < audio.Value.Parts.Count; offset++)
                {
                    var n = (firstAudio + offset).ToString(CultureInfo.InvariantCulture);
                    graph.Add(audio.Value.Parts[offset].Replace("{n}", n));
                    labels.Add($"[a{n}]");
                }
                graph.Add($"{string.Join("", labels)}amix=inputs={labels.Count}:normalize=0:duration=longest,"
                    + $"atrim=0:{F(elapsed, 3)},alimiter=limit=0.95[mix]");
                audioMap = "[mix]";
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error" };
            args.AddRange(inputs);
            args.AddRange(["-filter_complex", string.Join(";", graph), "-map", $"[{label}]", "-map", audioMap,
                "-r", fps.ToString(CultureInfo.InvariantCulture), "-c:v", "libx264", "-preset", "slow", "-crf", "18", "-profile:v", "high",
                "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "160k", "-t", F(elapsed, 3), "-movflags", "+faststart", outPath]);
            Run(ffmpeg, args);
            log?.Invoke($"Wrote {outPath} ({elapsed:0.0}s, {width}x{height})");
        }

        private static void Run(string ffmpeg, List<string> args)
        {
            var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardError = true };
            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }
            using var process = Process.Start(start) ?? throw new IOException($"Could not start {ffmpeg}.");
            var errors = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new IOException($"ffmpeg failed ({process.ExitCode}): {errors.Trim()}");
            }
        }

        /// <summary>ffmpeg from FFMPEG or the PATH (Homebrew's folders too); null when there is none. Any build will do:
        /// captions and cards are pictures drawn here, so drawtext is not needed.</summary>
        public static string? FindFfmpeg()
        {
            if (Environment.GetEnvironmentVariable("FFMPEG") is { Length: > 0 } configured)
            {
                return configured;
            }
            var name = "ffmpeg";
            if (OperatingSystem.IsWindows())
            {
                name = "ffmpeg.exe";
            }
            var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).ToList();
            // Homebrew's folders, for apps started outside a login shell.
            folders.AddRange(["/opt/homebrew/bin", "/usr/local/bin"]);
            foreach (var folder in folders)
            {
                if (folder.Length > 0 && File.Exists(Path.Combine(folder, name)))
                {
                    return Path.Combine(folder, name);
                }
            }
            return null;
        }
    }
}
