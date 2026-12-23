using Mana;
using Mana.Code;
using Mana.Code.Automation;
using Mana.Code.Components;
using Mana.Code.GameModes;
using Mana.Code.Networking;
using Mana.Code.Nodes;
using ManaCore.Diagnostics;

namespace ManaEditor.Code.Gameplay.Course;

/// <summary>Optional companion to Character. Only the local pawn participates in physics and triggers.</summary>
public sealed partial class PlatformerCoop : ManaLevelGameMode
{
    private ManaPlaySession _session = null!;
    private ManaPlatformer2DComponent _settings = null!;
    private BowComponent? _bow;
    private CollectibleComponent[] _coins = [];
    private EnemyComponent[] _enemies = [];
    private MovingPlatformComponent[] _platforms = [];
    private readonly Dictionary<byte, RemoteSprite> _views = new();
    private PlatformerNetwork? _net;
    private string _scope = "";
    private Vector3 _spawn;
    private float _yaw;
    private int _round;
    private uint _finishTerm;
    private double _next;
    private ManaGameState State => _session.Context.World.GameState;

    private static IEnumerable<ManaSceneNode> Walk(IEnumerable<ManaSceneNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.IsEditorTransient)
            {
                continue;
            }
            yield return node;
            foreach (var child in Walk(node.Children))
            {
                yield return child;
            }
        }
    }

    public override void BeginPlay(ManaPlaySession session)
    {
        _session = session;
        var scene = session.Context.World.Scenes.First(s => s.GameModes.Contains(this));
        var nodes = Walk(scene.Children).OrderBy(n => n.AuthoredId, StringComparer.Ordinal).ToArray();
        _settings = nodes.SelectMany(n => n.GetComponents<ManaPlatformer2DComponent>()).FirstOrDefault()
            ?? throw new InvalidOperationException("Platformer Co-op needs a Platformer 2D component.");
        var pawn = State.Player ?? throw new InvalidOperationException("Platformer Co-op needs the Character mode.");
        _spawn = pawn.Position;
        _yaw = pawn.Rotation.Y;
        _coins = nodes.SelectMany(n => n.GetComponents<CollectibleComponent>()).ToArray();
        _enemies = nodes.SelectMany(n => n.GetComponents<EnemyComponent>()).ToArray();
        _platforms = nodes.SelectMany(n => n.GetComponents<MovingPlatformComponent>()).ToArray();
        // Mismatched level revisions must never apply a pickup bit to a different node.
        var layout = string.Join(',', _coins.Select(c => c.Owner.AuthoredId)) + "/" +
            string.Join(',', _enemies.Select(e => e.Owner.AuthoredId));
        var identity = System.Text.Encoding.UTF8.GetBytes(Id + "/" + layout);
        _scope = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(identity))[..16];
        _bow = _settings.Owner.GetComponent<BowComponent>();
        if (_bow != null)
        {
            _bow.Released += OnShot;
        }
        _open = false;
        _error = "";
        _room = "";
        SyncSession();
        session.Commands?.Register("coop_log", _ => Log());
        session.Commands?.Register("coop_wait", (command, _) =>
        {
            var ready = command.Name switch
            {
                "players" => _views.Count + 1 == command.Count && _net?.World.Ready == true,
                "coins" => State.Coins == command.Count,
                "round" => _round == command.Count,
                "won" => _net?.Run?.Finished > 0,
                _ => throw new InvalidDataException("coop_wait needs players, coins, round or won.")
            };
            return ready ? ManaCommandFlow.Next : ManaCommandFlow.Retry;
        });
        if (session.Standalone)
        {
            session.Commands?.Register("bow", c => BowComponent.SetHoldFire(session.Context.World, c.Name is "hold" or "hold_up", c.Name == "hold_up"));
        }
        session.Commands?.Register("coop_restart", _ => Restart());
        session.Commands?.Register("coop_room", c =>
        {
            if (c.Visible == false)
            {
                Leave();
                return;
            }
            Join(c.Name ?? "Player", c.Path ?? "");
        });
    }

    private void SyncSession()
    {
        if (ReferenceEquals(_session.Net, _net?.World.Session))
        {
            return;
        }
        StopSharing();
        if (_session.Net is { } net)
        {
            _net = new PlatformerNetwork(net, _scope, _coins.Length + _enemies.Length);
        }
    }

    private void StopSharing()
    {
        _net?.Dispose();
        _net = null;
        ClearViews();
        SetClock(null);
        _round = 0;
        _finishTerm = 0;
        _next = 0;
    }

    public override void EndPlay()
    {
        if (_bow != null)
        {
            _bow.Released -= OnShot;
        }
        StopSharing();
    }

    public override bool Restart()
    {
        if (_net == null || _net.World.Session.Closed)
        {
            return false;
        }
        if (_net.World.IsHost)
        {
            _net.Restart();
        }
        else
        {
            State.ShowMessage("The room host can restart the course.", 2);
        }
        return true;
    }

    public override void Tick(float deltaSeconds)
    {
        SyncSession();
        if (_net == null)
        {
            return;
        }
        _net.Tick();
        var world = _net.World;
        if (!world.Ready || _net.Run is not { } run)
        {
            ClearViews();
            SetClock(null);
            return;
        }
        var now = world.Session.Time;
        if (_round != run.Round)
        {
            ClearViews();
            // Joining a running team replaces any solo progress. Never upload a previous run's coins.
            if (_round != 0 || State.Coins != 0 || State.EnemiesDefeated != 0 || State.Status == ManaGameStatus.Won)
            {
                State.Restart(_session.Context.World, _spawn, _yaw);
            }
            _round = run.Round;
            _finishTerm = 0;
            _next = 0;
        }
        SetClock((float)Math.Max(0, now - run.Started));
        var coins = 0;
        var defeated = 0;
        foreach (var page in _net.Pages)
        {
            if (page.Round == _round)
            {
                Merge(page, ref coins, ref defeated);
            }
        }
        if (run.Finished > 0)
        {
            State.Win();
        }
        else if (State.Status == ManaGameStatus.Won && _finishTerm != world.Term)
        {
            _finishTerm = world.Term;
            run.SendFinish(_round);
        }
        var until = run.Finished > 0 ? run.Finished : now;
        State.SyncCourse((float)(until - run.Started), coins, defeated);
        UpdatePlayers(_net, now);
    }

    private void SetClock(float? seconds)
    {
        foreach (var enemy in _enemies)
        {
            enemy.SharedSeconds = seconds;
        }
        foreach (var platform in _platforms)
        {
            platform.SharedSeconds = seconds;
        }
    }

    private void Merge(CoursePage page, ref int coins, ref int defeated)
    {
        long local = 0;
        var first = page.Index * 64;
        var end = Math.Min(first + 64, _coins.Length + _enemies.Length);
        for (var i = first; i < end; i++)
        {
            var bit = 1L << (i - first);
            if (i < _coins.Length)
            {
                if ((page.Taken & bit) != 0)
                {
                    _coins[i].Collect(false);
                }
                if (_coins[i].IsCollected)
                {
                    coins += _coins[i].Value;
                    local |= bit;
                }
            }
            else
            {
                var enemy = _enemies[i - _coins.Length];
                if ((page.Taken & bit) != 0)
                {
                    enemy.DefeatOnce(false);
                }
                if (enemy.IsDefeated)
                {
                    defeated++;
                    local |= bit;
                }
            }
        }
        page.Report(local);
    }

    private void OnShot(Vector3 tip, Vector3 velocity)
    {
        if (_net?.World.Ready == true && _net.Players.FirstOrDefault(p => p.IsOwner) is { } self)
        {
            self.ArrowTip = new Vector2(tip.X, tip.Y);
            self.ArrowVelocity = new Vector2(velocity.X, velocity.Y);
            self.Fired = _net.World.Session.Time;
        }
    }

    private void UpdatePlayers(PlatformerNetwork net, double now)
    {
        foreach (var view in _views.Values)
        {
            view.Present = false;
        }
        foreach (var player in net.Players)
        {
            if (player.OwnerId != player.Player)
            {
                continue;
            }
            if (player.IsOwner)
            {
                if (now >= _next && State.Player is { } pawn)
                {
                    _next = now + 1.0 / 30;
                    var position = pawn.WorldTransform.Translation;
                    if (player.Round != _round && player.Fired < net.Run!.Started)
                    {
                        player.Fired = 0;
                    }
                    player.Publish(now, _round, new Vector2(position.X, position.Y), Pose(pawn));
                }
            }
            else if (player.Sample(now, _round, out var feet))
            {
                if (!_views.TryGetValue(player.Player, out var view))
                {
                    view = new RemoteSprite(_settings, _bow, player.Player);
                    _views.Add(player.Player, view);
                }
                view.Update(player, feet, now);
            }
        }
        while (_views.FirstOrDefault(pair => !pair.Value.Present) is { Value: { } gone, Key: var id })
        {
            gone.Dispose();
            _views.Remove(id);
        }
    }

    private void ClearViews()
    {
        foreach (var view in _views.Values)
        {
            view.Dispose();
        }
        _views.Clear();
    }

    private byte Pose(ManaPawnNode pawn)
    {
        byte pose = 0;
        if (_settings.FacingRight)
        {
            pose |= CoursePlayer.Right;
        }
        if (pawn.IsGrounded)
        {
            pose |= CoursePlayer.Grounded;
        }
        if (Math.Abs(pawn.Body?.Velocity.X ?? 0) > 0.3f)
        {
            pose |= CoursePlayer.Moving;
        }
        if (_bow?.AimingUp == true)
        {
            pose |= CoursePlayer.AimUp;
        }
        if (_bow?.DrawFrame == 1)
        {
            pose |= CoursePlayer.Drawing;
        }
        if (_bow?.DrawFrame == 2)
        {
            pose |= CoursePlayer.Drawn;
        }
        return pose;
    }

    private void Log()
    {
        var peers = string.Join(", ", _views.Select(pair => $"{_session.Net?.Peer(pair.Key)?.Name} at {pair.Value.Position} {pair.Value.Animation}"));
        ManaLog.WriteDiagnostic($"[Coop] round {_round}, host {_net?.World.HostId}, remotes {_views.Count} [{peers}], coins {State.Coins}/{State.TotalCoins}, defeated {State.EnemiesDefeated}, {State.Status} at {State.ElapsedSeconds:F3}");
    }
}
