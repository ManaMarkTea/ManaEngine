using Mana.Code.Networking;
using Mana.Code.Nodes;
using Mana.Code.GameModes;
using Mana.Code;
using Mana;
using System.Numerics;
using ManaUI;

namespace ManaTests;

internal sealed partial class NetProbe : ManaNetObject
{
    [Replicated(OnChanged = nameof(Changed))]
    public partial int Score { get; set; }
    [Replicated(Authority = NetAuthority.Owner)]
    public partial float Angle { get; set; }
    public int Changes;
    public int Events;
    public byte Sender;
    private void Changed(int old, int value) => Changes++;
    [ServerRpc]
    private void Add(byte sender, int count)
    {
        Sender = sender;
        Score += count;
    }
    [ClientRpc]
    private void Notify(byte sender) => Events++;
    [MulticastRpc]
    private void Celebrate(byte sender) => Events++;
}

public static class ReplicationChecks
{
    private static void CloseDuringHandover(Action<string, bool, string> check)
    {
        var relay = new ManaNetRelay("handover");
        using var host = new ManaNetSession(new ManaLoopbackTransport(relay), "handover", "A");
        var transport = new ManaLoopbackTransport(relay);
        using var client = new ManaNetSession(transport, "handover", "B");
        host.Poll();
        client.Poll();
        var consistent = false;
        client.PeerLeft += _ =>
        {
            var elected = client.IsHost;
            transport.Dispose();
            consistent = elected && client.IsHost;
        };
        var disconnects = 0;
        client.Disconnected += _ => disconnects++;
        host.Dispose();
        client.Poll();
        client.Poll();
        check("socket closing during host handover is observed after dispatch", consistent && client.Closed
            && !client.Connected && disconnects == 1, "");
    }

    private static void AuthoredNodes(Action<string, bool, string> check)
    {
        var relay = new ManaNetRelay("nodes");
        using var a = new ManaNetSession(new ManaLoopbackTransport(relay), "nodes", "A");
        using var b = new ManaNetSession(new ManaLoopbackTransport(relay), "nodes", "B");
        static (ManaGameModeRunner Runner, ManaSceneNode Node) Start(ManaNetSession net, float x)
        {
            var world = new ManaWorld();
            var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
            world.Context = context;
            var scene = new ManaScene(context) { Name = "Bridge" };
            world.Scenes.Add(scene);
            var node = new ManaSceneNode(context, Matrix4x4.CreateTranslation(x, 0, 0));
            scene.Children.Add(node);
            node.Components.Add(new ManaNetworkTransformComponent(node) { NetworkKey = "gate" });
            var runner = new ManaGameModeRunner();
            runner.Begin([], new ManaPlaySession(context, () => false, () => false, () => { }, false) { Net = net });
            return (runner, node);
        }

        var host = Start(a, 45);
        var client = Start(b, 30);
        for (var i = 0; i < 4; i++)
        {
            host.Runner.Tick(0.01f);
            client.Runner.Tick(0.01f);
        }
        check("level transforms bind to existing nodes by authored key", client.Node.Position.X == 45, client.Node.Position.ToString());
        client.Runner.End();
        host.Runner.End();
    }

    // A world (a level, a stage) is ruled by its longest member, wherever the session host is.
    private static void ScopedHosts(Action<string, bool, string> check)
    {
        var relay = new ManaNetRelay("scopes");
        using var a = new ManaNetSession(new ManaLoopbackTransport(relay), "scopes", "A");
        using var b = new ManaNetSession(new ManaLoopbackTransport(relay), "scopes", "B");
        using var c = new ManaNetSession(new ManaLoopbackTransport(relay), "scopes", "C");
        ManaNetSession[] all = [a, b, c];
        void Settle()
        {
            for (var i = 0; i < 8; i++)
            {
                foreach (var peer in all)
                {
                    if (peer.Connected || peer.LocalId == 0)
                    {
                        peer.Poll();
                    }
                }
                Thread.Sleep(1);
            }
        }
        ManaNetWorld Open(ManaNetSession session)
        {
            var world = new ManaNetWorld(session, "far") { ClaimDelay = 0 };
            world.Register("probe", () => new NetProbe());
            return world;
        }
        Settle();
        var first = Open(b);
        Settle();
        var second = Open(c);
        Settle();
        check("a world the session host is not in elects its own host", a.IsHost && first.IsHost
            && second.HostId == b.LocalId && second.Ready, $"{first.HostId} {second.HostId}");
        var probe = (NetProbe)first.Spawn("probe", initialize: item => ((NetProbe)item).Score = 4);
        Settle();
        var arriving = Open(a);
        Settle();
        check("the session host arriving later does not take the world over", first.IsHost && arriving.HostId == b.LocalId
            && arriving.Ready && arriving.Error == null && arriving.Objects.Count == 1
            && ((NetProbe)arriving.Objects[probe.NetworkId]).Score == 4, $"{arriving.HostId} {arriving.Objects.Count} {arriving.Error}");
        first.Dispose();
        Settle();
        var kept = (NetProbe)second.Objects[probe.NetworkId];
        check("the next oldest member rules when the host leaves the world", second.IsHost && arriving.HostId == c.LocalId
            && kept.Score == 4 && arriving.Objects.Count == 1, $"{second.HostId} {arriving.HostId}");
        kept.Score = 5;
        Settle();
        check("the new world host's changes reach the others", ((NetProbe)arriving.Objects[probe.NetworkId]).Score == 5, "");
        second.Dispose();
        arriving.Dispose();
    }

    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        AuthoredNodes(check);
        ScopedHosts(check);
        CloseDuringHandover(check);
        var prediction = new ManaPrediction<int, int>(0, (state, input) => state + input, 2);
        prediction.Predict(1);
        prediction.Predict(2);
        prediction.Predict(3);
        check("predicted inputs replay from a correction", prediction.Reconcile(1, 10) && prediction.State == 15
            && !prediction.Reconcile(0, 0) && !prediction.Reconcile(4, 6), "");
        var history = new ManaSnapshotBuffer<double>((x, y, t) => x + (y - x) * t);
        history.Add(1, 0);
        history.Add(2, 10);
        check("rewind samples history within the allowed window", history.TryRewind(2, 1.5, 0.6, out var point)
            && point == 5 && !history.TryRewind(2, 1.1, 0.6, out _), "");
        var relay = new ManaNetRelay("test");
        ManaNetSession Join() => new(new ManaLoopbackTransport(relay), "test", "test");
        using var a = Join();
        using var b = Join();
        static ManaNetWorld World(ManaNetSession session)
        {
            var world = new ManaNetWorld(session, "stage");
            world.Register("probe", () => new NetProbe());
            world.Register("node", () => new ManaNetTransform(() =>
            {
                var scene = new ManaWorld();
                var context = new ManaContext(null!, null!, scene) { DeferGpuUploads = true };
                scene.Context = context;
                return new ManaSceneNode(context, Matrix4x4.Identity);
            }) { Delay = 0 });
            return world;
        }
        using var host = World(a);
        using var client = World(b);
        void Poll(params ManaNetSession[] peers)
        {
            for (var i = 0; i < 4; i++)
            {
                foreach (var peer in peers)
                {
                    peer.Poll();
                }
            }
        }
        Poll(a, b);
        var transform = host.SpawnPrefab("node", Vector3.UnitX, Quaternion.Identity);
        transform.Node!.LocalTransform = Matrix4x4.CreateTranslation(15, 0, 0);
        Poll(a, b);
        var remote = (ManaNetTransform)client.Objects[transform.NetworkId];
        check("a scene node follows the host transform", remote.Node?.Position.X == 15, remote.Node?.Position.ToString() ?? "");
        host.Despawn(transform);
        Poll(a, b);
        check("despawn detaches the remote node", remote.Node == null, "");
        var first = (NetProbe)host.Spawn("probe", b.LocalId, item => ((NetProbe)item).Score = 1);
        Poll(a, b);
        var copy = (NetProbe)client.Objects[first.NetworkId];
        check("initial state and owner", client.Ready && copy.Score == 1 && copy.IsOwner, "");
        first.Score = 2;
        first.Score = 3;
        copy.Angle = 5;
        Poll(a, b);
        check("dirty properties batch and owner changes reach host", copy.Score == 3 && copy.Changes == 2 && first.Angle == 5, "");
        var refused = false;
        try
        {
            copy.Score = 42;
        }
        catch (InvalidOperationException)
        {
            refused = true;
        }
        check("owner cannot write host properties", refused && copy.Score == 3, "");
        // Bypass the local setter. An owner delta containing a host field must fail atomically.
        var forged = new ManaNetWriter();
        forged.WriteString("stage");
        forged.WriteUInt(client.Term);
        forged.WriteByte(2); // Op.State
        forged.WriteUInt(copy.NetworkId);
        forged.WriteUInt(1);
        forged.WriteLong(3);
        forged.WriteFloat(88);
        forged.WriteInt(900);
        b.Send(250, forged, a.LocalId);
        Poll(a, b);
        check("host rejects forged mixed-authority packets", first.Angle == 5 && first.Score == 3, "");
        copy.Angle = 6;
        client.Flush();
        a.Poll();
        copy.Angle = 7;
        b.Poll();
        check("an old owner sample cannot rewind local input", copy.Angle == 7, "");
        copy.Angle = 5;
        Poll(a, b);
        copy.SendAdd(4);
        first.SendNotify(b.LocalId);
        first.SendCelebrate();
        Poll(a, b);
        check("RPC routes use relay sender and correct recipients", first.Sender == b.LocalId && copy.Score == 7 && first.Events == 1 && copy.Events == 2, "");
        using var c = Join();
        using var late = World(c);
        Poll(a, b, c);
        var third = (NetProbe)late.Objects[first.NetworkId];
        check("late join gets state without replaying events", late.Ready && third.Score == 7 && third.Events == 0, "");
        var hidden = host.Spawn("probe", initialize: item => item.VisibleTo = peer => peer == b.LocalId);
        Poll(a, b, c);
        check("visibility filters spawns", client.Objects.ContainsKey(hidden.NetworkId) && !late.Objects.ContainsKey(hidden.NetworkId), "");
        hidden.VisibleTo = peer => peer == c.LocalId;
        host.RefreshVisibility();
        Poll(a, b, c);
        check("interest change despawns and restores current state", !client.Objects.ContainsKey(hidden.NetworkId) && late.Objects.ContainsKey(hidden.NetworkId), "");
        host.Despawn(hidden);
        copy.Angle = 99;
        client.Flush();
        host.Transfer(first, c.LocalId);
        Poll(a, b, c);
        check("previous ownership generation rejected", third.IsOwner && first.Angle == 5 && copy.Angle == 5, "");
        c.Dispose();
        Poll(a, b);
        check("departing owner returns object to host", first.IsOwner && copy.OwnerId == a.LocalId, "");
        a.Dispose();
        Poll(b);
        using var d = Join();
        using var newcomer = World(d);
        Poll(b, d);
        check("id reuse cannot take host or ownership", d.LocalId == 1 && b.IsHost && d.HostId == b.LocalId && copy.IsOwner && newcomer.Objects.Count == 1, "");
        client.Despawn(copy);
        Poll(b, d);
        check("despawn reaches all replicas", newcomer.Objects.Count == 0 && copy.Network == null, "");
        var low = (NetProbe)client.Spawn("probe");
        var high = (NetProbe)client.Spawn("probe");
        high.Priority = 4;
        client.UpdateBudget = 1;
        high.Score = low.Score = 11;
        b.Poll();
        d.Poll();
        check("priority sends urgent changes first", client.DeferredUpdates == 1 &&
            ((NetProbe)newcomer.Objects[high.NetworkId]).Score == 11 && ((NetProbe)newcomer.Objects[low.NetworkId]).Score == 0, "");
        low.Score = 22;
        Poll(b, d);
        check("deferred state coalesces to latest value", ((NetProbe)newcomer.Objects[low.NetworkId]).Score == 22, "");
        for (var i = 0; i < 64; i++)
        {
            client.Spawn("probe");
        }
        using var e = Join();
        using var joining = World(e);
        // Announce and hear the host, then ask it for the baseline.
        e.Poll();
        b.Poll();
        e.Poll();
        b.Poll();
        e.Poll();
        check("large baseline spreads over polls", !joining.Ready && joining.Objects.Count == 32, "");
        client.Despawn(low);
        Poll(b, d, e);
        check("baseline converges across despawn", joining.Ready && joining.Objects.Count == 65 && !joining.Objects.ContainsKey(low.NetworkId), "");
        e.Dispose();
        using var slow = Join();
        slow.Poll();
        b.Poll();
        for (var i = 0; i < 514; i++)
        {
            b.Send(4, ReadOnlySpan<byte>.Empty, slow.LocalId);
        }
        Poll(b, d);
        slow.Poll();
        check("only a stalled peer is disconnected on overflow", slow.Closed && b.Connected && d.Connected && relay.PeerCount == 2, "");
    }
}
