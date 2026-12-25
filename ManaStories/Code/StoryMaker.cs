using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static ManaStories.StoryJson;

namespace ManaStories
{
    /// <summary>How a story is made: what to stop after, where its takes go and which app films it.</summary>
    public sealed record StoryMakeOptions
    {
        /// <summary>Half size (a quarter of the pixels), scaled back up: the quick look.</summary>
        public bool Draft { get; init; }
        /// <summary>A quarter size, frames only, no video: a generator's look at its own shots.</summary>
        public bool Preview { get; init; }
        public bool ScriptOnly { get; init; }
        public bool EncodeOnly { get; init; }
        /// <summary>The MP4; by default Artifacts/Reels/&lt;situation&gt;_YYYY-MM-DD/Reel_NN.mp4 under the root.</summary>
        public string? Out { get; init; }
        /// <summary>Where the script, frames and clips go; by default Artifacts/Stories/&lt;slug&gt; under the root.</summary>
        public string? Takes { get; init; }
        /// <summary>The app that films it (a ManaEditor or ManaGames .dll or executable); by default the running one.</summary>
        public string? Host { get; init; }
        public string? Ffmpeg { get; init; }
        public TimeSpan Timeout { get; init; } = TimeSpan.FromHours(3);
    }

    /// <summary>Checks a story, writes its command script and audio cues, films it in a window of its size and encodes it.</summary>
    public static class StoryMaker
    {
        public static string Slug(string text)
        {
            var slug = Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            if (slug.Length == 0)
            {
                return "story";
            }
            return slug;
        }

        /// <summary>Makes the story; returns the MP4 (null for a script only), or the frames folder for a preview.</summary>
        public static string? Make(JsonObject story, StoryWorkspace workspace, StoryMakeOptions options, Action<string>? log = null)
        {
            log ??= Console.WriteLine;
            var problems = StoryChecker.Validate(story, workspace);
            if (problems.Count > 0)
            {
                throw new InvalidDataException("The story has problems:\n  " + string.Join("\n  ", problems));
            }
            var suffix = "";
            if (options.Draft)
            {
                suffix = "-draft";
            }
            if (options.Preview)
            {
                suffix = "-preview";
            }
            var framesDir = options.Takes ?? workspace.InRoot(Path.Combine("Artifacts", "Stories", Slug(Str(story.Get("title")) ?? "story") + suffix));
            framesDir = Path.GetFullPath(framesDir);
            var scriptPath = Path.Combine(framesDir, "script.json");
            var size = Point(story.Get("size"));
            var renderWidth = (int)size[0];
            var renderHeight = (int)size[1];
            if (options.Draft)
            {
                renderWidth /= 2;
                renderHeight /= 2;
            }
            if (options.Preview)
            {
                renderWidth = (int)size[0] / 4;
                renderHeight = (int)size[1] / 4;
            }
            var ffmpeg = options.Ffmpeg ?? StoryEncoder.FindFfmpeg();

            if (!options.EncodeOnly)
            {
                Directory.CreateDirectory(framesDir);
                if (options.Takes == null)
                {
                    foreach (var old in Directory.GetDirectories(framesDir).Where(d => Regex.IsMatch(Path.GetFileName(d), "^[0-9][0-9]$")))
                    {
                        Directory.Delete(old, true);
                    }
                }
                var titles = StoryScript.RenderTitles(story, Path.Combine(framesDir, "titles"), workspace);
                var commands = StoryScript.Build(story, framesDir, titles, workspace, ffmpeg);
                File.WriteAllText(scriptPath, commands.ToJsonString(Indented));
                File.WriteAllText(Path.Combine(framesDir, "audio.json"), StoryAudio.Cues(story, workspace).ToJsonString(Indented));
                log($"Script: {Path.GetRelativePath(workspace.Root, scriptPath)}");
                if (options.ScriptOnly)
                {
                    return null;
                }
                Render(renderWidth, renderHeight, scriptPath, workspace, options, log);
            }
            if (options.Preview)
            {
                return framesDir;
            }
            if (ffmpeg == null)
            {
                throw new FileNotFoundException("No ffmpeg: install it (brew install ffmpeg), pass --ffmpeg or set FFMPEG.");
            }
            var reserved = options.Out == null;
            var outPath = options.Out ?? ReserveReel(workspace, Str(story.Get("situation")) ?? Str(story.Get("title")) ?? "Story");
            try
            {
                StoryEncoder.Encode(story, framesDir, outPath, ffmpeg, workspace, log);
            }
            catch
            {
                if (reserved)
                {
                    File.Delete(outPath);
                }
                throw;
            }
            return outPath;
        }

        /// <summary>The app filming the story: the host given, else the running app's own dll.</summary>
        private static (string File, List<string> Args) HostCommand(StoryMakeOptions options)
        {
            var host = options.Host;
            if (host == null)
            {
                var entry = System.Reflection.Assembly.GetEntryAssembly()?.Location;
                if (string.IsNullOrEmpty(entry))
                {
                    throw new InvalidOperationException("No app to film the story with: pass a host.");
                }
                host = entry;
            }
            if (host.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                return ("dotnet", [host]);
            }
            return (host, []);
        }

        private static void Render(int width, int height, string scriptPath, StoryWorkspace workspace, StoryMakeOptions options, Action<string> log)
        {
            var (file, args) = HostCommand(options);
            args.AddRange(["--window-size", $"{width}x{height}", "--mute", "--command-file", scriptPath]);
            if (OperatingSystem.IsMacOS() && File.Exists("/usr/bin/caffeinate"))
            {
                // macOS stops drawing a window once the display sleeps (or the window is hidden), and a take waits for
                // its frames: keep the display and the Mac awake until the app quits.
                args.InsertRange(0, ["-dims", file]);
                file = "/usr/bin/caffeinate";
            }
            if (OperatingSystem.IsLinux() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
                && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            {
                args.InsertRange(0, ["-a", "-s", $"-screen 0 {width}x{height}x24", file]);
                file = "xvfb-run";
            }
            var start = new ProcessStartInfo(file)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = workspace.Root,
            };
            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }
            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MANA_STORY_SOFTWARE") == "1"
                && File.Exists("/usr/share/vulkan/icd.d/lvp_icd.json"))
            {
                start.Environment["VK_ICD_FILENAMES"] = "/usr/share/vulkan/icd.d/lvp_icd.json";
            }
            var logPath = Path.ChangeExtension(scriptPath, ".log");
            log($"Rendering at {width}x{height}; log in {Path.GetRelativePath(workspace.Root, logPath)}");
            var clock = Stopwatch.StartNew();
            using (var writer = new StreamWriter(logPath))
            using (var process = Process.Start(start) ?? throw new IOException($"Could not start {file}."))
            {
                var gate = new object();
                void Write(string? line)
                {
                    if (line != null)
                    {
                        lock (gate)
                        {
                            writer.WriteLine(line);
                        }
                    }
                }
                process.OutputDataReceived += (_, e) => Write(e.Data);
                process.ErrorDataReceived += (_, e) => Write(e.Data);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit(options.Timeout))
                {
                    process.Kill(true);
                    throw new TimeoutException($"The render took over {options.Timeout.TotalMinutes:0} minutes; see {logPath}");
                }
                process.WaitForExit();
                log($"Rendered in {clock.Elapsed.TotalSeconds:0}s (exit {process.ExitCode})");
                writer.Flush();
                if (process.ExitCode != 0)
                {
                    throw new IOException($"The editor failed; see {logPath}");
                }
            }
            foreach (var line in File.ReadLines(logPath)
                .Where(l => l.Contains("Command file") && (l.Contains("failed", StringComparison.OrdinalIgnoreCase) || l.Contains("error", StringComparison.OrdinalIgnoreCase)))
                .Take(10))
            {
                log(line);
            }
        }

        /// <summary>Reserves a new take, even when two encodes finish together.</summary>
        public static string ReserveReel(StoryWorkspace workspace, string title)
        {
            var situation = Regex.Replace(title, @"[^\w-]+", "_").Trim('_');
            if (situation.Length == 0)
            {
                situation = "Story";
            }
            var folder = workspace.InRoot(Path.Combine("Artifacts", "Reels", $"{situation}_{DateTime.Today:yyyy-MM-dd}"));
            Directory.CreateDirectory(folder);
            var numbers = Directory.GetFiles(folder, "Reel_*.mp4")
                .Select(p => Regex.Match(Path.GetFileName(p), @"^Reel_(\d+)\.mp4$"))
                .Where(m => m.Success)
                .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
                .ToList();
            var take = numbers.DefaultIfEmpty(0).Max() + 1;
            while (true)
            {
                var path = Path.Combine(folder, $"Reel_{take:00}.mp4");
                try
                {
                    using (new FileStream(path, FileMode.CreateNew))
                    {
                    }
                    return path;
                }
                catch (IOException) when (File.Exists(path))
                {
                    take++;
                }
            }
        }

        /// <summary>Paths of a few frames from each rendered shot -- its start, middle and end -- in shot order.</summary>
        public static List<List<string>> PreviewFrames(string framesDir, JsonObject story, int perShot = 3)
        {
            var picked = new List<List<string>>();
            var count = (story.Get("shots") as JsonArray)?.Count ?? 0;
            for (var index = 0; index < count; index++)
            {
                var folder = Path.Combine(framesDir, $"{index + 1:00}");
                var frames = new List<string>();
                if (Directory.Exists(folder))
                {
                    frames = Directory.GetFiles(folder, "*.jpg").Order(StringComparer.Ordinal).ToList();
                }
                if (frames.Count == 0)
                {
                    picked.Add([]);
                    continue;
                }
                var step = Math.Max(1, (frames.Count - 1) / Math.Max(1, perShot - 1));
                picked.Add(Enumerable.Range(0, perShot).Select(i => frames[Math.Min(frames.Count - 1, i * step)]).ToList());
            }
            return picked;
        }

        /// <summary>The story cut down to some of its shots (1-based, "3" or "2,4"), titled apart so its takes and reel do
        /// not land on the whole story's.</summary>
        public static JsonObject OnlyShots(JsonObject story, string wanted)
        {
            List<int> numbers;
            try
            {
                numbers = wanted.Split(',').Select(n => int.Parse(n.Trim(), CultureInfo.InvariantCulture)).ToList();
            }
            catch (FormatException)
            {
                throw new ArgumentException("--shot takes shot numbers, e.g. 3 or 2,4.");
            }
            var shots = Objects(story.Get("shots")).ToList();
            if (numbers.Any(n => n < 1 || n > shots.Count))
            {
                throw new ArgumentException($"--shot: the story has shots 1 to {shots.Count}.");
            }
            var cut = Clone(story);
            cut["shots"] = new JsonArray(numbers.Select(n => (JsonNode?)CarriedSet(shots, n - 1)).ToArray());
            var suffix = " shot " + string.Join("+", numbers);
            cut["title"] = (Str(story.Get("title")) ?? "story") + suffix;
            if (Truthy(story.Get("situation")))
            {
                cut["situation"] = Str(story.Get("situation")) + suffix;
            }
            return cut;
        }

        /// <summary>A shot that builds on the ones before it (same level, no "clear") with their set added, so it stands alone.</summary>
        public static JsonObject CarriedSet(List<JsonObject> shots, int index)
        {
            var shot = Clone(shots[index]);
            string? Key(JsonObject item) => Str(item.Get("name")) ?? Str(item.Get("characterId"));
            var names = Objects(shot.Get("set")).Select(Key).ToHashSet();
            var carried = new List<JsonObject>();
            var back = index;
            while (back > 0 && !Truthy(shots[back].Get("clear")) && Str(shots[back - 1].Get("level")) == Str(shot.Get("level")))
            {
                back--;
                foreach (var item in Objects(shots[back].Get("set")))
                {
                    var name = Key(item);
                    if (names.Add(name))
                    {
                        carried.Add(Clone(item));
                    }
                }
            }
            if (carried.Count > 0)
            {
                var set = new JsonArray(carried.Select(c => (JsonNode?)c).ToArray());
                foreach (var item in Objects(shot.Get("set")))
                {
                    set.Add(Clone(item));
                }
                shot["set"] = set;
                shot["clear"] = true;
            }
            return shot;
        }
    }
}
