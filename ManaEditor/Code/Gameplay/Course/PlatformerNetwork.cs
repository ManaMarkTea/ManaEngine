using Mana.Code.Networking;

namespace ManaEditor.Code.Gameplay.Course;

// World membership is scoped to this course. A late join receives the same run and pages as existing players.
internal sealed partial class CourseRun : ManaNetObject
{
    [Replicated] public partial int Round { get; set; }
    [Replicated] public partial double Started { get; set; }
    [Replicated] public partial double Finished { get; set; }

    [ServerRpc]
    private void Finish(byte sender, int round)
    {
        if (round == Round && Finished == 0 && Network is { } world &&
            (sender == world.HostId || world.Members.Contains(sender)))
        {
            Finished = world.Session.Time;
        }
    }
}

// Each bit represents one authored coin or enemy. Concurrent claims merge, including two touches of the same coin.
internal sealed partial class CoursePage : ManaNetObject
{
    [Replicated] public partial int Index { get; set; }
    [Replicated] public partial int Round { get; set; }
    [Replicated] public partial long Taken { get; set; }
    private long _pending;
    private int _pendingRound;
    private uint _term;

    public void Report(long local)
    {
        if (Network is not { Ready: true } world)
        {
            return;
        }
        if (_term != world.Term || _pendingRound != Round)
        {
            _pending = 0;
            _term = world.Term;
            _pendingRound = Round;
        }
        var added = local & ~(Taken | _pending);
        if (added != 0)
        {
            _pending |= added;
            SendClaim(Round, added);
        }
    }

    [ServerRpc]
    private void Claim(byte sender, int round, long bits)
    {
        if (round == Round && Network is { } world && (sender == world.HostId || world.Members.Contains(sender)))
        {
            Taken |= bits;
        }
    }
}

internal sealed partial class CoursePlayer : ManaNetObject
{
    // OwnerId is transferred to the host on departure. Keep the original player id to retire that avatar.
    [Replicated] public partial byte Player { get; set; }
    [Replicated(Authority = NetAuthority.Owner)] public partial Vector2 Feet { get; set; }
    [Replicated(Authority = NetAuthority.Owner)] public partial byte Pose { get; set; }
    [Replicated(Authority = NetAuthority.Owner)] public partial double Stamp { get; set; }
    [Replicated(Authority = NetAuthority.Owner)] public partial int Round { get; set; }
    [Replicated(Authority = NetAuthority.Owner)] public partial Vector2 ArrowTip { get; set; }
    [Replicated(Authority = NetAuthority.Owner)] public partial Vector2 ArrowVelocity { get; set; }
    [Replicated(Authority = NetAuthority.Owner)] public partial double Fired { get; set; }

    public const byte Right = 1, Grounded = 2, Moving = 4, AimUp = 8, Drawing = 16, Drawn = 32;
    private readonly ManaSnapshotBuffer<Vector2> _history = new(Vector2.Lerp);
    private int _sampleRound;
    private Vector2 _last;

    public void Publish(double now, int round, Vector2 point, byte pose)
    {
        if (Round == round && Pose == pose && Vector2.DistanceSquared(point, Feet) < 0.000001f && now - Stamp < 0.5)
        {
            return;
        }
        Feet = point;
        Pose = pose;
        Round = round;
        Stamp = now;
    }

    public bool Sample(double now, int round, out Vector2 feet)
    {
        feet = default;
        if (Round != round || !double.IsFinite(Stamp) || Stamp <= 0 || !float.IsFinite(Feet.LengthSquared()))
        {
            return false;
        }
        if (_sampleRound != round || Stamp - _history.NewestTime > 0.25 || Vector2.DistanceSquared(_last, Feet) > 16)
        {
            _history.Clear();
            _sampleRound = round;
        }
        if (_history.Count == 0 || Stamp > _history.NewestTime)
        {
            _history.Add(Stamp, Feet);
            _last = Feet;
        }
        return _history.TrySample(now, out feet, out _);
    }
}

internal sealed class PlatformerNetwork : IDisposable
{
    private readonly int _pageCount;
    public ManaNetWorld World { get; }
    public CourseRun? Run => World.Objects.Values.OfType<CourseRun>().FirstOrDefault();
    public IEnumerable<CoursePage> Pages => World.Objects.Values.OfType<CoursePage>();
    public IEnumerable<CoursePlayer> Players => World.Objects.Values.OfType<CoursePlayer>();

    public PlatformerNetwork(ManaNetSession net, string scope, int items)
    {
        _pageCount = (items + 63) / 64;
        World = new ManaNetWorld(net, "platformer/" + scope, 247);
        World.Register("run", () => new CourseRun());
        World.Register("page", () => new CoursePage());
        World.Register("player", () => new CoursePlayer());
    }

    public void Tick()
    {
        if (!World.Ready || !World.IsHost)
        {
            return;
        }
        if (Run == null)
        {
            World.Spawn("run", initialize: model =>
            {
                var run = (CourseRun)model;
                run.Started = World.Session.Time;
                run.Round = 1;
            });
        }
        var round = Run!.Round;
        for (var i = 0; i < _pageCount; ++i)
        {
            if (!Pages.Any(page => page.Index == i))
            {
                World.Spawn("page", initialize: model =>
                {
                    var page = (CoursePage)model;
                    page.Index = i;
                    page.Round = round;
                });
            }
        }
        foreach (var player in Players.ToArray())
        {
            if (player.Player != player.OwnerId || (player.Player != World.HostId && !World.Members.Contains(player.Player)))
            {
                World.Despawn(player);
            }
        }
        EnsurePlayer(World.HostId);
        foreach (var peer in World.Members)
        {
            EnsurePlayer(peer);
        }
    }

    private void EnsurePlayer(byte id)
    {
        if (!Players.Any(player => player.Player == id))
        {
            World.Spawn("player", id, model => ((CoursePlayer)model).Player = id);
        }
    }

    public void Restart()
    {
        if (World.Ready && World.IsHost && Run is { } run)
        {
            run.Round++;
            run.Finished = 0;
            run.Started = World.Session.Time;
            foreach (var page in Pages)
            {
                page.Round = run.Round;
                page.Taken = 0;
            }
        }
    }

    public void Dispose() => World.Dispose();
}
