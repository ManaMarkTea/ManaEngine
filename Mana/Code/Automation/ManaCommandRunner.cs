using ManaCore.Loading;
using Mana.Code.Nodes;
using ManaCore.Diagnostics;
using ManaCore.Graphics;

namespace Mana.Code.Automation
{
    /// <summary>What a command tells the runner to do once it has run.</summary>
    public enum ManaCommandFlow
    {
        /// <summary>Done; run the next command this frame.</summary>
        Next,

        /// <summary>Done; run the next command on the next frame.</summary>
        Pause,

        /// <summary>Not finished; run this same command again next frame.</summary>
        Retry
    }

    public delegate ManaCommandFlow ManaCommandHandler(ManaCommand command, ManaCommandRunner runner);

    /// <summary>
    /// Drives an app from a <c>--command-file</c> JSON script instead of interactive input: move the camera,
    /// screenshot, quit. The commands every app can do live here; an app adds the ones only it can do with
    /// <see cref="Register(string, ManaCommandHandler)"/> (the voxel editor's open_level, painting grid maps, and so on).
    /// <para>
    /// One command is "in flight" at a time; <see cref="Tick"/> is called once per rendered, past-loading frame.
    /// </para>
    /// </summary>
    public sealed partial class ManaCommandRunner
    {
        [System.Text.RegularExpressions.GeneratedRegex(@"-?\d+")]
        private static partial System.Text.RegularExpressions.Regex Numbers();

        private readonly Dictionary<string, ManaCommandHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);
        private readonly System.Diagnostics.Stopwatch _profileClock = new();
        private readonly List<ManaCommand> _commands;
        private readonly Func<string, bool, Task>? _captureFrame;
        private readonly Action<string>? _dumpEnvironment;

        private int _index;
        private readonly System.Diagnostics.Stopwatch _paceClock = System.Diagnostics.Stopwatch.StartNew();
        private double _paceAhead;
        private int _waitFramesRemaining;
        // Seconds since the script's first step, and the moment a wait holds it until.
        private readonly System.Diagnostics.Stopwatch _scriptClock = new();
        private double _waitUntil;
        private bool _profileHolds;
        // About when the profile under way ends; only for telling the time left.
        private double _profileUntil;
        private Task? _pendingScreenshot;
        private bool _labelInPicture;
        private ManaPawnTrace? _pawnTrace;

        // record .. stop_record: every frame saved as <folder>/00000.jpg.. at a fixed step, for ffmpeg to join.
        private string? _recordFolder;
        private bool _recordClean;
        private bool _recordPaused;
        private int _recordFrame;
        // record's settle: the scene is moved on a step, held still until nothing is loading, then filmed.
        private bool _recordSettles;
        private double _recordStep;
        private bool _recordPosed;
        private bool _recordStops;
        private int _settledFrames;
        private int _settleTimeouts;
        // Frames of the take something loaded for, each a possible change in the picture; none after a full rehearsal.
        private int _settleLoads;
        private bool _settleLoaded;
        // rehearse: the pose the camera is at, -1 before the first.
        private int _rehearsedPose = -1;
        private readonly System.Diagnostics.Stopwatch _settleClock = new();
        // Frames drawn with nothing loading before one is filmed: what was just built has reached the GPU by then.
        private const int SettledFramesNeeded = 3;
        private const double SettleTimeoutSeconds = 20.0;
        private readonly List<Task> _recordTasks = new();

        // Glides under way (move_camera or sky with frames): each steps once a frame with an eased 0..1, and the
        // script holds until the blocking ones finish; background ones run on alongside what follows.
        private readonly List<(Action<float> Apply, int Frames, bool Blocking)> _glides = new();
        private readonly List<int> _glideSteps = new();
        // Extra views a script made, by name.
        private readonly Dictionary<string, ManaView> _views = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="commandFilePath">Path to the JSON command script to load.</param>
        /// <param name="context">The application context used to execute commands.</param>
        /// <param name="captureFrame">Saves the next frame to a path (path, without the UI); null where the backend cannot.</param>
        /// <param name="dumpEnvironment">Saves the reflection cube's faces; null where the backend cannot.</param>
        public ManaCommandRunner(
            string commandFilePath,
            ManaContext context,
            Func<string, bool, Task>? captureFrame = null,
            Action<string>? dumpEnvironment = null)
        {
            Context = context;
            _captureFrame = captureFrame;
            _dumpEnvironment = dumpEnvironment;
            _commands = ManaCommandFile.Load(commandFilePath);
            RegisterBuiltIns();
        }

        public ManaContext Context { get; }

        /// <summary>When set, the script steps at most once per this many real seconds: a script written for a
        /// 30 fps recording plays at its own speed in a live preview on a faster display.</summary>
        public double? PaceSeconds { get; set; }

        /// <summary>Every command has run and no glide is under way.</summary>
        public bool IsFinished => _index >= _commands.Count && _glides.Count == 0 && _waitFramesRemaining == 0 && !ManaProfileRun.Running;

        /// <summary>What the script says it is doing ("describe"), for whoever is watching.</summary>
        public string Description { get; private set; } = string.Empty;

        /// <summary>A picture is being taken or a film recorded: nothing about the script belongs in it.</summary>
        public bool IsCapturing => (_pendingScreenshot != null && !_labelInPicture) || _recordFolder != null;

        /// <summary>About how long the script has to go, from the waits, glides and profiles still to come; what commands do in between is not counted.</summary>
        public double SecondsLeft
        {
            get
            {
                const double FrameSeconds = 1.0 / 60.0;
                var left = Math.Max(0.0, Math.Max(_waitUntil, _profileUntil) - _scriptClock.Elapsed.TotalSeconds) + _waitFramesRemaining * FrameSeconds;
                for (var i = _index; i < _commands.Count; i++)
                {
                    var command = _commands[i];
                    var holds = command.Type.ToLowerInvariant() is "wait" or "move_camera" or "profile_report";
                    if (holds && command.Until is { } until)
                    {
                        left = Math.Max(left, until - _scriptClock.Elapsed.TotalSeconds);
                    }
                    else if (holds && !command.Background)
                    {
                        left += Math.Max(0.0, command.Seconds) + Math.Max(0, command.Frames) * FrameSeconds;
                    }
                }
                return left;
            }
        }

        /// <summary>Runs one command at once, outside the script (a preview's clean-up).</summary>
        public void Run(ManaCommand command)
        {
            if (_handlers.TryGetValue(command.Type, out var handler))
            {
                handler(command, this);
            }
        }

        /// <summary>Adds (or replaces) a command by its <c>type</c> name.</summary>
        public ManaCommandRunner Register(string type, ManaCommandHandler handler)
        {
            _handlers[type] = handler;
            return this;
        }

        /// <summary>Registers a command that does its work and moves on.</summary>
        public ManaCommandRunner Register(string type, Action<ManaCommand> action)
        {
            return Register(type, (command, _) =>
            {
                action(command);
                return ManaCommandFlow.Next;
            });
        }

        public void Tick()
        {
            _pawnTrace?.Capture();
            if (PaceSeconds is { } pace)
            {
                _paceAhead += _paceClock.Elapsed.TotalSeconds;
                _paceClock.Restart();
                if (_paceAhead < pace)
                {
                    return;
                }
                // Steps one at a time; a long hitch drops the backlog rather than racing to catch up.
                _paceAhead = Math.Min(_paceAhead - pace, pace);
            }
            if (_recordPosed)
            {
                FilmSettledFrame();
                return;
            }
            if (_recordSettles && _recordFolder != null && !_recordPaused)
            {
                _recordPosed = true;
                _settledFrames = 0;
                _settleLoaded = false;
                _settleClock.Restart();
                ManaFilmWait.Take();
                ManaTime.FixedFrameSeconds = 0.0;
            }
            else if (!CaptureRecordedFrame())
            {
                // No frame was drawn for the last capture (a hidden or covered window draws nothing): hold the script
                // until one is, or the take would run on without its frames.
                return;
            }
            if (_recordFolder == null && _recordTasks.Count > 0)
            {
                // Stopped: hold until the last frames are written (their readback needs this thread's polling).
                _recordTasks.RemoveAll(task => task.IsCompleted);
                if (_recordTasks.Count > 0)
                {
                    return;
                }
                ManaLog.WriteDiagnostic($"Command file: recorded {_recordFrame} frames");
            }

            if (StepGlides())
            {
                return;
            }

            _scriptClock.Start();
            if (ManaProfileRun.Running && _profileHolds)
            {
                return;
            }

            if (_scriptClock.Elapsed.TotalSeconds < _waitUntil)
            {
                return;
            }

            if (_waitFramesRemaining > 0)
            {
                _waitFramesRemaining--;
                return;
            }

            if (_pendingScreenshot != null)
            {
                if (!_pendingScreenshot.IsCompleted)
                {
                    return;
                }

                if (_pendingScreenshot.Exception != null)
                {
                    var error = _pendingScreenshot.Exception.InnerException?.Message
                        ?? _pendingScreenshot.Exception.Message;
                    ManaLog.WriteDiagnostic($"Command file: screenshot failed: {error}");
                }

                _pendingScreenshot = null;
                Mana.Code.UI.ManaEditorGizmos.FullWindowView = false;
                _index++;
            }

            while (_index < _commands.Count)
            {
                var command = _commands[_index];
                if (!_handlers.TryGetValue(command.Type, out var handler))
                {
                    ManaLog.WriteDiagnostic($"Command file: unknown command type '{command.Type}', skipping.");
                    _index++;
                    continue;
                }

                var flow = handler(command, this);
                if (_pendingScreenshot == null && flow != ManaCommandFlow.Retry)
                {
                    _index++;
                }

                // A screenshot in flight keeps its index; the check above steps past it when the capture ends.
                if (flow != ManaCommandFlow.Next)
                {
                    return;
                }
            }
        }

        // ----- helpers for commands -----------------------------------------------------------------

        public static string RequirePath(ManaCommand command)
        {
            if (string.IsNullOrWhiteSpace(command.Path))
            {
                throw new InvalidDataException($"Command file: '{command.Type}' is missing its required 'path'.");
            }

            return command.Path;
        }

        /// <summary>The named node in any scene (an opened level loads into a scene of its own); "A/B" is B under A.</summary>
        public ManaSceneNode? FindNode(string? name)
        {
            return string.IsNullOrEmpty(name)
                ? null
                : Context.World.Scenes.Select(scene => FindNode(scene.Children, name)).FirstOrDefault(found => found != null);
        }

        public static ManaSceneNode? FindNode(IEnumerable<ManaSceneNode> nodes, string name)
        {
            // "Red Lamp/Bulb": the Bulb under Red Lamp, where every lamp has one.
            var slash = name.IndexOf('/');
            if (slash > 0)
            {
                return FindNode(nodes, name[..slash]) is { } parent ? FindNode(parent.Children, name[(slash + 1)..]) : null;
            }

            foreach (var node in nodes)
            {
                // A component's hidden drawing child (a sprite's quad) shares names with real nodes and levels.
                if (node.DrawsParent)
                {
                    continue;
                }
                if (node.Name == name)
                {
                    return node;
                }

                if (FindNode(node.Children, name) is { } child)
                {
                    return child;
                }
            }

            return null;
        }

        public static IEnumerable<ManaSceneNode> Walk(ManaSceneNode root)
        {
            yield return root;
            foreach (var child in root.Children)
            {
                foreach (var descendant in Walk(child))
                {
                    yield return descendant;
                }
            }
        }

        /// <summary>Runs <paramref name="apply"/> over <paramref name="frames"/> frames with an eased 0..1.</summary>
        public void AddGlide(Action<float> apply, int frames, bool blocking)
        {
            _glides.Add((apply, frames, blocking));
            _glideSteps.Add(0);
        }

        /// <summary>
        /// Like <see cref="AddGlide"/>, but <paramref name="apply"/> gets the plain 0..1 share of the frames gone (a walk
        /// keeps an even pace) rather than the eased one.
        /// </summary>
        public void AddLinearGlide(Action<float> apply, int frames, bool blocking)
        {
            AddGlide(eased => apply(Uneased(eased)), frames, blocking);
        }

        // Undoes smoothstep (t * t * (3 - 2t)), which StepGlides applies: the inverse is 0.5 - sin(asin(1 - 2y) / 3).
        private static float Uneased(float eased)
        {
            var y = Math.Clamp(eased, 0.0f, 1.0f);
            return 0.5f - MathF.Sin(MathF.Asin(1.0f - 2.0f * y) / 3.0f);
        }

        // ----- the commands every app has -------------------------------------------------------------

        private void RegisterBuiltIns()
        {
            Register("audio_test", _ =>
            {
                var audio = Context.Audio;
                var voice = audio.Play(ManaAudio.ManaAudioDiagnostics.TestTone);
                ManaLog.WriteDiagnostic($"Command file: audio available {audio.IsAvailable}, unlocked {audio.IsUnlocked}, volume {audio.MasterVolume}, tone playing {voice.IsPlaying}");
            });
            Register("audio_status", _ =>
            {
                var sources = Context.World.Scenes.SelectMany(scene => scene.Children).SelectMany(Walk)
                    .SelectMany(node => node.Components).OfType<Mana.Code.Components.ManaAudioSourceComponent>().ToList();
                ManaLog.WriteDiagnostic($"Command file: audio sources {sources.Count}, playing {sources.Count(source => source.Voice?.IsPlaying == true)}, load errors {sources.Count(source => source.LoadError != null)}, master volume {Context.Audio.MasterVolume}");
                foreach (var sound in Context.Audio.Playing())
                {
                    ManaLog.WriteDiagnostic($"Command file: sound {UI.ManaUi.ManaSoundOverlay.Title(sound)}, {sound.Loudness * 100.0f:0.00} % loud, {sound.Seconds:0.0} of {sound.Duration:0.0} s, {UI.ManaUi.ManaSoundOverlay.Place(sound)}");
                }
                foreach (var source in sources.Where(source => source.LoadError != null))
                    ManaLog.WriteDiagnostic($"Command file: audio error {source.Owner.Name}: {source.LoadError}");
            });

            // Live managed memory after a full collection: what a level holds, comparable across GC modes and machines.
            Register("log_memory", command =>
            {
                var live = GC.GetTotalMemory(true);
                var info = GC.GetGCMemoryInfo();
                ManaLog.WriteDiagnostic($"Command file: memory {command.Name} live {live / 1048576} MB, heap {info.HeapSizeBytes / 1048576} MB, committed {info.TotalCommittedBytes / 1048576} MB, allocated {GC.GetTotalAllocatedBytes() / 1048576} MB");
            });

            // The fields holding the most managed memory, value of them (40), each with its megabytes and objects.
            Register("memory_report", command =>
            {
                foreach (var holder in ManaMemoryCensus.Take(Context).Take((int)(command.Value ?? 40)))
                {
                    ManaLog.WriteDiagnostic($"Command file: held {holder.Bytes / 1048576.0:0.0} MB in {holder.Objects} by {holder.Field}");
                }
            });

            // Which nodes' meshes hold the most, value of them (30): nodes named alike but for numbers counted together,
            // each mesh once however many nodes draw it.
            Register("mesh_memory_report", command =>
            {
                var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
                var owners = Context.World.Scenes.SelectMany(scene => scene.Children).SelectMany(Walk)
                    .SelectMany(node => node.Components.OfType<global::Mana.MeshRendererComponent>().Select(renderer => (Name: Numbers().Replace(node.Name, "#"), Data: renderer.Mesh?.CpuData)))
                    .Where(entry => entry.Data != null && seen.Add(entry.Data))
                    .GroupBy(entry => entry.Name)
                    .Select(group => (Name: group.Key, Meshes: group.Count(), Vertices: group.Sum(entry => (long)entry.Data!.Positions.Length), Indexes: group.Sum(entry => (long)entry.Data!.Indexes.Length),
                        Bytes: group.Sum(entry => entry.Data!.Positions.Length * 12L + entry.Data.Normals.Length * 12L + entry.Data.Colors.Length * 16L + entry.Data.Indexes.Length * 4L
                            + (entry.Data.TextureCoordinates0.Length + entry.Data.TextureCoordinates1.Length) * 8L)))
                    .OrderByDescending(owner => owner.Bytes);
                foreach (var owner in owners.Take((int)(command.Value ?? 30)))
                {
                    ManaLog.WriteDiagnostic($"Command file: meshes {owner.Bytes / 1048576.0:0.0} MB in {owner.Meshes} of '{owner.Name}', {owner.Vertices} vertices, {owner.Indexes / 3} triangles");
                }
            });

            Register("set_theme", command =>
            {
                if (!Enum.TryParse<ManaUI.UiThemeKind>(command.Name?.Replace("Windows 3.1", "Windows31", StringComparison.OrdinalIgnoreCase).Replace("Windows 11", "Windows11", StringComparison.OrdinalIgnoreCase), true, out var kind) || !Enum.IsDefined(kind))
                {
                    throw new InvalidDataException("Command file: 'set_theme' requires a theme name: Dark, Light, LCARS, Kenney, Windows31, Windows11 or MacOS.");
                }
                var root = Context.GameMode?.ManaUi?.Root
                    ?? throw new InvalidOperationException("Command file: 'set_theme' requires an active ManaUI root.");
                root.RequestTheme(kind);
            });

            Register("describe", command => Description = command.Name ?? string.Empty);

            Register("wait", (command, _) =>
            {
                _waitFramesRemaining = Math.Max(0, command.Frames);
                _waitUntil = command.Until ?? _scriptClock.Elapsed.TotalSeconds + Math.Max(0.0, command.Seconds);
                return ManaCommandFlow.Pause;
            });

            Register("move_camera", (command, _) =>
            {
                if (command.Fov is { } fov)
                {
                    Context.World.MainCamera.FieldOfViewDegrees = Math.Clamp(fov, 1.0f, 150.0f);
                }
                if (command.Frames > 0 && command.Position is { Length: 3 } && command.Target is { Length: 3 })
                {
                    StartCameraGlide(command);
                    return command.Background ? ManaCommandFlow.Next : ManaCommandFlow.Pause;
                }
                ApplyMoveCamera(command);
                return ManaCommandFlow.Next;
            });

            Register("view", command =>
            {
                // An extra camera in a rectangle of the window; visible false takes it away ("*" all of them).
                var name = command.Name ?? "view";
                var views = Context.World.Views;
                if (command.Visible == false)
                {
                    foreach (var key in _views.Keys.ToList())
                    {
                        if (name == "*" || string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                        {
                            views.Remove(_views[key]);
                            _views.Remove(key);
                        }
                    }
                    return;
                }
                if (!_views.TryGetValue(name, out var view))
                {
                    view = new ManaView();
                    _views[name] = view;
                    views.Add(view);
                }
                if (command.Rect is { Length: 4 } rect)
                {
                    view.Rect = new Vector4(rect[0], rect[1], rect[2], rect[3]);
                }
                if (command.Fov is { } fov)
                {
                    view.FieldOfViewDegrees = fov;
                }
                if (command.Position is { Length: 3 } eye && command.Target is { Length: 3 } target)
                {
                    view.LookAt(new Vector3(eye[0], eye[1], eye[2]), new Vector3(target[0], target[1], target[2]));
                }
                ManaLog.WriteDiagnostic($"Command file: view {name} at {view.Position}, rect {view.Rect}");
            });

            Register("teleport_player", command =>
            {
                // Straight to a spot while playing, to look at a stretch of a level without walking there.
                if (command.Position is { Length: 3 } spot && Context.World.GameState.Player is { } player)
                {
                    player.TeleportTo(new Vector3(spot[0], spot[1], spot[2]));
                }
            });

            Register("walk_player", command =>
            {
                // Walks the character to a spot as a click-to-move would, turning it to face the way -- to watch it move.
                if (command.Position is { Length: 3 } spot && Context.World.GameState.Player is { } walker)
                {
                    walker.WalkTo(new Vector3(spot[0], spot[1], spot[2]));
                }
            });

            Register("drive_player", command =>
            {
                // Movement keys held as a player would: [right, forward], name "run" or "jump"; no position lets go.
                if (Context.World.GameState.Player is { } driven)
                {
                    driven.HeldMove = null;
                    if (command.Position is { Length: >= 2 } keys)
                    {
                        driven.HeldMove = new Vector2(keys[0], keys[1]);
                    }
                    driven.HeldRun = command.Name?.Contains("run", StringComparison.OrdinalIgnoreCase) == true;
                    driven.HeldJump = command.Name?.Contains("jump", StringComparison.OrdinalIgnoreCase) == true;
                }
            });

            Register("change_character", command =>
            {
                // The player as another character, "pack|name" (kenney_mini-forest_1.0|character-archer).
                var wanted = ManaCharacterId.Parse(command.Name);
                if (Context.World.GameState.Player is { } changed)
                {
                    var done = changed.ChangeCharacter(wanted);
                    ManaLog.WriteDiagnostic($"Command file: character {changed.Character}, changed {done}");
                }
            });

            Register("trace_player", command =>
            {
                // Starts writing the character down every frame; with no path, stops and saves the CSV.
                if (_pawnTrace is { } running)
                {
                    running.Save();
                    ManaLog.WriteDiagnostic($"Command file: player traced to {running.Path}");
                    _pawnTrace = null;
                }
                if (command.Path is { } path && Context.World.GameState.Player is { } traced)
                {
                    _pawnTrace = new ManaPawnTrace(traced, path);
                }
            });

            Register("log_player", command =>
            {
                // Where the player is and whether it stands, for a scripted check of a level's footing.
                if (Context.World.GameState.Player is { } logged)
                {
                    ManaLog.WriteDiagnostic($"Command file: player {command.Name} at {logged.Body?.FootPosition ?? logged.Position}, grounded {logged.IsGrounded}");
                }
            });

            Register("debug_view", command =>
            {
                // A PBR debug view by name ("Light Count") or number; "Off" or no name goes back to the shaded picture.
                var names = ManaCore.Graphics.ManaIrradianceSettings.DebugModeNames;
                var mode = 0;
                if (!string.IsNullOrWhiteSpace(command.Name) && !int.TryParse(command.Name, out mode))
                {
                    mode = Array.FindIndex(names, name => string.Equals(name, command.Name, StringComparison.OrdinalIgnoreCase));
                }
                if (mode < 0 || mode >= names.Length)
                {
                    throw new InvalidDataException($"debug_view: '{command.Name}' is not one of {string.Join(", ", names)}.");
                }
                Context.World.IrradianceSettings.WebGpuDebugMode = mode;
            });

            // A finger for modes that draw their own touch controls: down/move/up with Count as its id, or tilt.
            Register("touch", command =>
            {
                var touch = Mana.Code.Input.ManaTouchInput.Shared;
                var name = command.Name ?? "";
                if (name == "clear")
                {
                    touch.Clear();
                    return;
                }
                var p = command.Position ?? throw new InvalidDataException("Command file: 'touch' needs a position.");
                if (name == "tilt")
                {
                    if (p.Length < 3)
                    {
                        throw new InvalidDataException("Command file: 'touch' tilt needs [x, y, z] gravity.");
                    }
                    touch.Gravity = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(p[0], p[1], p[2]));
                    return;
                }
                if (p.Length < 2)
                {
                    throw new InvalidDataException("Command file: 'touch' needs [x, y] shares of the window.");
                }
                var at = new System.Numerics.Vector2(p[0], p[1]);
                switch (name)
                {
                    case "down":
                        touch.Begin(command.Count, at);
                        break;
                    case "move":
                        touch.Move(command.Count, at);
                        break;
                    case "up":
                        touch.End(command.Count);
                        break;
                    default:
                        throw new InvalidDataException("Command file: 'touch' name is down, move, up, tilt or clear.");
                }
            });

            Register("wind", command =>
            {
                // position: [speed m/s, direction in degrees clockwise from -Z, gustiness 0..1]; any can be left off.
                var windSettings = Context.World.IrradianceSettings;
                if (command.Position is { Length: > 0 } windValues)
                {
                    windSettings.WindSpeed = windValues[0];
                    if (windValues.Length > 1)
                    {
                        windSettings.WindDirection = windValues[1];
                    }
                    if (windValues.Length > 2)
                    {
                        windSettings.Gustiness = windValues[2];
                    }
                }
            });

            Register("sky", (command, _) => ApplySky(command));

            Register("emission", command =>
            {
                // Emission on every mesh under the named node: colour from position, strength from frames/100.
                if (FindNode(command.Name) is { } glowing && command.Position is { Length: 3 } glow)
                {
                    foreach (var renderer in Walk(glowing).SelectMany(n => n.Components).OfType<global::Mana.MeshRendererComponent>())
                    {
                        renderer.Material.Emission.Value = new Vector4(glow[0], glow[1], glow[2], 1.0f);
                        renderer.Material.EmissionStrength = command.Frames / 100.0;
                    }
                }
            });

            Register("material", command =>
            {
                // An optional ZIP preset, then metallic/roughness (position x, y), on each mesh under the named node.
                if (FindNode(command.Name) is { } surfaced)
                {
                    foreach (var renderer in Walk(surfaced).SelectMany(n => n.Components).OfType<global::Mana.MeshRendererComponent>())
                    {
                        if (!string.IsNullOrWhiteSpace(command.Path))
                        {
                            Mana.Code.Materials.ManaMaterialLoaderZip.ApplyTo(renderer.DynamicMaterial, command.Path);
                        }
                        if (command.Position is { Length: >= 2 } surface)
                        {
                            renderer.Material.Metallic.Value = surface[0];
                            renderer.Material.Roughness.Value = surface[1];
                        }
                    }
                }
            });

            // The reflection cube's six faces as <path>.face0..5.png, after the next frame.
            Register("dump_environment", command => _dumpEnvironment?.Invoke(RequirePath(command)));

            Register("screenshot", (command, _) =>
            {
                if (_captureFrame == null)
                {
                    ManaLog.WriteDiagnostic(
                        "Command file: screenshot skipped, no WebGPU context (only the WebGPU backend supports it).");
                    return ManaCommandFlow.Next;
                }

                // A clean shot fills the window, so it is centred on the window, not the viewport the panels
                // leave: switched over, then a frame for the camera to re-project before the capture.
                if (command.Clean && !Mana.Code.UI.ManaEditorGizmos.FullWindowView)
                {
                    Mana.Code.UI.ManaEditorGizmos.FullWindowView = true;
                    return ManaCommandFlow.Retry;
                }
                _labelInPicture = command.Visible == true;
                _pendingScreenshot = _captureFrame(RequirePath(command), command.Clean);
                return ManaCommandFlow.Pause;
            });

            Register("record", command =>
            {
                // Path = folder (omit it while recording to just change clean); Frames = frames a second (30).
                if (command.Path != null)
                {
                    Directory.CreateDirectory(command.Path);
                    _recordFolder = command.Path;
                    _recordFrame = 0;
                    _recordStep = 1.0 / (command.Frames > 0 ? command.Frames : 30);
                    _recordSettles = command.Settle;
                    _settleTimeouts = 0;
                    _settleLoads = 0;
                    ManaFilmWait.Active = _recordSettles;
                    ManaTime.FixedFrameSeconds = _recordStep;
                }
                _recordClean = command.Clean;
                _recordPaused = command.Visible == false;
                Mana.Code.UI.ManaEditorGizmos.FullWindowView = _recordClean;
            });

            Register("rehearse", (command, _) => Rehearse(command));

            Register("stop_record", _ =>
            {
                if (_recordPosed)
                {
                    // This step's frame is still to be filmed.
                    _recordStops = true;
                    return;
                }
                StopRecording();
            });

            // The viewport's Post FX switch: screen effects while editing.
            Register("post_fx", command =>
            {
                Mana.Code.UI.ManaEditorGizmos.PostEffects = command.Visible ?? !Mana.Code.UI.ManaEditorGizmos.PostEffects;
            });

            // PC VR: on, off (visible), or toggled; name "status" logs where it stands.
            Register("vr", command =>
            {
                if (command.Name == "status")
                {
                    ManaLog.WriteDiagnostic($"Command file: vr {ManaCore.Graphics.ManaXr.Status} supported={ManaCore.Graphics.ManaXr.Supported} {ManaCore.Graphics.ManaXr.Message}");
                    return;
                }
                ManaCore.Graphics.ManaXr.Requested = command.Visible ?? !ManaCore.Graphics.ManaXr.Requested;
            });

            Register("gizmos", command =>
            {
                Mana.Code.UI.ManaEditorGizmos.Visible = command.Visible ?? !Mana.Code.UI.ManaEditorGizmos.Visible;
            });

            Register("floor", command =>
            {
                Mana.Code.UI.ManaEditorGizmos.ShowFloor = command.Visible ?? !Mana.Code.UI.ManaEditorGizmos.ShowFloor;
            });

            Register("ambient_occlusion", command =>
            {
                var settings = Context.World.IrradianceSettings;
                if (command.Value is { } strength)
                {
                    settings.AmbientOcclusion = strength;
                }
                if (command.Radius is { } radius)
                {
                    settings.AmbientOcclusionRadius = radius;
                }
            });

            // Off, Fxaa, Smaa or Msaa (ManaAntiAliasing).
            // The retro screen filter over whatever is open: name a look, count its lines; visible false takes it off again.
            Register("retro", command =>
            {
                if (command.Visible == false)
                {
                    Context.World.RetroFilterOverride = null;
                    return;
                }
                var look = ManaCore.Graphics.ManaRetroFilterSettings.Preset(command.Name)
                    ?? throw new InvalidOperationException($"retro: '{command.Name}' is not one of {string.Join(", ", ManaCore.Graphics.ManaRetroFilterSettings.PresetNames)}.");
                if (command.Count > 0)
                {
                    look = look with { Lines = command.Count };
                }
                Context.World.RetroFilterOverride = look;
            });

            // value is the blur (share of the picture's height), radius the distance in focus; none focuses on the camera's subject.
            Register("depth_of_field", command =>
            {
                if (command.Visible == false)
                {
                    Context.World.DepthOfFieldOverride = null;
                    return;
                }
                var lens = new ManaCore.Graphics.ManaDepthOfFieldSettings();
                Context.World.DepthOfFieldOverride = lens with { Blur = Math.Clamp(command.Value ?? lens.Blur, 0.0f, 0.05f), FocusDistance = MathF.Max(command.Radius ?? 0.0f, 0.0f) };
            });

            Register("anti_aliasing", command =>
            {
                if (!Enum.TryParse<ManaCore.Graphics.ManaAntiAliasing>(command.Name, true, out var mode))
                {
                    throw new InvalidOperationException($"anti_aliasing: '{command.Name}' is not one of {string.Join(", ", Enum.GetNames<ManaCore.Graphics.ManaAntiAliasing>())}.");
                }
                Context.World.IrradianceSettings.AntiAliasing = mode;
            });

            // Scene Inspector > Lighting's sliders: name exposure, ibl or light, and its value.
            Register("lighting", command =>
            {
                var settings = Context.World.IrradianceSettings;
                var value = command.Value ?? throw new InvalidOperationException("lighting needs a value.");
                switch (command.Name?.ToLowerInvariant())
                {
                    case "exposure":
                        settings.Exposure = value;
                        break;
                    case "ibl":
                        settings.IblIntensity = value;
                        break;
                    case "light":
                        settings.LightIntensity = value;
                        break;
                    default:
                        throw new InvalidOperationException($"lighting: unknown setting '{command.Name}' (exposure, ibl, light).");
                }
            });

            Register("profile_reset", _ =>
            {
                ManaFrameProfiler.Reset();
                _profileClock.Restart();
            });

            Register("profile_dump", command => WriteProfileReport(RequirePath(command)));

            // Records so many frames, then writes what they cost: a page (.md) and its numbers (.json), which a later
            // run's "name" compares with.
            Register("profile_report", (command, _) =>
            {
                if (ManaProfileRun.Running)
                {
                    // One at a time: the next starts when this one is written.
                    return ManaCommandFlow.Retry;
                }
                ManaProfileRun.Start(Context, RequirePath(command), command.Frames, command.Name, command.Seconds);
                _profileHolds = !command.Background;
                if (_profileHolds)
                {
                    _profileUntil = _scriptClock.Elapsed.TotalSeconds + Math.Max(0.0, command.Seconds);
                }
                if (command.Background)
                {
                    return ManaCommandFlow.Next;
                }
                return ManaCommandFlow.Pause;
            });

            // What the frame draws, grouped by name with numbers taken out: which kind of thing the mesh count is made of.
            Register("log_meshes", command =>
            {
                var scene = Context.World.CreateRenderScene();
                var groups = new Dictionary<string, (int Count, long Vertices)>();
                foreach (var mesh in scene.Meshes)
                {
                    var key = System.Text.RegularExpressions.Regex.Replace(mesh.Name, "[0-9]+", "#");
                    groups.TryGetValue(key, out var group);
                    groups[key] = (group.Count + (mesh.Copies?.Count ?? 1), group.Vertices + (long)(mesh.Copies?.Count ?? 1) * mesh.MeshData.Positions.Length);
                }
                var top = command.Count;
                if (top <= 0)
                {
                    top = 30;
                }
                ManaLog.WriteDiagnostic($"Command file: meshes {scene.Meshes.Count} in {groups.Count} groups");
                foreach (var (name, group) in groups.OrderByDescending(entry => entry.Value.Count).Take(top))
                {
                    ManaLog.WriteDiagnostic($"Command file: meshes {group.Count,5} x {name} ({group.Vertices} vertices)");
                }
            });

            // Live GPU object counts by kind, and what moved since the last call: a count that keeps climbing while the
            // scene sits still is a leak. Desktop/mobile only; the browser cannot list what it holds.
            Register("gpu_report", command =>
            {
                var counts = ManaGpuResourceReport.Capture();
                if (counts == null)
                {
                    ManaLog.WriteDiagnostic("Command file: gpu report unavailable on this backend");
                    return;
                }

                ManaLog.WriteDiagnostic($"Command file: gpu live {ManaGpuResourceReport.Format(counts)}");
                if (_lastGpuReport != null)
                {
                    var changes = ManaGpuResourceReport.Changes(_lastGpuReport, counts);
                    ManaLog.WriteDiagnostic(changes.Count == 0
                        ? "Command file: gpu unchanged since the last report"
                        : "Command file: gpu changed " + string.Join(", ", changes.Select(change => $"{change.Key} {change.Value:+#;-#;0}")));
                }

                _lastGpuReport = counts;
                if (!string.IsNullOrEmpty(command.Path))
                {
                    File.WriteAllLines(command.Path, counts.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));
                }
            });

            Register("quit", (_, _) =>
            {
                if (ManaProfileRun.Running)
                {
                    // Its report is still to be written.
                    return ManaCommandFlow.Retry;
                }
                Context.Window.Close();
                return ManaCommandFlow.Pause;
            });
        }

        private ManaCommandFlow ApplySky(ManaCommand command)
        {
            // The sky mode by name; a time of day holds the cycle still there, for a screenshot.
            var sky = Context.World.IrradianceSettings;
            if (Enum.TryParse<ManaSkyMode>(command.Name, true, out var skyMode))
            {
                sky.Sky = skyMode;
            }
            if (command.Visible is { } lines)
            {
                sky.ConstellationLines = lines;
            }
            if (command.SkyDateTime is { } skyDateTime)
            {
                sky.SkyDateTime = skyDateTime;
                sky.TimeSpeed = 0.0f;
                sky.RealTime = false;
                sky.TimeOfDay = sky.DaySystem == ManaSkyDaySystem.Sidereal
                    ? ManaSky.SiderealPhaseAt(skyDateTime)
                    : ManaSky.PhaseAt(skyDateTime.TimeOfDay.TotalHours);
            }
            if (command.TimeOfDay is { } timeOfDay)
            {
                sky.TimeSpeed = 0.0f;
                sky.RealTime = false;
                void SetTime(float phase)
                {
                    sky.TimeOfDay = phase;
                    var hours = ManaSky.HoursAt(phase);
                    sky.SkyDateTime = new DateTimeOffset(sky.SkyDateTime.Date.AddHours(hours), sky.SkyDateTime.Offset);
                }

                if (command.Frames > 0)
                {
                    // Always forward, as the day goes -- sunset to night, or on through dawn.
                    var from = sky.TimeOfDay;
                    var ahead = ((timeOfDay - from) % 1.0f + 1.0f) % 1.0f;
                    AddGlide(eased => SetTime((from + ahead * eased) % 1.0f), command.Frames, !command.Background);
                    return command.Background ? ManaCommandFlow.Next : ManaCommandFlow.Pause;
                }
                SetTime(timeOfDay);
            }
            return ManaCommandFlow.Next;
        }

        // The step is posed: films it once nothing has been loading for a few frames, or it has waited too long.
        private void FilmSettledFrame()
        {
            var reason = ManaFilmWait.Take();
            var late = _settleClock.Elapsed.TotalSeconds > SettleTimeoutSeconds;
            if (reason != null && !_settleLoaded)
            {
                _settleLoaded = true;
                _settleLoads++;
            }
            if (reason != null && !late)
            {
                _settledFrames = 0;
                return;
            }
            _settledFrames++;
            if (_settledFrames < SettledFramesNeeded && !late)
            {
                return;
            }
            if (!CaptureRecordedFrame())
            {
                return;
            }
            if (late && reason != null)
            {
                _settleTimeouts++;
                ManaLog.WriteDiagnostic($"Command file: frame {_recordFrame - 1} filmed unsettled after {SettleTimeoutSeconds:0} s: {reason}");
            }
            _recordPosed = false;
            ManaTime.FixedFrameSeconds = _recordStep;
            if (_recordStops)
            {
                _recordStops = false;
                StopRecording();
            }
        }

        // Takes the camera to each pose of the take to come and waits there until all it needs has loaded, which then stays
        // until the take ends.
        private ManaCommandFlow Rehearse(ManaCommand command)
        {
            if (command.Motion is not { } motion || !motion.TryGetValue("camera", out var poses) || poses.Length == 0)
            {
                throw new InvalidDataException("rehearse: needs motion.camera, one [x, y, z, tx, ty, tz] a pose.");
            }
            var reason = ManaFilmWait.Take();
            if (_rehearsedPose >= 0)
            {
                var late = _settleClock.Elapsed.TotalSeconds > SettleTimeoutSeconds;
                if (reason != null && !late)
                {
                    _settledFrames = 0;
                    return ManaCommandFlow.Retry;
                }
                _settledFrames++;
                if (_settledFrames < SettledFramesNeeded && !late)
                {
                    return ManaCommandFlow.Retry;
                }
                if (reason != null)
                {
                    ManaLog.WriteDiagnostic($"Command file: pose {_rehearsedPose} rehearsed unsettled after {SettleTimeoutSeconds:0} s: {reason}");
                }
            }

            _rehearsedPose++;
            if (_rehearsedPose >= poses.Length)
            {
                _rehearsedPose = -1;
                ManaLog.WriteDiagnostic($"Command file: rehearsed {poses.Length} poses");
                return ManaCommandFlow.Next;
            }
            ManaFilmWait.Active = true;
            ManaFilmWait.Keep = true;
            var pose = poses[_rehearsedPose];
            var camera = Context.World.MainCamera;
            camera.Owner.Position = new Vector3(pose[0], pose[1], pose[2]);
            LookAt(camera.Owner, new Vector3(pose[3], pose[4], pose[5]));
            _settledFrames = 0;
            _settleClock.Restart();
            return ManaCommandFlow.Retry;
        }

        private void StopRecording()
        {
            if (_recordSettles)
            {
                ManaLog.WriteDiagnostic($"Command file: take settled, {_settleTimeouts} frames filmed before they were, {_settleLoads} loaded something");
            }
            _recordFolder = null;
            _recordSettles = false;
            ManaFilmWait.Active = false;
            ManaFilmWait.Keep = false;
            ManaTime.FixedFrameSeconds = null;
            Mana.Code.UI.ManaEditorGizmos.FullWindowView = false;
        }

        /// <summary>Queues this frame of a take; false when it could not be (the last request is still waiting for a frame).</summary>
        private bool CaptureRecordedFrame()
        {
            if (_recordFolder == null || _recordPaused || _captureFrame == null)
            {
                return true;
            }

            _recordTasks.RemoveAll(task => task.IsCompleted);
            if (_recordTasks.Count > 6)
            {
                // Saving has fallen behind; the oldest frame has long since been read back, so this wait is short.
                try
                {
                    _recordTasks[0].Wait(5000);
                }
                catch (AggregateException)
                {
                }
            }

            var capture = _captureFrame(Path.Combine(_recordFolder, $"{_recordFrame:D5}.jpg"), _recordClean);
            if (capture.IsFaulted)
            {
                // The slot is taken: by a screenshot command (the sequence must stay gapless, so this frame is not
                // numbered and the script goes on), or by our own last frame, never drawn (the script waits for it).
                return _pendingScreenshot != null;
            }
            _recordTasks.Add(capture);
            _recordFrame++;
            return true;
        }

        // Frames per second since the last profile_reset, then every timed scope by average cost -- what makes
        // "the editor is slow" a list of names instead of a feeling.
        private IReadOnlyDictionary<string, long>? _lastGpuReport;

        private void WriteProfileReport(string path)
        {
            var seconds = _profileClock.Elapsed.TotalSeconds;
            var frames = ManaFrameProfiler.FrameCount;
            var particles = new List<ManaCore.Graphics.ManaGpuParticleEmitter>();
            foreach (var scene in Context.World.Scenes)
                foreach (var node in scene.Children) node.CollectGpuParticles(particles);
            var lines = new List<string>
            {
                $"seconds={seconds:0.00} frames={frames} fps={(seconds > 0.0 ? frames / seconds : 0.0):0.0} worstFrameMs={ManaFrameProfiler.WorstFrameMs:0.0} hitches={ManaFrameProfiler.HitchCount}",
                $"nodes={CountNodes(Context.World.DefaultScene.Children)} meshes={Context.World.LastMeshCount} playing={Context.World.IsPlaying}",
                $"gpuParticles={particles.Sum(p => (long)p.Count)} gpuEmitters={particles.Count}",
                "scope | avgMs | peakMs | calls"
            };

            var entries = new List<(string Name, ManaFrameProfiler.Sample Sample)>();
            foreach (var name in ManaFrameProfiler.Names)
            {
                if (ManaFrameProfiler.TryGetSample(name, out var sample))
                {
                    entries.Add((name, sample));
                }
            }

            foreach (var (name, sample) in entries.OrderByDescending(entry => entry.Sample.AverageMs))
            {
                lines.Add($"{name} | {sample.AverageMs:0.00} | {sample.PeakMs:0.00} | {sample.LastCalls}");
            }

            File.WriteAllLines(path, lines);
        }

        private static int CountNodes(IEnumerable<ManaSceneNode> nodes)
        {
            var count = 0;
            foreach (var node in nodes)
            {
                count += 1 + CountNodes(node.Children);
            }

            return count;
        }

        private void StartCameraGlide(ManaCommand command)
        {
            var owner = Context.World.MainCamera.Owner;
            var toPosition = ToVector3(command.Position!);
            var toTarget = ToVector3(command.Target!);
            // The start's look point sits as far ahead as the end's, so the aim swings evenly rather than lurching.
            var reach = MathF.Max(Vector3.Distance(toPosition, toTarget), 0.01f);
            var fromPosition = owner.Position;
            var fromTarget = owner.Position + owner.Forward * reach;
            AddGlide(eased =>
            {
                owner.Position = Vector3.Lerp(fromPosition, toPosition, eased);
                LookAt(owner, Vector3.Lerp(fromTarget, toTarget, eased));
            }, command.Frames, !command.Background);
        }

        /// <summary>Moves every glide on a frame; true while a blocking one is still going.</summary>
        private bool StepGlides()
        {
            var blocking = false;
            for (var i = _glides.Count - 1; i >= 0; i--)
            {
                var (apply, frames, blocks) = _glides[i];
                var step = ++_glideSteps[i];
                var t = Math.Clamp((float)step / frames, 0.0f, 1.0f);
                apply(t * t * (3.0f - 2.0f * t));
                if (step >= frames)
                {
                    _glides.RemoveAt(i);
                    _glideSteps.RemoveAt(i);
                }
                else
                {
                    blocking |= blocks;
                }
            }
            return blocking;
        }

        private static Vector3 ToVector3(float[] values) => new(values[0], values[1], values[2]);

        private void ApplyMoveCamera(ManaCommand command)
        {
            var owner = Context.World.MainCamera.Owner;

            if (command.Position is { Length: 3 } position)
            {
                owner.Position = new Vector3(position[0], position[1], position[2]);
            }

            if (command.Target is { Length: 3 } target)
            {
                LookAt(owner, ToVector3(target));
            }
        }

        /// <summary>Turns a camera node to face a point (no roll).</summary>
        public static void LookAt(ManaSceneNode owner, Vector3 target)
        {
            var direction = target - owner.Position;
            if (direction.LengthSquared() < 1e-8f)
            {
                return;
            }

            var forward = Vector3.Normalize(direction);

            // Inverse of ManaSceneNode.Forward's own mapping (CreateFromYawPitchRoll(yaw=Rotation.Y,
            // pitch=Rotation.X, roll=0) applied to local -Z): forward = (-cos(pitch)*sin(yaw),
            // sin(pitch), -cos(pitch)*cos(yaw)).
            var pitch = MathF.Asin(Math.Clamp(forward.Y, -1f, 1f));
            var yaw = MathF.Atan2(-forward.X, -forward.Z);
            owner.Rotation = new Vector3(pitch, yaw, 0.0f);
        }
    }
}
