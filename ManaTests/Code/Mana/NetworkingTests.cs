using System.Diagnostics;
using System.Numerics;
using Mana.Code.Networking;
using ManaUI;

namespace ManaTests;

/// <summary>Multiplayer plumbing: message encoding, the relay's join/forward/leave rules, host hand-over, the shared clock, snapshot blending, and a real WebSocket round trip.</summary>
public static class NetworkingChecks
{
    // --net-lag: frames are held back but never reordered, as a stalled TCP socket delivers them.
    private static void Lag(Action<string, bool, string> check)
    {
        var relay = new ManaNetRelay("lag");
        using var quick = new ManaNetSession(new ManaLoopbackTransport(relay), "lag", "Quick");
        using var slow = new ManaNetSession(new ManaLaggedTransport(new ManaLoopbackTransport(relay), new ManaNetLag(0.03, 0.03), 7), "lag", "Slow");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!slow.Connected && watch.Elapsed.TotalSeconds < 2)
        {
            quick.Poll();
            slow.Poll();
            Thread.Sleep(1);
        }
        var order = new List<int>();
        slow.On(9, message => order.Add(message.Body.ReadInt()));
        var sent = watch.Elapsed.TotalSeconds;
        for (var i = 0; i < 20; i++)
        {
            var w = new ManaNetWriter();
            w.WriteInt(i);
            quick.Send(9, w, slow.LocalId);
        }
        quick.Poll();
        slow.Poll();
        var early = order.Count;
        while (order.Count < 20 && watch.Elapsed.TotalSeconds < sent + 2)
        {
            slow.Poll();
            Thread.Sleep(1);
        }
        var took = watch.Elapsed.TotalSeconds - sent;
        check("a lagged link holds frames back and keeps their order", slow.Connected && early == 0 && order.Count == 20
            && order.SequenceEqual(Enumerable.Range(0, 20)) && took >= 0.03, $"{took * 1000:F0} ms");
    }

    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        Encoding(check);
        Relay(check);
        Clock(check);
        Snapshots(check);
        Lag(check);
        WebSockets(check);
    }

    private static void Encoding(Action<string, bool, string> check)
    {
        var writer = new ManaNetWriter(4);
        writer.WriteByte(7);
        writer.WriteBool(true);
        writer.WriteUShort(65000);
        writer.WriteInt(-123456);
        writer.WriteDouble(1234.5678);
        writer.WriteVector3(new Vector3(1, -2, 3.5f));
        writer.WriteUnit(-0.5f);
        writer.WriteString("Kestrel ✓");
        var reader = new ManaNetReader(writer.ToArray());
        var ok = reader.ReadByte() == 7 && reader.ReadBool() && reader.ReadUShort() == 65000 && reader.ReadInt() == -123456
            && reader.ReadDouble() == 1234.5678 && reader.ReadVector3() == new Vector3(1, -2, 3.5f);
        var unit = reader.ReadUnit();
        var text = reader.ReadString();
        check("values read back as written (the buffer grows past its start)", ok && text == "Kestrel ✓" && reader.Remaining == 0, text);
        check("a unit value keeps two decimal places", MathF.Abs(unit + 0.5f) < 0.01f, $"{unit}");
        var thrown = false;
        try
        {
            new ManaNetReader(new byte[] { 1, 2 }).ReadInt();
        }
        catch (EndOfStreamException)
        {
            thrown = true;
        }
        check("reading past the end throws, never reads garbage", thrown, "");
    }

    private static void Relay(Action<string, bool, string> check)
    {
        var relay = new ManaNetRelay("Test");
        var a = new ManaNetSession(new ManaLoopbackTransport(relay), "Test", "Ann");
        a.Poll();
        check("the first player is welcomed as player 1 and hosts", a.Connected && a.LocalId == 1 && a.IsHost, $"id {a.LocalId}");

        var joined = new List<string>();
        a.PeerJoined += peer => joined.Add(peer.Name);
        var b = new ManaNetSession(new ManaLoopbackTransport(relay), "Test", "Bo");
        b.Poll();
        a.Poll();
        check("the second is player 2 and sees both", b.LocalId == 2 && b.Peers.Count == 2 && !b.IsHost && b.HostId == 1, $"id {b.LocalId}, {b.Peers.Count} peers");
        check("the first hears the second join", joined.SequenceEqual(new[] { "Bo" }), string.Join(",", joined));

        var c = new ManaNetSession(new ManaLoopbackTransport(relay), "Test", "Cy");
        c.Poll();
        a.Poll();
        b.Poll();

        var heard = new List<(byte From, int Value, byte Who)>();
        b.On(5, message => heard.Add((message.From, message.Body.ReadInt(), 2)));
        c.On(5, message => heard.Add((message.From, message.Body.ReadInt(), 3)));
        var body = new ManaNetWriter();
        body.WriteInt(42);
        a.Send(5, body);
        body.Clear();
        body.WriteInt(9);
        a.Send(5, body, to: 3);
        b.Poll();
        c.Poll();
        check("a message reaches everyone else; a targeted one only its peer",
            heard.Count == 3 && heard.Count(h => h.Value == 42) == 2 && heard.Single(h => h.Value == 9).Who == 3 && heard.All(h => h.From == 1),
            string.Join(" ", heard));

        var wrong = new ManaNetSession(new ManaLoopbackTransport(relay), "Other", "Dee");
        wrong.Poll();
        check("a client of another game is refused", wrong.Closed && !wrong.Connected && wrong.Error?.Contains("Test") == true, wrong.Error ?? "");

        var left = new List<string>();
        b.PeerLeft += peer => left.Add(peer.Name);
        a.Dispose();
        b.Poll();
        c.Poll();
        check("when the host leaves the next lowest id hosts", left.SequenceEqual(new[] { "Ann" }) && b.IsHost && !c.IsHost && c.HostId == 2, $"left {string.Join(",", left)}, host {c.HostId}");

        var d = new ManaNetSession(new ManaLoopbackTransport(relay), "Test", "Dee");
        d.Poll();
        check("a freed id is reused", d.LocalId == 1 && relay.PeerCount == 3, $"id {d.LocalId}, {relay.PeerCount} peers");
        b.Dispose();
        c.Dispose();
        d.Dispose();
        check("the relay is empty once everyone is gone", relay.PeerCount == 0, $"{relay.PeerCount}");
    }

    private static void Clock(Action<string, bool, string> check)
    {
        var watch = Stopwatch.StartNew();
        var relay = new ManaNetRelay("Test", () => 5000.0 + watch.Elapsed.TotalSeconds);
        var session = new ManaNetSession(new ManaLoopbackTransport(relay), "Test", "Ann");
        session.Poll();
        session.Poll();
        session.Poll();
        var error = Math.Abs(session.Time - relay.Time);
        check("the session's clock is the relay's", error < 0.01, $"off by {error * 1000:F2} ms, round trip {session.RoundTrip * 1000:F2} ms");
        session.Dispose();
    }

    private static void Snapshots(Action<string, bool, string> check)
    {
        var buffer = new ManaSnapshotBuffer<float>((a, b, t) => a + (b - a) * t, capacity: 4) { Delay = 0.1 };
        check("an empty buffer has nothing to show", !buffer.TrySample(1, out _, out _), "");
        buffer.Add(1.0, 0);
        buffer.Add(2.0, 10);
        buffer.TrySample(1.6, out var mid, out var stale);
        check("between two states it blends, a delay behind", MathF.Abs(mid - 5) < 1e-4f && stale == 0, $"{mid}");
        buffer.Add(1.5, 99);
        buffer.TrySample(2.6, out var held, out stale);
        check("past the newest it holds it and says how stale", held == 10 && Math.Abs(stale - 0.5) < 1e-9, $"{held}, stale {stale}");
        check("an older state arriving late is dropped", buffer.Count == 2, $"{buffer.Count}");
        for (var i = 3; i <= 8; i++)
        {
            buffer.Add(i, i * 10);
        }
        buffer.TrySample(0, out var oldest, out _);
        check("the ring keeps the newest few", buffer.Count == 4 && oldest == 50 && buffer.NewestTime == 8, $"{buffer.Count}, oldest {oldest}");
    }

    private static void WebSockets(Action<string, bool, string> check)
    {
        using var server = new ManaWebSocketRelayServer(new ManaNetRelay("Test"), port: 0, loopbackOnly: true);
        var address = $"ws://127.0.0.1:{server.Port}";
        using var a = ManaNetSession.Join(address, "Test", "Ann");
        using var b = ManaNetSession.Join(address, "Test", "Bo");
        var got = -1;
        b.On(1, message => got = message.Body.ReadInt());
        var watch = Stopwatch.StartNew();
        var sent = false;
        while (watch.Elapsed.TotalSeconds < 5 && got < 0)
        {
            a.Poll();
            b.Poll();
            if (!sent && a.Connected && b.Connected && a.Peers.Count == 2)
            {
                var body = new ManaNetWriter();
                body.WriteInt(1234);
                a.Send(1, body);
                sent = true;
            }
            Thread.Sleep(2);
        }
        check("two clients meet through a WebSocket relay and talk", got == 1234, $"got {got} in {watch.ElapsedMilliseconds} ms; {a.Error ?? b.Error ?? "no error"}");
        check("ws://host gets the default port", ManaNetSession.ParseAddress("192.168.1.5").Port == ManaWebSocketRelayServer.DefaultPort
            && ManaNetSession.ParseAddress("wss://relay.example.com/net").Port == 443, "");
    }
}
