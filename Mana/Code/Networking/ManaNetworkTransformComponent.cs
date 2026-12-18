using Mana.Code.Nodes;
using Mana.Code.GameModes;

namespace Mana.Code.Networking;

/// <summary>Inspector settings for a host-driven, authored node. The level already supplies the view.</summary>
public sealed class ManaNetworkTransformComponent(ManaSceneNode owner) : ManaComponent(owner)
{
    public string NetworkKey { get; set; } = "";
    public float UpdatesPerSecond { get; set; } = 30;
    public float InterpolationSeconds { get; set; } = 0.1f;
    public float PositionThreshold { get; set; } = 0.01f;
    public float TeleportDistance { get; set; } = 10;

    internal ManaNetTransform Create() => new(() => Owner)
    {
        UpdateRate = UpdatesPerSecond,
        Delay = Math.Max(0, InterpolationSeconds),
        PositionThreshold = PositionThreshold,
        TeleportDistance = Math.Max(0, TeleportDistance)
    };
}

internal sealed class ManaNetLevel : IDisposable
{
    private readonly ManaNetWorld _world;
    private readonly Dictionary<string, ManaNetworkTransformComponent> _nodes = new();

    public ManaNetLevel(ManaPlaySession session, ManaNetSession net)
    {
        _world = new ManaNetWorld(net, "level", 249);
        lock (session.Context.World.SceneLock)
        {
            foreach (var scene in session.Context.World.Scenes)
            {
                foreach (var node in scene.Children)
                {
                    Register(scene.Name, node);
                }
            }
        }
        net.Polled += Start;
        net.Reconnecting += Rejoin;
    }

    private void Rejoin()
    {
        _world.Session.Polled -= Start;
        _world.Session.Polled += Start;
    }

    private void Register(string scene, ManaSceneNode node)
    {
        if (node.GetComponent<ManaNetworkTransformComponent>() is { } settings)
        {
            var key = settings.NetworkKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                key = node.AuthoredId;
            }
            key = scene + "/" + key;
            if (_nodes.TryAdd(key, settings))
            {
                _world.Register(key, settings.Create);
            }
            else
            {
                ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"[Net] Duplicate transform key {key}");
            }
        }
        foreach (var child in node.Children)
        {
            Register(scene, child);
        }
    }

    private void Start()
    {
        if (!_world.Ready)
        {
            return;
        }
        _world.Session.Polled -= Start;
        if (!_world.Session.IsHost)
        {
            return;
        }
        foreach (var (key, settings) in _nodes)
        {
            if (Matrix4x4.Decompose(settings.Owner.LocalTransform, out var scale, out var rotation, out var point))
            {
                _world.Spawn(key, initialize: model =>
                {
                    var transform = (ManaNetTransform)model;
                    transform.Scale = scale;
                    transform.Point = point;
                    transform.Rotation = rotation;
                });
            }
        }
    }

    public void Dispose()
    {
        _world.Session.Polled -= Start;
        _world.Session.Reconnecting -= Rejoin;
        _world.Dispose();
    }
}
