using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mana.Code.Content;
using ManaCore.Assets;
using ManaCore.Audio;
using ManaEditor.Code.Assets;

namespace ManaEditor.Code.Stories
{
    /// <summary>A command script made from a story by <c>story.py --script-only</c>, ready for the editor to run.</summary>
    /// <param name="Shots">The story's shot numbers, in the order the script films them.</param>
    public sealed record StoryPreviewScript(string StoryPath, string ScriptPath, int Fps, IReadOnlyList<int> Shots, JsonObject? Audio);

    /// <summary>
    /// Plays a story, or one shot of it, live in the editor's viewport: the story compiler writes the same command
    /// script a render runs, and the editor runs it paced to real time with the lines, sounds and music playing.
    /// The panel asks (<see cref="Request"/>); the editor takes the script once it is made, runs it and reports
    /// each shot's start and end here.
    /// </summary>
    public sealed class StoryPreview
    {
        private readonly object _gate = new();
        private readonly Stopwatch _shotClock = new();
        private readonly List<IManaAudioVoice> _voices = new();
        private readonly Dictionary<string, Task<ManaAudioClip>> _clips = new(StringComparer.OrdinalIgnoreCase);
        private StoryPreviewScript? _pending;
        private StoryPreviewScript? _playing;
        private IManaAudio? _audio;
        private List<(double At, string Path, float Volume)> _cues = new();
        private int _nextCue;
        private int _shotIndex = -1;
        private bool _clearRequested;
        private int _played;

        public string Status { get; private set; } = "Pick a story, then preview a shot or the whole story.";
        public bool IsPreparing { get; private set; }
        public bool IsPlaying => _playing != null;
        public bool StopRequested { get; private set; }
        public string? PlayingStory => _playing?.StoryPath;

        /// <summary>The story last asked for, so the panel can show it (a script command can ask too).</summary>
        public string? RequestedStory { get; private set; }

        /// <summary>The story's number for the shot being filmed, or 0 between shots.</summary>
        public int PlayingShot
        {
            get
            {
                if (_playing == null || _shotIndex < 0 || _shotIndex >= _playing.Shots.Count)
                {
                    return 0;
                }
                return _playing.Shots[_shotIndex];
            }
        }

        /// <summary>Seconds into the shot being filmed.</summary>
        public double ShotSeconds => _shotClock.Elapsed.TotalSeconds;

        /// <summary>Makes the script for a story (one shot when <paramref name="shot"/> is given) in the background.</summary>
        public void Request(StoryTimeline story, int? shot)
        {
            if (IsPreparing || IsPlaying)
            {
                return;
            }
            IsPreparing = true;
            StopRequested = false;
            RequestedStory = story.Path;
            var what = story.Title;
            if (shot != null)
            {
                what = $"{story.Title}, shot {shot}";
            }
            Status = $"Compiling {what}…";
            var contentRoot = ManaContentLibrary.Root;
            _ = Task.Run(() =>
            {
                try
                {
                    var script = Compile(story, shot, contentRoot);
                    lock (_gate)
                    {
                        _pending = script;
                    }
                    Status = $"Playing {what}…";
                }
                catch (Exception exception)
                {
                    Status = exception.Message;
                }
                finally
                {
                    IsPreparing = false;
                }
            });
        }

        /// <summary>Stops the preview at its next frame.</summary>
        public void Stop()
        {
            if (IsPlaying)
            {
                StopRequested = true;
            }
        }

        /// <summary>The script made by <see cref="Request"/>, once; null until there is one.</summary>
        public StoryPreviewScript? TakeScript()
        {
            lock (_gate)
            {
                var script = _pending;
                _pending = null;
                return script;
            }
        }

        public void Refuse(string reason) => Status = reason;

        /// <summary>Asks the editor to take the last preview's props off the stage.</summary>
        public void ClearStage()
        {
            if (!IsPlaying)
            {
                _clearRequested = true;
                Status = "Stage cleared.";
            }
        }

        public bool TakeClearRequest()
        {
            var wanted = _clearRequested;
            _clearRequested = false;
            return wanted;
        }

        /// <summary>The editor has started running <paramref name="script"/>: its sounds start loading now.</summary>
        public void Begin(StoryPreviewScript script, IManaAudio? audio)
        {
            _playing = script;
            _audio = audio;
            _shotIndex = -1;
            _shotClock.Reset();
            if (audio is { IsAvailable: true } && script.Audio is { } cues)
            {
                foreach (var path in AudioPaths(cues).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    _clips[path] = audio.LoadClipAsync(path);
                }
            }
        }

        /// <summary>A shot's recording held (its folder named): the next <see cref="ShotStarted"/> films it.</summary>
        public void ShotHeld(string folder)
        {
            if (int.TryParse(System.IO.Path.GetFileName(folder.TrimEnd('/', '\\')), out var number))
            {
                _shotIndex = number - 1;
            }
            _shotClock.Reset();
        }

        public void ShotStarted()
        {
            _shotClock.Restart();
            _cues = new();
            _nextCue = 0;
            if (_playing?.Audio is not { } cues || _shotIndex < 0)
            {
                return;
            }
            if (_shotIndex == 0 && cues["music"] is JsonObject music)
            {
                PlayNow(music["path"]?.GetValue<string>(), (float)(music["volume"]?.GetValue<double>() ?? 0.6), loop: true);
            }
            if (cues["shots"] is JsonArray shots && _shotIndex < shots.Count && shots[_shotIndex] is JsonArray sounds)
            {
                foreach (var sound in sounds)
                {
                    if (sound?["path"]?.GetValue<string>() is { } path)
                    {
                        _cues.Add((sound["at"]?.GetValue<double>() ?? 0, path, (float)(sound["volume"]?.GetValue<double>() ?? 1)));
                    }
                }
                _cues.Sort((a, b) => a.At.CompareTo(b.At));
            }
        }

        public void ShotEnded()
        {
            if (_cues.Count > 0)
            {
                ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"Story preview: shot {PlayingShot} played {_played} of {_cues.Count} sounds");
            }
            _played = 0;
            _shotClock.Reset();
            _cues = new();
        }

        /// <summary>Each frame while playing: plays the sounds that are due.</summary>
        public void Update()
        {
            if (!_shotClock.IsRunning)
            {
                return;
            }
            var now = _shotClock.Elapsed.TotalSeconds;
            while (_nextCue < _cues.Count && _cues[_nextCue].At <= now)
            {
                var cue = _cues[_nextCue];
                PlayNow(cue.Path, cue.Volume, loop: false);
                _nextCue++;
            }
        }

        /// <summary>The script has run out or was stopped: everything still sounding stops.</summary>
        public void End(bool stopped)
        {
            foreach (var voice in _voices)
            {
                voice.Stop();
            }
            _voices.Clear();
            _clips.Clear();
            _cues = new();
            _shotClock.Reset();
            _playing = null;
            _shotIndex = -1;
            StopRequested = false;
            if (stopped)
            {
                Status = "Stopped.";
            }
            else
            {
                Status = "Done. Clear the stage to take the story's props away.";
            }
        }

        private void PlayNow(string? path, float volume, bool loop)
        {
            if (_audio == null || Clip(path) is not { } clip)
            {
                return;
            }
            var options = new ManaAudioPlayOptions { Volume = volume };
            if (loop)
            {
                options = new ManaAudioPlayOptions { Volume = volume, Loop = true, Bus = ManaAudioBus.Music };
            }
            _voices.Add(_audio.Play(clip, options));
            if (!loop)
            {
                _played++;
            }
            _voices.RemoveAll(voice => !voice.IsPlaying);
        }

        private ManaAudioClip? Clip(string? path)
        {
            if (path != null && _clips.TryGetValue(path, out var load) && load.IsCompletedSuccessfully)
            {
                return load.Result;
            }
            return null;
        }

        private static IEnumerable<string> AudioPaths(JsonObject cues)
        {
            if (cues["music"]?["path"]?.GetValue<string>() is { } music)
            {
                yield return music;
            }
            foreach (var shot in cues["shots"]?.AsArray() ?? [])
            {
                foreach (var sound in shot?.AsArray() ?? [])
                {
                    if (sound?["path"]?.GetValue<string>() is { } path)
                    {
                        yield return path;
                    }
                }
            }
        }

        // ----- compiling -----------------------------------------------------------------------------------------

        private static StoryPreviewScript Compile(StoryTimeline timeline, int? shot, string contentRoot)
        {
            var root = Environment.CurrentDirectory;
            var compiler = System.IO.Path.Combine(ManaProjectFolder.Resolve("Tools"), "Stories", "story.py");
            if (!File.Exists(compiler))
            {
                throw new FileNotFoundException($"No story compiler at {compiler}.");
            }
            var slug = System.Text.RegularExpressions.Regex.Replace(System.IO.Path.GetFileNameWithoutExtension(timeline.Path), @"[^\w-]+", "_");
            var takes = System.IO.Path.Combine(root, "Artifacts", "Automation", "StoryPreview", slug);
            Directory.CreateDirectory(takes);
            var story = JsonNode.Parse(File.ReadAllText(timeline.Path))!.AsObject();
            Resolve(story, timeline.Path, contentRoot, root);
            var source = System.IO.Path.Combine(takes, "Story.json");
            File.WriteAllText(source, story.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            var python = "python3";
            if (OperatingSystem.IsWindows())
            {
                python = "python";
            }
            var start = new ProcessStartInfo(python)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                WorkingDirectory = root,
            };
            start.ArgumentList.Add(compiler);
            start.ArgumentList.Add(source);
            start.ArgumentList.Add("--script-only");
            if (shot != null)
            {
                start.ArgumentList.Add("--shot");
                start.ArgumentList.Add(shot.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            start.Environment["MANA_STORY_ROOT"] = root;
            start.Environment["MANA_STORY_TAKES"] = takes;
            using var process = Process.Start(start) ?? throw new IOException("Could not start the story compiler (is Python installed?).");
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                var message = (errors.Result + output.Result).Trim();
                if (message.Length > 400)
                {
                    message = message[^400..];
                }
                throw new InvalidDataException($"The story compiler failed: {message}");
            }

            var script = System.IO.Path.Combine(takes, "script.json");
            JsonObject? audio = null;
            var cues = System.IO.Path.Combine(takes, "audio.json");
            if (File.Exists(cues))
            {
                audio = JsonNode.Parse(File.ReadAllText(cues))?.AsObject();
            }
            IReadOnlyList<int> shots = Enumerable.Range(1, timeline.Shots.Count).ToList();
            if (shot != null)
            {
                shots = [shot.Value];
            }
            return new StoryPreviewScript(timeline.Path, script, timeline.Fps, shots, audio);
        }

        /// <summary>Characters by id to their prefab, and recorded lines to their files -- what the story compiler
        /// expects, as a game's reel command fills them in.</summary>
        internal static void Resolve(JsonObject story, string storyPath, string contentRoot, string root)
        {
            var profiles = new Dictionary<string, ManaCharacterProfile>(StringComparer.OrdinalIgnoreCase);
            foreach (var mount in ManaContentMounts.For(contentRoot))
            {
                foreach (var profile in ManaCharacterProfile.ReadAll(mount.Root))
                {
                    profiles.TryAdd(profile.Id, profile);
                }
            }
            // A story's recordings are named from its own content folder (the one holding Stories/).
            var content = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(storyPath))) ?? root;
            foreach (var shot in story["shots"]?.AsArray() ?? [])
            {
                foreach (var item in (shot?["set"]?.AsArray() ?? []).Concat(shot?["actions"]?.AsArray() ?? []))
                {
                    if (item is not JsonObject entry || entry["characterId"]?.GetValue<string>() is not { } id)
                    {
                        continue;
                    }
                    if (!profiles.TryGetValue(id, out var profile))
                    {
                        throw new InvalidDataException($"No character '{id}' in any Characters folder.");
                    }
                    entry["name"] = profile.Id;
                    if (entry["type"] == null || entry["type"]!.GetValue<string>() == "place")
                    {
                        entry["asset"] = profile.Prefab;
                    }
                    if (entry["dialogue"] is JsonObject clip && clip["file"]?.GetValue<string>() is { } file)
                    {
                        var full = System.IO.Path.Combine(content, file);
                        entry["path"] = System.IO.Path.GetRelativePath(root, full).Replace('\\', '/');
                        entry["volume"] ??= clip["volume"]?.DeepClone() ?? 1;
                    }
                }
            }
        }
    }
}
