namespace Mana.Code.Networking;

/// <summary>
/// One replicated scope per reserved session channel. Register factories before the first poll. Its host is elected
/// among the peers that have this scope open, not the session's: the member there longest (relay clock), so a peer
/// arriving never takes over a world mid-game, and one in another level never rules this one.
/// </summary>
public sealed class ManaNetWorld : IDisposable
{
    private enum Op : byte { Request, Create, State, Destroy, Call, Begin, End, Available, Leave, Here }
    private readonly Dictionary<byte, double> _members = new();
    private double _arrival;
    private double _claimAt;
    private bool _announced;
    private byte _host;
    private readonly Dictionary<string, Func<ManaNetObject>> _factories = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, ManaNetObject> _objects = new();
    private readonly Dictionary<byte, HashSet<uint>> _observers = new();
    private readonly Dictionary<byte, Queue<uint>> _baselines = new();
    private readonly List<ManaNetObject> _updates = new();
    private readonly HashSet<uint> _pending = new();
    private readonly byte _channel;
    private readonly string _scope;
    private uint _lastId;
    private bool _started;
    private bool _disposed;
    public ManaNetSession Session { get; }
    public IReadOnlyDictionary<uint, ManaNetObject> Objects => _objects;
    /// <summary>Soft byte limit on dirty updates per poll. Explicit Flush and lifecycle events bypass it.</summary>
    public int UpdateBudget { get; set; } = 64 * 1024;
    public int DeferredUpdates { get; private set; }
    public bool Ready { get; private set; }
    public string? Error { get; private set; }
    public event Action<ManaNetObject>? Created;
    public event Action<ManaNetObject>? Removed;
    /// <summary>The peer ruling this world; 0 while it is still being found.</summary>
    public byte HostId => _host;
    public bool IsHost => _host != 0 && _host == Session.LocalId;
    /// <summary>Changes with every host; messages from another term are stale and dropped.</summary>
    public uint Term { get; private set; }
    /// <summary>Peers, besides this one, with this world open.</summary>
    public IReadOnlyCollection<byte> Members => _members.Keys;
    /// <summary>Seconds (plus two round trips) a peer alone here waits to hear of an older member before it rules.</summary>
    public double ClaimDelay { get; set; } = 0.25;

    public ManaNetWorld(ManaNetSession session, string scope, byte channel = 250)
    {
        Session = session;
        _scope = scope;
        _channel = channel;
        session.Reserve(channel, Receive);
        session.Polled += Tick;
        session.PeerLeft += Left;
        session.Reconnecting += Reset;
        session.Disconnected += Closed;
    }

    public void Register(string kind, Func<ManaNetObject> factory) => _factories.Add(kind, factory);

    public ManaNetObject Spawn(string kind, byte owner = 0, Action<ManaNetObject>? initialize = null)
    {
        RequireHost();
        if (owner == 0)
        {
            owner = _host;
        }
        ArgumentNullException.ThrowIfNull(Session.Peer(owner));
        var model = _factories[kind]();
        initialize?.Invoke(model);
        model.Attach(this, kind, checked(++_lastId), owner, 1);
        _objects.Add(model.NetworkId, model);
        foreach (var (peer, visible) in _observers)
        {
            if (Interested(model, peer))
            {
                visible.Add(model.NetworkId);
                SendCreate(model, peer);
            }
        }
        Announce(model);
        return model;
    }

    private void Announce(ManaNetObject model)
    {
        model.Spawned();
        Created?.Invoke(model);
    }

    public void Transfer(ManaNetObject model, byte owner)
    {
        RequireHost(model);
        ArgumentNullException.ThrowIfNull(Session.Peer(owner));
        model.OwnerId = owner;
        model.Revision++;
        model.FromOwner = 0;
        foreach (var (peer, visible) in _observers)
        {
            if (Interested(model, peer))
            {
                visible.Add(model.NetworkId);
                SendCreate(model, peer);
            }
            else if (visible.Remove(model.NetworkId))
            {
                Send(Header(Op.Destroy, model), peer);
            }
        }
    }

    public void Despawn(ManaNetObject model)
    {
        RequireHost(model);
        foreach (var (peer, visible) in _observers)
        {
            if (visible.Remove(model.NetworkId))
            {
                Send(Header(Op.Destroy, model), peer);
            }
        }
        Remove(model);
    }

    private void Remove(ManaNetObject model)
    {
        _objects.Remove(model.NetworkId);
        model.Network = null;
        model.Despawned();
        Removed?.Invoke(model);
    }

    private void RequireHost(ManaNetObject? model = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsHost || (model != null && model.Network != this))
        {
            throw new InvalidOperationException("This operation requires the host of this world.");
        }
    }

    private ManaNetWriter Header(Op op, ManaNetObject? model = null)
    {
        var w = new ManaNetWriter();
        w.WriteString(_scope);
        w.WriteUInt(Term);
        w.WriteByte((byte)op);
        if (model != null)
        {
            w.WriteUInt(model.NetworkId);
            w.WriteUInt(model.Revision);
        }
        return w;
    }

    private void Send(ManaNetWriter writer, byte to = 0) => Session.Send(_channel, writer, to);

    private void SendCreate(ManaNetObject model, byte to)
    {
        var w = Header(Op.Create, model);
        w.WriteString(model.Kind);
        w.WriteString(model.Schema);
        w.WriteByte(model.OwnerId);
        model.Write(w, model.All);
        Send(w, to);
    }

    private static bool Interested(ManaNetObject model, byte peer) =>
        model.OwnerId == peer || (model.VisibleTo?.Invoke(peer) ?? true);

    /// <summary>Re-evaluate visibility after a team, cell or ownership change.</summary>
    public void RefreshVisibility()
    {
        RequireHost();
        foreach (var (peer, visible) in _observers)
        {
            foreach (var model in _objects.Values)
            {
                if (Interested(model, peer))
                {
                    if (visible.Add(model.NetworkId))
                    {
                        SendCreate(model, peer);
                    }
                }
                else if (visible.Remove(model.NetworkId))
                {
                    Send(Header(Op.Destroy, model), peer);
                }
            }
        }
    }

    private void Reset()
    {
        _announced = false;
        _members.Clear();
        _host = 0;
        Term = 0;
        Handover();
        foreach (var model in _objects.Values.ToArray())
        {
            Remove(model);
        }
    }

    private void Handover()
    {
        _baselines.Clear();
        _observers.Clear();
        _started = false;
        Ready = false;
        _pending.Clear();
        foreach (var model in _objects.Values)
        {
            model.Dirty = 0;
        }
    }

    private void Left(ManaNetPeer peer) => Depart(peer.Id);

    // Gone from the session or only from this world: re-elect first, so a successor takes the departed's objects.
    private void Depart(byte id)
    {
        _baselines.Remove(id);
        _observers.Remove(id);
        _members.Remove(id);
        Elect();
        if (IsHost)
        {
            foreach (var model in _objects.Values.Where(m => m.OwnerId == id).ToArray())
            {
                Transfer(model, _host);
            }
        }
    }

    private void SendHere(byte to = 0)
    {
        var w = Header(Op.Here);
        w.WriteDouble(_arrival);
        Send(w, to);
    }

    private void Elect()
    {
        if (!_announced)
        {
            return;
        }
        var best = Session.LocalId;
        var at = _arrival;
        foreach (var (id, arrived) in _members)
        {
            if (arrived < at || (arrived == at && id < best))
            {
                best = id;
                at = arrived;
            }
        }
        // Alone at the top, wait a moment for an older member to answer; the session host may rule at once.
        if (best == Session.LocalId && !Session.IsHost && Session.Time < _claimAt)
        {
            best = 0;
        }
        if (best == _host)
        {
            return;
        }
        var deposed = IsHost;
        _host = best;
        Term = 0;
        if (best != 0)
        {
            var bits = BitConverter.DoubleToInt64Bits(at);
            Term = unchecked((uint)bits ^ (uint)(bits >> 32) ^ ((uint)best << 24)) | 1;
        }
        Handover();
        if (deposed)
        {
            // An older member turned up: what this peer made while it thought it ruled is not the world's.
            foreach (var model in _objects.Values.ToArray())
            {
                Remove(model);
            }
            _lastId = 0;
        }
    }

    private void Tick()
    {
        if (!Session.Connected || _disposed)
        {
            return;
        }
        if (!_announced)
        {
            _announced = true;
            _arrival = Session.Time;
            _claimAt = _arrival + ClaimDelay + 2 * Session.RoundTrip;
            SendHere();
        }
        Elect();
        if (!_started && _host != 0)
        {
            _started = true;
            Ready = IsHost;
            if (Ready)
            {
                Send(Header(Op.Available));
            }
            else
            {
                Send(Header(Op.Request), _host);
            }
        }
        if (_baselines.Count != 0)
        {
            foreach (var peer in _baselines.Keys.ToArray())
            {
                AdvanceBaseline(peer);
            }
        }
        if (Ready)
        {
            foreach (var model in _objects.Values.ToArray())
            {
                model.NetworkTick(Session.Time);
            }
        }
        Flush(Math.Max(1, UpdateBudget));
    }

    private void AdvanceBaseline(byte peer)
    {
        var remaining = _baselines[peer];
        var visible = _observers[peer];
        // An unseen object is read at send time. Once visible, it receives ordinary deltas.
        for (var i = 0; i < 32 && remaining.TryDequeue(out var id); i++)
        {
            if (_objects.TryGetValue(id, out var model) && Interested(model, peer) && visible.Add(id))
            {
                SendCreate(model, peer);
            }
        }
        if (remaining.Count == 0)
        {
            Send(Header(Op.End), peer);
            _baselines.Remove(peer);
        }
    }

    public void Flush() => Flush(long.MaxValue);

    private void Flush(long budget)
    {
        if (!Ready || !Session.Connected)
        {
            return;
        }
        _updates.Clear();
        foreach (var model in _objects.Values)
        {
            if (model.Dirty != 0)
            {
                _updates.Add(model);
            }
        }
        _updates.Sort(static (a, b) => ((long)b.Priority + b.Deferred).CompareTo((long)a.Priority + a.Deferred));
        var start = Session.SentBytes;
        DeferredUpdates = 0;
        foreach (var model in _updates)
        {
            if (Session.SentBytes - start >= budget)
            {
                model.Deferred++;
                DeferredUpdates++;
                continue;
            }
            model.Deferred = 0;
            var w = Header(Op.State, model);
            model.Write(w, model.Dirty);
            if (IsHost)
            {
                foreach (var (peer, visible) in _observers)
                {
                    if (!visible.Contains(model.NetworkId))
                    {
                        continue;
                    }
                    // An owner can already be several samples ahead of its last upload.
                    if (model.OwnerId == peer && model.FromOwner != 0)
                    {
                        var remaining = model.Dirty & ~model.FromOwner;
                        if (remaining != 0)
                        {
                            var correction = Header(Op.State, model);
                            model.Write(correction, remaining);
                            Send(correction, peer);
                        }
                        continue;
                    }
                    Send(w, peer);
                }
            }
            else
            {
                Send(w, _host);
            }
            model.Dirty = 0;
            model.FromOwner = 0;
        }
    }

    private void Broadcast(ManaNetObject model, ManaNetWriter writer)
    {
        foreach (var (peer, visible) in _observers)
        {
            if (visible.Contains(model.NetworkId))
            {
                Send(writer, peer);
            }
        }
    }

    internal void Invoke(ManaNetObject model, byte id, byte target, Action<ManaNetWriter> write)
    {
        var call = model.Calls[id];
        if (call.Route == ManaRpcRoute.Server)
        {
            target = _host;
        }
        else
        {
            RequireHost(model);
            if (call.Route == ManaRpcRoute.Client && Session.Peer(target) == null)
            {
                throw new ArgumentException("Missing RPC destination.");
            }
        }
        Flush();
        var body = new ManaNetWriter();
        write(body);
        if (target != Session.LocalId)
        {
            var w = Header(Op.Call, model);
            w.WriteByte(id);
            w.WriteBytes(body.Written);
            if (target == 0)
            {
                Broadcast(model, w);
            }
            else
            {
                Send(w, target);
            }
        }
        if (target == Session.LocalId || target == 0)
        {
            call.Read(Session.LocalId, new ManaNetReader(body.ToArray()))();
        }
    }

    private void Receive(ManaNetMessage message)
    {
        var r = message.Body;
        if (r.ReadString() != _scope)
        {
            return;
        }
        var term = r.ReadUInt();
        var op = (Op)r.ReadByte();
        // Membership is outside the terms: it is how the members agree on one.
        if (op == Op.Here)
        {
            var arrived = r.ReadDouble();
            if (!double.IsFinite(arrived) || Session.Peer(message.From) == null)
            {
                return;
            }
            var known = _members.ContainsKey(message.From);
            _members[message.From] = arrived;
            if (!known && _announced)
            {
                SendHere(message.From);
            }
            Elect();
            return;
        }
        if (op == Op.Leave)
        {
            Depart(message.From);
            return;
        }
        if (term != Term || _host == 0)
        {
            return;
        }
        var host = message.From == _host;
        if (op == Op.Available && host)
        {
            if (_started)
            {
                Send(Header(Op.Request), _host);
            }
            return;
        }
        if (op == Op.Request && IsHost)
        {
            if (!_baselines.ContainsKey(message.From))
            {
                _observers[message.From] = new HashSet<uint>();
                _baselines[message.From] = new Queue<uint>(_objects.Keys);
                Send(Header(Op.Begin), message.From);
            }
            return;
        }
        if (!host && (!IsHost || !_observers.ContainsKey(message.From)))
        {
            return;
        }
        if (op == Op.Begin && host)
        {
            Ready = false;
            Error = null;
            _pending.Clear();
            _pending.UnionWith(_objects.Keys);
            return;
        }
        if (op == Op.End && host)
        {
            foreach (var key in _pending.ToArray())
            {
                if (_objects.TryGetValue(key, out var stale))
                {
                    Remove(stale);
                }
            }
            _pending.Clear();
            Ready = Error == null;
            return;
        }
        var id = r.ReadUInt();
        var revision = r.ReadUInt();
        if (!host && !_observers[message.From].Contains(id))
        {
            return;
        }
        _objects.TryGetValue(id, out var model);
        if (op == Op.Create && host)
        {
            var kind = r.ReadString();
            var schema = r.ReadString();
            var owner = r.ReadByte();
            var fresh = model == null;
            if (fresh && _factories.TryGetValue(kind, out var factory))
            {
                model = factory();
                model.Attach(this, kind, id, owner, revision);
            }
            if (model == null || model.Kind != kind || model.Schema != schema || Session.Peer(owner) == null)
            {
                Error = $"Incompatible network object {kind}";
                Ready = false;
                return;
            }
            if (model.Apply(r, true, true))
            {
                _pending.Remove(id);
                model.OwnerId = owner;
                model.Revision = revision;
                model.Dirty = 0;
                _lastId = Math.Max(_lastId, id);
                if (fresh)
                {
                    _objects.Add(id, model);
                    Announce(model);
                }
            }
            return;
        }
        if (model == null || (op != Op.Destroy && model.Revision != revision))
        {
            return;
        }
        switch (op)
        {
            case Op.Destroy when host:
                Remove(model);
                break;
            case Op.State when host || message.From == model.OwnerId:
                model.Apply(r, host, false);
                break;
            case Op.Call:
                var index = r.ReadByte();
                if (index >= model.Calls.Count)
                {
                    return;
                }
                var call = model.Calls[index];
                if ((call.Route == ManaRpcRoute.Server) != IsHost)
                {
                    return;
                }
                var invoke = call.Read(message.From, r);
                if (r.Remaining == 0)
                {
                    invoke();
                }
                break;
        }
    }

    private void Closed(string? reason) => Dispose();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        if (Session.Connected && _announced)
        {
            // Everyone: members drop this peer and, were it the host, elect the next.
            Send(Header(Op.Leave));
        }
        _disposed = true;
        Ready = false;
        Session.On(_channel, null);
        Session.Polled -= Tick;
        Session.PeerLeft -= Left;
        Session.Reconnecting -= Reset;
        Session.Disconnected -= Closed;
        foreach (var model in _objects.Values.ToArray())
        {
            Remove(model);
        }
    }
}
