using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using Mana.Code.Nodes;
using ManaCore.Diagnostics;
using ManaUI;

namespace Mana.Code.GameModes.Characters
{
    /// <summary>
    /// The character test field: every character the game ships, side by side, walking, running, jumping or playing its
    /// clips together, with what each really does measured beside its name. The player walks the same field, over its
    /// slopes, steps and gaps, as whichever character is picked.
    /// </summary>
    public sealed class CharacterFieldMode : ManaLevelGameMode
    {
        public const string ModeType = "CharacterField";

        // ---- Tuning ----
        private const float ClipSeconds = 2.0f;
        /// <summary>Past these a measurement is shown as a warning.</summary>
        private const float SlowShare = 0.95f;
        private const float SlideWarning = 0.35f;

        /// <summary>The node the line-up starts from; it runs along the node's X, and the lanes along its Z.</summary>
        [Category("Line-up")]
        public string LineUpNode { get; set; } = "Line-up";

        /// <summary>Metres between one character and the next.</summary>
        [Range(0.6, 5.0), Category("Line-up")]
        public float Spacing { get; set; } = 1.3f;

        /// <summary>How far they walk and run before turning back, metres.</summary>
        [Range(2.0, 60.0), Category("Line-up")]
        public float LaneLength { get; set; } = 16.0f;

        /// <summary>How tall each is made, metres; the player's height is its Player Start's.</summary>
        [Range(0.3, 4.0), Category("Line-up")]
        public float CharacterHeight { get; set; } = 1.0f;

        /// <summary>What the line-up does to begin with.</summary>
        [Category("Line-up")]
        public CharacterDrill Drill { get; set; } = CharacterDrill.Laps;

        public override bool WantsPlayerCharacter => true;

        public override bool ShowsPlayHud => false;

        private readonly List<CharacterRunner> _runners = new();
        private readonly HashSet<Key> _down = new();
        private ManaPlaySession? _session;
        private ManaScene? _scene;
        private ManaSceneNode? _lineUp;
        private IManaCharacterCast? _cast;
        private int _next;
        private CharacterDrill _drill;
        private List<string> _clips = new();
        private float _clipClock;

        private ManaPawnNode? Player => _session?.Context.World.GameState.Player;

        private string? Clip
        {
            get
            {
                if (_clips.Count == 0)
                {
                    return null;
                }
                return _clips[(int)(_clipClock / ClipSeconds) % _clips.Count];
            }
        }

        public override void BeginPlay(ManaPlaySession session)
        {
            _session = session;
            _drill = Drill;
            _next = 0;
            _clipClock = 0.0f;
            _clips.Clear();
            _runners.Clear();
            _cast = null;
            _scene = new ManaScene(session.Context) { Name = "Character line-up" };
            lock (session.Context.World.SceneLock)
            {
                _lineUp = session.Context.World.Scenes.SelectMany(scene => scene.Children).SelectMany(Subtree)
                    .FirstOrDefault(node => node.Name == LineUpNode);
                session.Context.World.Scenes.Add(_scene);
            }
            if (_lineUp == null)
            {
                ManaLog.WriteDiagnostic($"Character field: no node called '{LineUpNode}' to line up from.");
            }
            session.Commands?.Register("characters_drill", command =>
            {
                if (Enum.TryParse<CharacterDrill>(command.Name, true, out var drill))
                {
                    _drill = drill;
                }
            });
            session.Commands?.Register("characters_report", command =>
            {
                var report = Report();
                if (command.Path != null)
                {
                    File.WriteAllText(command.Path, report);
                }
                ManaLog.WriteDiagnostic($"Command file: {_runners.Count} of {_cast?.Characters.Count} characters\n{report}");
            });
        }

        public override void Tick(float deltaSeconds)
        {
            if (_session == null)
            {
                return;
            }
            // The host spawns the player after the modes begin, and brings the cast with it.
            _cast ??= Player?.Cast;
            AddNext();
            if (!_session.UiWantsKeyboard())
            {
                ReadKeys();
            }
            _clipClock += deltaSeconds;
            foreach (var runner in _runners)
            {
                runner.Tick(_drill, Clip, deltaSeconds);
            }
        }

        // One a frame: a model takes a few milliseconds to load.
        private void AddNext()
        {
            if (_cast == null || _lineUp == null || _scene == null || _session == null || _next >= _cast.Characters.Count)
            {
                return;
            }
            var character = _cast.Characters[_next];
            var across = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, _lineUp.WorldTransform));
            var along = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, _lineUp.WorldTransform));
            var at = _lineUp.WorldTransform.Translation + across * (Spacing * _next);
            _next++;
            if (ManaPawnNode.Create(_session.Context, _cast, character, CharacterHeight, at) is not { } pawn)
            {
                ManaLog.WriteDiagnostic($"Character field: {character} did not load.");
                return;
            }
            pawn.Rotation = new Vector3(0.0f, MathF.Atan2(along.X, along.Z), 0.0f);
            lock (_session.Context.World.SceneLock)
            {
                _scene.Children.Add(pawn);
            }
            _runners.Add(new CharacterRunner(pawn, along, LaneLength, CharacterHeight));
            foreach (var clip in pawn.Animation.Clips.Select(clip => clip.Name).Where(name => !_clips.Contains(name)))
            {
                _clips.Add(clip);
            }
        }

        private void ReadKeys()
        {
            var drills = Enum.GetValues<CharacterDrill>();
            for (var i = 0; i < drills.Length; i++)
            {
                if (Pressed(Key.Number1 + i))
                {
                    _drill = drills[i];
                    _clipClock = 0.0f;
                }
            }
            if (Pressed(Key.E))
            {
                ChangePlayer(1);
            }
            if (Pressed(Key.Q))
            {
                ChangePlayer(-1);
            }
            if (Pressed(Key.F))
            {
                _clipClock += ClipSeconds;
            }
        }

        private bool Pressed(Key key)
        {
            var down = _session?.Context.Input?.Keyboards.Any(keyboard => keyboard.IsKeyPressed(key)) == true;
            if (!down)
            {
                _down.Remove(key);
                return false;
            }
            return _down.Add(key);
        }

        private void ChangePlayer(int step)
        {
            if (Player is not { } player || _cast is not { Characters.Count: > 0 } cast)
            {
                return;
            }
            var at = cast.Characters.ToList().IndexOf(player.Character);
            player.ChangeCharacter(cast.Characters[(at + step + cast.Characters.Count) % cast.Characters.Count]);
        }

        public override void EndPlay()
        {
            if (_session != null && _scene != null)
            {
                lock (_session.Context.World.SceneLock)
                {
                    foreach (var runner in _runners)
                    {
                        runner.Pawn.DisablePhysics();
                    }
                    _session.Context.World.Scenes.Remove(_scene);
                }
            }
            _runners.Clear();
            _scene = null;
            _session = null;
            _lineUp = null;
        }

        private string Report()
        {
            var text = new StringBuilder("pack,character,walk,walk wanted,run,run wanted,jump,jump wanted,foot slide,missing clips\n");
            foreach (var runner in _runners)
            {
                var pawn = runner.Pawn;
                text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{pawn.Character.Pack},{pawn.Character.Name},{runner.WalkSpeed:0.00},{pawn.WalkSpeed:0.00},{runner.RunSpeed:0.00},{pawn.RunSpeed:0.00},{runner.JumpHeight:0.00},{pawn.JumpHeight:0.00},{runner.Slide ?? -1.0f:0.00},{string.Join(" ", runner.Missing)}"));
            }
            return text.ToString();
        }

        public override UiElement? BuildHud(UiTheme theme)
        {
            var layer = new Grid { IsHitTestVisible = false };

            var name = new TextBlock().FontSize(theme.FontSizeHeading).BindTextPolled(() => $"{Player?.Character.Label}   {Player?.Character.PackLabel}");
            var speed = new TextBlock().Foreground(theme.TextMuted).BindTextPolled(() =>
            {
                if (Player is not { } player)
                {
                    return "";
                }
                return $"{player.CurrentSpeed:0.0} m/s   walk {player.WalkSpeed:0.0}   run {player.RunSpeed:0.0}   jump {player.JumpHeight:0.0} m   {player.Animation.ActiveClip?.Name}";
            });
            var doing = new TextBlock().Foreground(theme.TextMuted).BindTextPolled(() =>
            {
                if (_drill == CharacterDrill.Clips)
                {
                    return $"Line-up: Clips   {Clip}";
                }
                return $"Line-up: {_drill}";
            });
            var keys = new TextBlock().Foreground(theme.TextMuted).FontSize(theme.FontSizeSmall)
                .Text("Q E  change character      1 Stand  2 Walk  3 Run  4 Jump  5 Laps  6 Clips  F next clip");
            layer.Children.Add(Card(theme, new StackPanel().Vertical(4.0f).Children(name, speed, doing, keys)).Left().Top().Margin(14.0f, 14.0f, 0.0f, 0.0f));

            // The table: built as the characters arrive, a row each.
            var table = new StackPanel().Vertical(1.0f);
            table.Children.Add(Row(theme, "Character", "Walk", "Run", "Jump", "Slide", theme.TextMuted));
            var shown = 0;
            table.BindPolled(el => el.Visibility, () =>
            {
                for (; shown < _runners.Count; shown++)
                {
                    table.Children.Add(Row(theme, _runners[shown]));
                }
                return Visibility.Visible;
            });
            layer.Children.Add(Card(theme, table).Right().Top().Margin(0.0f, 14.0f, 14.0f, 0.0f));
            return layer;
        }

        private static Border Card(UiTheme theme, UiElement content)
        {
            return new Border().Fill(theme.Frosted(theme.Surface)).Blur(theme.BackdropBlur).Outline(theme.Border, 1.0f)
                .Rounded(theme.CornerRadius).PaddingOf(10.0f).Content(content);
        }

        private UiElement Row(UiTheme theme, CharacterRunner runner)
        {
            var pawn = runner.Pawn;
            var label = $"{pawn.Character.Label}  {pawn.Character.PackLabel}";
            if (runner.Missing.Count > 0)
            {
                label += "  (no " + string.Join(", ", runner.Missing) + ")";
            }
            var name = Cell(theme, 270.0f, TextAlignment.Left).Text(label);
            name.BindPolled(el => el.Foreground, () => Tint(theme, Player?.Character == pawn.Character, theme.Accent));
            return Line(name,
                Measured(theme, () => runner.WalkSpeed, value => $"{value:0.0}", value => value < pawn.WalkSpeed * SlowShare),
                Measured(theme, () => runner.RunSpeed, value => $"{value:0.0}", value => value < pawn.RunSpeed * SlowShare),
                Measured(theme, () => runner.JumpHeight, value => $"{value:0.0}", value => value < pawn.JumpHeight * 0.85f),
                Measured(theme, () => runner.Slide ?? 0.0f, value => $"{value * 100.0f:0}%", value => value > SlideWarning));
        }

        private static UiElement Row(UiTheme theme, string name, string walk, string run, string jump, string slide, Vector4 colour)
        {
            return Line(Cell(theme, 270.0f, TextAlignment.Left).Text(name).Foreground(colour),
                Cell(theme, 44.0f).Text(walk).Foreground(colour), Cell(theme, 44.0f).Text(run).Foreground(colour),
                Cell(theme, 44.0f).Text(jump).Foreground(colour), Cell(theme, 44.0f).Text(slide).Foreground(colour));
        }

        private static StackPanel Line(params UiElement[] cells) => new StackPanel().Horizontal(4.0f).Children(cells);

        private static TextBlock Cell(UiTheme theme, float width, TextAlignment align = TextAlignment.Right) =>
            new TextBlock().FontSize(theme.FontSizeSmall).Align(align).Width(width);

        // A dash until it has been seen; in the warning colour when it is not what it should be.
        private static TextBlock Measured(UiTheme theme, Func<float> value, Func<float, string> text, Func<float, bool> wrong)
        {
            var cell = Cell(theme, 44.0f).BindTextPolled(() =>
            {
                if (value() <= 0.0f)
                {
                    return "-";
                }
                return text(value());
            });
            cell.BindPolled(el => el.Foreground, () => Tint(theme, value() > 0.0f && wrong(value()), theme.Warning));
            return cell;
        }

        private static Vector4 Tint(UiTheme theme, bool special, Vector4 colour)
        {
            if (special)
            {
                return colour;
            }
            return theme.Text;
        }

        private static IEnumerable<ManaSceneNode> Subtree(ManaSceneNode node)
        {
            yield return node;
            foreach (var child in node.Children.SelectMany(Subtree))
            {
                yield return child;
            }
        }
    }
}
