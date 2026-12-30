using Mana.Code.Automation;
using ManaCore.Loading;
using ManaUI;
using Mana.Code.Components;
using Mana.Code.Nodes;

namespace Mana.Code.GameModes
{
    /// <summary>
    /// A level's game rules -- what Unreal calls a GameMode and a level picks in its world settings. A level lists
    /// the modes it runs (<c>gameModes</c> in the .manalevel), each with its own settings, and they run whenever that
    /// level is played: F5 in the editor, Play In New Window, <c>--play</c>.
    /// <para>
    /// Not to be confused with <see cref="BaseGameMode"/>, which is the application around the world (the editor, the
    /// play window). That one owns the window; this one owns a match. Several can run at once -- a race timer beside
    /// a weather system, say -- so each should keep to its own job.
    /// </para>
    /// <para>
    /// Settings are the subclass's public read-write properties: the level saves them by name, and the Inspector
    /// shows them when the level's scene is selected. Document each with a one-line summary; that is its tooltip.
    /// </para>
    /// </summary>
    public abstract class ManaLevelGameMode
    {
        /// <summary>The name this mode is registered and saved under, set when it is made.</summary>
        [System.ComponentModel.Browsable(false)]
        public string Type { get; set; } = string.Empty;

        /// <summary>Stable id within the level, so a saved level keeps its modes in order and apart.</summary>
        [System.ComponentModel.Browsable(false)]
        public string Id { get; set; } = Guid.NewGuid().ToString("N");

        /// <summary>
        /// Whether this mode wants the host's character: spawned at the Player Start (or where Play From Camera
        /// says), possessed, the camera on its boom. Nothing asks for one by default -- a level with no mode that
        /// does is played with a free debug camera, since not every level is a character game.
        /// </summary>
        public virtual bool WantsPlayerCharacter => false;

        /// <summary>
        /// With <see cref="WantsPlayerCharacter"/>: the character is spawned but not possessed -- no walking keys, no
        /// follow camera -- because this mode moves it and the camera itself (a runner keeps it in lanes). It is the
        /// game state's player all the same, so coins, hazards and triggers work on it as on any other.
        /// </summary>
        public virtual bool DrivesPlayerCharacter => false;

        /// <summary>The on-screen controls a touch device shows while this mode runs.</summary>
        public virtual ManaTouchControls TouchControls
        {
            get
            {
                if (WantsPlayerCharacter)
                {
                    return ManaTouchControls.Stick;
                }
                return ManaTouchControls.Pointer;
            }
        }

        /// <summary>
        /// A button a touch device shows over whichever controls are up, for what one key does just now ("Get in" for E
        /// beside a car), or null for none. Read every few frames, so it can come and go with the game.
        /// </summary>
        public virtual ManaTouchAction? TouchAction => null;

        /// <summary>The window this mode's HUD was laid out for; smaller ones draw it scaled to fit. Null lays it out at any size.</summary>
        public virtual Vector2? UiDesignSize => null;

        /// <summary>
        /// Whether the editor's floor stays while playing in the editor. A level built on it keeps it; a mode that
        /// builds its own world hides it.
        /// </summary>
        public virtual bool KeepsEditorFloor => true;

        /// <summary>Whether the host's own play HUD (controls hint, coins, health, timer) shows beside this mode's.</summary>
        public virtual bool ShowsPlayHud => WantsPlayerCharacter;

        /// <summary>The mode draws every control hint itself: the engine's play HUD stays hidden even when another mode (the Character) asks for it.</summary>
        public virtual bool HidesPlayHud => false;

        /// <summary>The mode has a pause button and menu of its own, on a touch screen too: the host's plain ones stay away.</summary>
        public virtual bool HasPauseMenu => false;

        /// <summary>
        /// Whether Escape and R are this mode's to handle. Otherwise Escape stops play (or closes the play window)
        /// and R restarts the level; a mode that pauses on Escape, say, takes them.
        /// </summary>
        public virtual bool HandlesExitKeys => false;

        /// <summary>Whether Escape alone is this mode's, for a menu of its own, while R stays with the host. A mode that takes both takes this.</summary>
        public virtual bool HandlesEscape => HandlesExitKeys;

        /// <summary>
        /// Assets the mode loads by itself rather than through the level's nodes (models, pictures, sounds, and prefabs,
        /// whose own models come with them), by reference. Hosts that must fetch ahead -- the web build -- download these before play.
        /// </summary>
        public virtual IEnumerable<string> Assets => Array.Empty<string>();

        /// <summary>Play has started: build what the match needs. Everything added must go again in <see cref="EndPlay"/>.</summary>
        public virtual void BeginPlay(ManaPlaySession session)
        {
        }

        /// <summary>How much of the wait for the level's modes to start is this one's, against the others: 0 for one that starts at once.</summary>
        public virtual float StartWeight => 0.0f;

        /// <summary>
        /// <see cref="BeginPlay"/> for a mode with much to build: the same, a piece at a time, each saying what it is about to
        /// do and how far the whole has come, 0 to 1. The loading screen is drawn between them. A mode that overrides this
        /// has <see cref="BeginPlay"/> do all of it at once.
        /// </summary>
        public virtual IEnumerable<ManaLoadingProgress> BeginPlayInSteps(ManaPlaySession session)
        {
            BeginPlay(session);
            yield break;
        }

        /// <summary>Once a frame while playing, after input and before the world updates.</summary>
        public virtual void Tick(float deltaSeconds)
        {
        }

        /// <summary>Play has stopped: remove what <see cref="BeginPlay"/> added and put back anything borrowed.</summary>
        public virtual void EndPlay()
        {
        }

        /// <summary>
        /// The player asked to start over (R, a pause menu's Restart). True when the mode did it itself; false lets the
        /// host put the character back at the start.
        /// </summary>
        public virtual bool Restart() => false;

        /// <summary>
        /// The game's own look for every control on its screens, and on UI canvases while it runs; null uses the host's.
        /// Only this game's screens wear it, so the editor around them keeps its own.
        /// </summary>
        public virtual UiTheme? HudTheme => null;

        /// <summary>This mode's on-screen furniture while playing, or null. Built once per play.</summary>
        public virtual UiElement? BuildHud(UiTheme theme) => null;

        /// <summary>
        /// The view model a UI canvas naming this mode binds to: its properties (raising PropertyChanged) and
        /// commands are what the layout's "bind" and "on" entries reach. Null when the mode has none.
        /// </summary>
        [System.ComponentModel.Browsable(false)]
        public virtual object? HudViewModel => null;

        /// <summary>The view model's type, known before play: the designer checks a layout's paths and offers them from it.</summary>
        [System.ComponentModel.Browsable(false)]
        public virtual Type? HudViewModelType => HudViewModel?.GetType();

        public virtual void ConnectHudCanvas(UiMarkupResult layout) { }


        /// <summary>
        /// The editor has stepped out of the running match to inspect it (F8): the match is frozen and the editor has
        /// the camera and input. Give back anything borrowed that the editor needs; <see cref="Resume"/> takes it again.
        /// </summary>
        public virtual void Suspend()
        {
        }

        /// <summary>Back into the match from <see cref="Suspend"/>.</summary>
        public virtual void Resume()
        {
        }

        /// <summary>
        /// In the editor, while the level is open and not playing: show what play would build (a mode that builds its
        /// world in code would otherwise leave the level looking empty). Called every editor frame -- build once, again
        /// when the settings change; <paramref name="visible"/> false takes it down (play is starting, or the mode went).
        /// Whatever it adds must stay out of the level: a scene of its own, nodes with no level source.
        /// </summary>
        public virtual void EditorPreview(ManaContext context, bool visible)
        {
        }
    }

    /// <summary>What a touch device puts on screen for a mode.</summary>
    public enum ManaTouchControls
    {
        /// <summary>A thumbstick for W/A/S/D, Jump/Run/Camera buttons, drag to look -- a character walking about.</summary>
        Stick,

        /// <summary>Nothing on screen: swipes left, right, up and down press the arrow keys -- a runner's lanes, jump and duck.</summary>
        Swipe,

        /// <summary>Nothing on screen: a finger is the mouse and a pinch the wheel -- boards and menus.</summary>
        Pointer,

        /// <summary>A stick to move, a stick that aims and fires (<see cref="ManaPlaySession.TouchAim"/>) and buttons -- a twin-stick shooter.</summary>
        TwinStick,

        /// <summary>Steer left and right (A/D) under the left thumb; Gas (W), Brake (S), Handbrake (Space) and Reset (R) under the right -- a car.</summary>
        Drive,

        /// <summary>
        /// Nothing drawn by the host and the whole screen for the picture: every finger, and the tilt, go to the mode
        /// through <see cref="Input.ManaTouchInput.Shared"/>, which draws its own controls. A quick tap still clicks.
        /// </summary>
        Fingers
    }

    /// <summary>A touch button for one key, labelled for what it does now (<see cref="ManaLevelGameMode.TouchAction"/>).</summary>
    /// <param name="Label">What the button says.</param>
    /// <param name="KeyCode">The key it presses, as the browser names keys ("KeyE", "Space").</param>
    public sealed record ManaTouchAction(string Label, string KeyCode);

    /// <summary>What a running mode is given: the world, the host's view of input, and a way out.</summary>
    public sealed class ManaPlaySession
    {
        public ManaPlaySession(ManaContext context, Func<bool> uiWantsMouse, Func<bool> uiWantsKeyboard, Action exit, bool standalone)
        {
            Context = context;
            UiWantsMouse = uiWantsMouse;
            UiWantsKeyboard = uiWantsKeyboard;
            Exit = exit;
            Standalone = standalone;
        }

        public ManaContext Context { get; }

        /// <summary>True while the pointer is over the UI: the board should not act on it.</summary>
        public Func<bool> UiWantsMouse { get; }

        public Func<bool> UiWantsKeyboard { get; }

        /// <summary>Leaves play: back to the editor, or closes the play window.</summary>
        public Action Exit { get; }

        /// <summary>Running as the game on its own (<c>--play</c>) rather than inside the editor.</summary>
        public bool Standalone { get; }

        /// <summary>
        /// Plays another level in place of this one, from the next frame: a level's name (found beside the one playing,
        /// then in every level folder) or its path. Null where the host cannot.
        /// </summary>
        public Action<string>? OpenLevel { get; set; }

        /// <summary>The aiming stick of <see cref="ManaTouchControls.TwinStick"/>, up to length 1 in screen directions; zero when not held.</summary>
        public Vector2 TouchAim { get; set; }

        /// <summary>The script runner when a <c>--command-file</c> is driving the run, for a mode's own commands.</summary>
        public ManaCommandRunner? Commands { get; set; }

        /// <summary>
        /// The multiplayer session (<c>--host</c>/<c>--join</c>), or null playing alone. The host app owns it and keeps
        /// it across level changes and polls it before the modes tick; a mode only registers its channels and sends.
        /// </summary>
        public Networking.ManaNetSession? Net { get; set; }
        public Action<Networking.ManaNetSession?>? NetworkChanged { get; set; }

        /// <summary>Shows the traffic graph over the HUD (<c>net_graph</c>); any mode's lobby may switch it.</summary>
        public bool ShowNetGraph { get; set; }

        /// <summary>A lobby calls this on the game thread. The app retains the connection across levels.</summary>
        public void ReplaceNetwork(Networking.ManaNetSession? next)
        {
            if (ReferenceEquals(Net, next))
            {
                return;
            }
            Net?.Dispose();
            Net = next;
            NetworkChanged?.Invoke(next);
        }
    }

    /// <summary>
    /// Runs a set of level game modes through one play: begins them, ticks them, ends them, and holds their HUDs in
    /// one layer a host puts over its own.
    /// </summary>
    public sealed class ManaGameModeRunner
    {
        private readonly List<ManaLevelGameMode> _running = new();
        private readonly Grid _hudLayer = new();
        private readonly UI.ManaUi.ManaNetGraph _netGraph = new();
        private UiElement? _netGraphView;
        private UiTheme? _theme;
        private ManaPlaySession? _session;
        private Networking.ManaNetLevel? _networkLevel;
        private Networking.ManaNetSession? _network;
        private readonly Dictionary<ManaUiCanvasComponent, UiElement?> _canvases = new();
        private long _canvasPass;

        public IReadOnlyList<ManaLevelGameMode> Running => _running;

        public bool IsRunning => _running.Count > 0;

        /// <summary>Whether any of these modes wants the host's character; with none, play is a free debug camera.</summary>
        public static bool AnyWantsPlayerCharacter(IEnumerable<ManaLevelGameMode> modes) => modes.Any(mode => mode.WantsPlayerCharacter);

        /// <summary>A mode moves the character itself: the host leaves it unpossessed.</summary>
        public static bool AnyDrivesPlayerCharacter(IEnumerable<ManaLevelGameMode> modes) => modes.Any(mode => mode.DrivesPlayerCharacter);

        /// <summary>The touch controls the running modes want.</summary>
        public ManaTouchControls TouchControls => TouchControlsFor(_running);

        /// <summary>The most specific any mode asks for; with no mode at all, the stick that flies the free camera.</summary>
        public static ManaTouchControls TouchControlsFor(IReadOnlyCollection<ManaLevelGameMode> modes)
        {
            foreach (var scheme in new[] { ManaTouchControls.Fingers, ManaTouchControls.Swipe, ManaTouchControls.Drive, ManaTouchControls.TwinStick, ManaTouchControls.Stick })
            {
                if (modes.Any(mode => mode.TouchControls == scheme))
                {
                    return scheme;
                }
            }

            if (modes.Count == 0)
            {
                return ManaTouchControls.Stick;
            }

            return ManaTouchControls.Pointer;
        }

        public Vector2? UiDesignSize => _running.Select(mode => mode.UiDesignSize).FirstOrDefault(size => size != null);

        /// <summary>The first running mode's context button, or null.</summary>
        public ManaTouchAction? TouchAction => _running.Select(mode => mode.TouchAction).FirstOrDefault(action => action != null);

        /// <summary>Asks the running modes to start over; true when one did, so the host need not.</summary>
        public bool Restart()
        {
            var handled = false;
            foreach (var mode in _running)
            {
                handled |= mode.Restart();
            }
            return handled;
        }

        // With no modes the host's HUD carries the debug camera's hint.
        public bool ShowsPlayHud => _running.Count == 0 || (_running.Any(mode => mode.ShowsPlayHud) && !_running.Any(mode => mode.HidesPlayHud));

        public bool HandlesExitKeys => _running.Any(mode => mode.HandlesExitKeys);

        public bool HasPauseMenu => _running.Any(mode => mode.HasPauseMenu);

        public bool HandlesEscape => _running.Any(mode => mode.HandlesEscape);

        public bool KeepsEditorFloor => _running.All(mode => mode.KeepsEditorFloor);

        /// <summary>Where running modes' HUDs go; a host adds this once, over its own play HUD.</summary>
        public UiElement HudLayer => _hudLayer;

        /// <summary>The theme a mode's HUD is built with; set by the host once its UI exists, and again when it changes.</summary>
        public void UseTheme(UiTheme theme)
        {
            if (ReferenceEquals(_theme, theme))
            {
                return;
            }

            _theme = theme;
            if (_netGraphView != null)
            {
                _hudLayer.Children.Remove(_netGraphView);
                _netGraphView = null;
            }
            // Canvas layouts capture their colours as they are built, so a new theme rebuilds the same ones.
            var shown = _canvases.Keys.ToList();
            foreach (var host in _canvases.Values)
            {
                if (host != null) _hudLayer.Children.Remove(host);
            }
            _canvases.Clear();
            MatchCanvases(shown);
        }

        public void Begin(IEnumerable<ManaLevelGameMode> modes, ManaPlaySession session) => BeginInSteps(modes.ToList(), session).Finish();

        /// <summary>Starts the modes a piece at a time (<see cref="ManaLevelGameMode.BeginPlayInSteps"/>).</summary>
        public IEnumerable<ManaLoadingProgress> BeginInSteps(IReadOnlyList<ManaLevelGameMode> modes, ManaPlaySession session)
        {
            End();
            _session = session;
            SyncNetwork();
            session.Commands?.Register("net_status", _ =>
            {
                if (session.Net is { } net)
                {
                    ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"Command file: net {net.LocalId} of {net.Peers.Count}, host {net.HostId} term {net.HostTerm}, RTT {net.RoundTrip * 1000:F1} ms, sent {net.SentBytes} B, received {net.ReceivedBytes} B");
                }
                else
                {
                    ManaCore.Diagnostics.ManaLog.WriteDiagnostic("Command file: net offline");
                }
            });
            session.Commands?.Register("sounds", command => UI.ManaUi.ManaSoundOverlay.Visible = command.Visible ?? !UI.ManaUi.ManaSoundOverlay.Visible);
            session.Commands?.Register("net_graph", command => session.ShowNetGraph = command.Visible ?? !session.ShowNetGraph);
            var weight = MathF.Max(modes.Sum(mode => mode.StartWeight), 0.001f);
            var from = 0.0f;
            foreach (var mode in modes)
            {
                var to = from + mode.StartWeight / weight;
                var steps = mode.BeginPlayInSteps(session).Within(from, to).GetEnumerator();
                from = to;
                var failed = false;
                while (true)
                {
                    try
                    {
                        if (!steps.MoveNext())
                        {
                            break;
                        }
                    }
                    catch (Exception exception)
                    {
                        ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"Game mode '{mode.Type}' failed to start: {exception}");
                        failed = true;
                        break;
                    }
                    yield return steps.Current;
                }
                if (failed)
                {
                    continue;
                }
                try
                {
                    _running.Add(mode);
                    if (_theme != null && mode.BuildHud(mode.HudTheme ?? _theme) is { } hud)
                    {
                        hud.ThemeScope = mode.HudTheme;
                        _hudLayer.Children.Add(hud);
                    }
                }
                catch (Exception exception)
                {
                    ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"Game mode '{mode.Type}' failed to start: {exception}");
                }
            }
            FindCanvases();
        }

        // Everything on the scene graph when play starts, before the world has updated once.
        private void FindCanvases()
        {
            if (_session == null || _theme == null)
            {
                return;
            }

            IEnumerable<ManaSceneNode> Walk(ManaSceneNode node)
            {
                yield return node;
                foreach (var child in node.Children)
                {
                    foreach (var descendant in Walk(child))
                    {
                        yield return descendant;
                    }
                }
            }

            List<ManaUiCanvasComponent> live;
            lock (_session.Context.World.SceneLock)
            {
                live = _session.Context.World.Scenes.SelectMany(scene => scene.Children).SelectMany(Walk)
                    .SelectMany(node => node.Components.OfType<ManaUiCanvasComponent>()).ToList();
            }

            _canvasPass = _session.Context.World.UiCanvasPass;
            MatchCanvases(live);
        }

        // Canvases announce themselves as the world updates, so one placed or removed mid-play is noticed for the
        // price of a short list rather than a walk of every node, every frame.
        private void SyncCanvases()
        {
            if (_session?.Context.World is not { } world || _theme == null || world.UiCanvasPass == _canvasPass)
            {
                return;
            }

            _canvasPass = world.UiCanvasPass;
            MatchCanvases(world.UiCanvases);
        }

        private bool MatchesCanvas(ManaUiCanvasComponent canvas) =>
            _canvases.TryGetValue(canvas, out var host) && (host == null) == (canvas.Space == ManaCanvasSpace.World);

        private void MatchCanvases(IReadOnlyList<ManaUiCanvasComponent> live)
        {
            if (_canvases.Count == live.Count && live.All(MatchesCanvas))
            {
                return;
            }

            foreach (var old in _canvases.Keys.Where(canvas => !live.Contains(canvas) || !MatchesCanvas(canvas)).ToArray())
            {
                if (_canvases[old] is { } host) _hudLayer.Children.Remove(host);
                old.BindingMode = null;
                _canvases.Remove(old);
            }

            foreach (var canvas in live)
            {
                if (_canvases.ContainsKey(canvas) || _theme == null)
                {
                    continue;
                }

                var mode = _running.FirstOrDefault(mode => string.Equals(mode.Type, canvas.BindingSource, StringComparison.OrdinalIgnoreCase));
                if (canvas.Space == ManaCanvasSpace.World)
                {
                    canvas.BindingMode = mode;
                    _canvases.Add(canvas, null);
                    continue;
                }
                var own = mode?.HudTheme ?? _running.Select(running => running.HudTheme).FirstOrDefault(theme => theme != null);
                var layout = canvas.Build(own ?? _theme, mode?.HudViewModel);
                foreach (var problem in layout.Problems)
                {
                    ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"UI canvas '{canvas.Owner.Name}': {problem}");
                }

                var host = new Border { Child = layout.Root, ThemeScope = own };
                host.BindPolled(b => b.Visibility, () => canvas.Visible switch
                {
                    true => Visibility.Visible,
                    false => Visibility.Collapsed
                });
                _canvases.Add(canvas, host);
                _hudLayer.Children.Add(host);
                mode?.ConnectHudCanvas(layout);
            }
        }

        private void SyncNetwork()
        {
            if (_session == null || ReferenceEquals(_network, _session.Net))
            {
                return;
            }
            _networkLevel?.Dispose();
            _networkLevel = null;
            _network = _session.Net;
            if (_network != null)
            {
                _networkLevel = new Networking.ManaNetLevel(_session, _network);
            }
        }

        public void Tick(float deltaSeconds)
        {
            SyncNetwork();
            _network?.Poll();
            foreach (var mode in _running)
            {
                mode.Tick(deltaSeconds);
            }
            SyncCanvases();
            SyncNetGraph();
            ReadDebugKeys();
            SyncSounds();
        }

        private bool _statusKeyWasDown;
        private bool _soundsKeyWasDown;
        private UI.ManaUi.ManaSoundOverlay? _sounds;

        private void ReadDebugKeys()
        {
            if (Struck(UI.ManaUi.ManaStatusBar.ToggleKey, ref _statusKeyWasDown))
            {
                UI.ManaUi.ManaStatusBar.Visible = !UI.ManaUi.ManaStatusBar.Visible;
            }
            if (Struck(UI.ManaUi.ManaSoundOverlay.ToggleKey, ref _soundsKeyWasDown))
            {
                UI.ManaUi.ManaSoundOverlay.Visible = !UI.ManaUi.ManaSoundOverlay.Visible;
            }
        }

        private bool Struck(Key key, ref bool wasDown)
        {
            var down = _session?.Context.Input?.Keyboards.Any(keyboard => keyboard.IsKeyPressed(key)) == true;
            var struck = down && !wasDown;
            wasDown = down;
            return struck;
        }

        private void SyncSounds()
        {
            var shown = UI.ManaUi.ManaSoundOverlay.Visible && _session != null;
            if (shown && _sounds == null)
            {
                _sounds = new UI.ManaUi.ManaSoundOverlay(_session!.Context);
                _hudLayer.Children.Add(_sounds);
            }
            else if (!shown && _sounds != null)
            {
                _hudLayer.Children.Remove(_sounds);
                _sounds = null;
            }
            // What it lists changes every frame, with nothing bound to say so.
            _sounds?.InvalidateVisual();
        }

        private void SyncNetGraph()
        {
            var shown = _session?.ShowNetGraph == true;
            if (shown && _netGraphView == null && _theme != null)
            {
                _netGraphView = _netGraph.Build(_theme);
                _hudLayer.Children.Add(_netGraphView);
            }
            else if (!shown && _netGraphView != null)
            {
                _hudLayer.Children.Remove(_netGraphView);
                _netGraphView = null;
            }
            if (shown)
            {
                _netGraph.Sample(_network, ManaCore.Runtime.ManaFrameClock.Seconds);
            }
        }

        public void Suspend()
        {
            foreach (var mode in _running)
            {
                mode.Suspend();
            }
        }

        public void Resume()
        {
            foreach (var mode in _running)
            {
                mode.Resume();
            }
        }

        public void End()
        {
            // In reverse, so a mode that started on top of another comes off first.
            for (var i = _running.Count - 1; i >= 0; i--)
            {
                try
                {
                    _running[i].EndPlay();
                }
                catch (Exception exception)
                {
                    ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"Game mode '{_running[i].Type}' failed to stop: {exception}");
                }
            }

            _networkLevel?.Dispose();
            _networkLevel = null;
            _network = null;
            _session = null;
            foreach (var canvas in _canvases.Keys) canvas.BindingMode = null;
            _canvases.Clear();
            _running.Clear();
            _hudLayer.Children.Clear();
            _netGraphView = null;
            _sounds = null;
        }
    }
}
