using Mana.Code.Models;
using Mana.Code.Nodes;

namespace Mana.Code.Networking;

/// <summary>Replicates local transforms under an agreed parent. The owner drives the node, observers interpolate.</summary>
public sealed partial class ManaNetTransform : ManaNetObject
{
    private readonly record struct Pose(Vector3 Point, Quaternion Rotation, Vector3 Scale)
    {
        public void Apply(ManaSceneNode node)
        {
            node.Position = Point;
            node.Rotation = Rotation.ToEuler();
            node.Scale = Scale;
            node.LocalTransform = Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation)
                * Matrix4x4.CreateTranslation(Point);
        }

        public static Pose Blend(Pose a, Pose b, float t) => new(Vector3.Lerp(a.Point, b.Point, t),
            Quaternion.Slerp(a.Rotation, b.Rotation, t), Vector3.Lerp(a.Scale, b.Scale, t));
    }

    private readonly ManaSnapshotBuffer<Pose> _buffer = new(Pose.Blend);
    private double _next;
    private uint _revision;
    private readonly Action<ManaSceneNode>? _remove;
    private readonly Func<ManaSceneNode> _create;
    public ManaSceneNode? Node { get; private set; }
    public float UpdateRate { get; set; } = 30;
    public float PositionThreshold { get; set; } = 0.01f;
    public float TeleportDistance { get; set; } = 10;
    public double Delay { get => _buffer.Delay; set => _buffer.Delay = value; }

    [Replicated(Authority = NetAuthority.Owner)] public partial Vector3 Point { get; set; }
    [Replicated(Authority = NetAuthority.Owner)] public partial Quaternion Rotation { get; set; }
    [Replicated(Authority = NetAuthority.Owner)] public partial Vector3 Scale { get; set; }
    [Replicated(Authority = NetAuthority.Owner)] public partial double Stamp { get; set; }

    public ManaNetTransform(Func<ManaSceneNode> create, Action<ManaSceneNode>? remove = null)
    {
        _create = create;
        _remove = remove;
        Rotation = Quaternion.Identity;
        Scale = Vector3.One;
    }

    public override void Spawned()
    {
        Node = _create();
        new Pose(Point, Rotation, Scale).Apply(Node);
        _revision = Revision;
    }

    public override void Despawned()
    {
        if (Node != null)
        {
            _remove?.Invoke(Node);
            Node = null;
        }
    }

    public override void NetworkTick(double now)
    {
        if (Node == null)
        {
            return;
        }
        if (_revision != Revision)
        {
            _buffer.Clear();
            new Pose(Point, Rotation, Scale).Apply(Node);
            _revision = Revision;
        }
        if (IsOwner)
        {
            if (now < _next || !Matrix4x4.Decompose(Node.LocalTransform, out var scale, out var rotation, out var point))
            {
                return;
            }
            _next = now + 1 / Math.Clamp(UpdateRate, 1, 120);
            if (Vector3.DistanceSquared(Point, point) > PositionThreshold * PositionThreshold ||
                Math.Abs(Quaternion.Dot(rotation, Rotation)) < 0.999999f || Scale != scale)
            {
                Point = point;
                Scale = scale;
                Rotation = rotation;
                Stamp = now;
            }
            return;
        }
        if (_buffer.NewestTime < Stamp)
        {
            if (_buffer.TrySample(double.MaxValue, out var previous, out _) &&
                Vector3.Distance(previous.Point, Point) > TeleportDistance)
            {
                _buffer.Clear();
            }
            _buffer.Add(Stamp, new Pose(Point, Rotation, Scale));
        }
        if (_buffer.TrySample(now, out var pose, out _))
        {
            pose.Apply(Node);
        }
    }
}

public static class ManaNetPrefabs
{
    /// <summary>Register trusted local content. Peers send only the agreed key.</summary>
    public static void RegisterPrefab(this ManaNetWorld world, string key, ManaModelLibrary library,
        string asset, ManaSceneNode parent)
    {
        world.Register(key, () => new ManaNetTransform(() =>
        {
            var node = library.Place(asset, Matrix4x4.Identity) ?? throw new InvalidOperationException($"Missing prefab {asset}");
            parent.AddChild(node);
            return node;
        }, parent.RemoveChild));
    }

    public static ManaNetTransform SpawnPrefab(this ManaNetWorld world, string key, Vector3 point, Quaternion rotation, byte owner = 0) =>
        (ManaNetTransform)world.Spawn(key, owner, model =>
        {
            var transform = (ManaNetTransform)model;
            transform.Point = point;
            transform.Rotation = rotation;
        });
}
