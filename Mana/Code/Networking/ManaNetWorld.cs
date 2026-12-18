namespace Mana.Code.Networking;

/// <summary>One replicated scope per reserved session channel. Register factories before the first poll.</summary>
public sealed class ManaNetWorld : IDisposable
{
    private enum Op : byte { Request, Create, State, Destroy, Call, Begin, End, Available, Leave }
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

    public ManaNetWorld(ManaNetSession session, string scope, byte channel = 250)
    {
        Session = session;
        _scope = scope;
        _channel = channel;
        session.Reserve(channel, Receive);
        session.Polled += Tick;
        session.PeerLeft += Left;
        session.HostChanged += Handover;
        session.Reconnecting += Reset;
        session.Disconnected += Closed;
    }

    public void Register(string kind, Func<ManaNetObject> factory) => _factories.Add(kind, factory);

    public ManaNetObject Spawn(string kind, byte owner = 0, Action<ManaNetObject>? initialize = null)
    {
        RequireHost();
        if (owner == 0)
        {
            owner = Session.HostId;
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
        if (!Session.IsHost || (model != null && model.Network != this))
        {
            throw new InvalidOperationException("This operation requires the host of this world.");
        }
    }

    private ManaNetWriter Header(Op op, ManaNetObject? model = null)
    {
        var w = new ManaNetWriter();
        w.WriteString(_scope);
        w.WriteUInt(Session.HostTerm);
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

    private void Left(ManaNetPeer peer)
    {
        _baselines.Remove(peer.Id);
        _observers.Remove(peer.Id);
        if (Session.IsHost)
        {
            foreach (var model in _objects.Values.Where(m => m.OwnerId == peer.Id).ToArray())
            {
                Transfer(model, Session.HostId);
            }
        }
    }

    private void Tick()
    {
        if (!Session.Connected || _disposed)
        {
            return;
        }
        if (!_started)
        {
            _started = true;
            Ready = Session.IsHost;
            if (Ready)
            {
                Send(Header(Op.Available));
            }
            else
            {
                Send(Header(Op.Request), Session.HostId);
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
            if (Session.IsHost)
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
                Send(w, Session.HostId);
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
            target = Session.HostId;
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
        if (r.ReadString() != _scope || r.ReadUInt() != Session.HostTerm)
        {
            return;
        }
        var op = (Op)r.ReadByte();
        var host = message.From == Session.HostId;
        if (op == Op.Available && host)
        {
            if (_started)
            {
                Send(Header(Op.Request), Session.HostId);
            }
            return;
        }
        if (op == Op.Leave && Session.IsHost)
        {
            _baselines.Remove(message.From);
            _observers.Remove(message.From);
            return;
        }
        if (op == Op.Request && Session.IsHost)
        {
            if (!_baselines.ContainsKey(message.From))
            {
                _observers[message.From] = new HashSet<uint>();
                _baselines[message.From] = new Queue<uint>(_objects.Keys);
                Send(Header(Op.Begin), message.From);
            }
            return;
        }
        if (!host && (!Session.IsHost || !_observers.ContainsKey(message.From)))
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
                if ((call.Route == ManaRpcRoute.Server) != Session.IsHost)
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
        if (Session.Connected && !Session.IsHost)
        {
            Send(Header(Op.Leave), Session.HostId);
        }
        _disposed = true;
        Ready = false;
        Session.On(_channel, null);
        Session.Polled -= Tick;
        Session.PeerLeft -= Left;
        Session.HostChanged -= Handover;
        Session.Reconnecting -= Reset;
        Session.Disconnected -= Closed;
        foreach (var model in _objects.Values.ToArray())
        {
            Remove(model);
        }
    }
}
