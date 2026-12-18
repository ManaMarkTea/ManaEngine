namespace Mana.Code.Networking;

public enum NetAuthority { Host, Owner }
public enum ManaRpcRoute { Server, Client, Multicast }

[AttributeUsage(AttributeTargets.Property)]
public sealed class ReplicatedAttribute : Attribute
{
    public NetAuthority Authority { get; set; }
    public string? OnChanged { get; set; }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class ServerRpcAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Method)]
public sealed class ClientRpcAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Method)]
public sealed class MulticastRpcAttribute : Attribute { }

/// <summary>A replicated model. A prefab factory may attach its view to a scene node in Spawned.</summary>
public abstract class ManaNetObject
{
    private sealed record Member(Action<ManaNetWriter> Write, Func<ManaNetReader, Action> Read);
    private readonly List<Member> _fields = new();
    internal readonly List<(ManaRpcRoute Route, Func<byte, ManaNetReader, Action> Read)> Calls = new();
    internal ulong Dirty;
    internal ulong FromOwner;
    internal ulong OwnerFields;
    internal uint Revision;
    internal string Kind = "";
    internal string Schema = "";
    internal ulong All => _fields.Count switch { 64 => ulong.MaxValue, _ => (1UL << _fields.Count) - 1 };
    private int _applying = -1;
    public ManaNetWorld? Network { get; internal set; }
    public uint NetworkId { get; internal set; }
    public byte OwnerId { get; internal set; }
    public bool IsOwner => Network?.Session.LocalId == OwnerId;
    /// <summary>Higher priority sends first under a world budget. Deferred updates gain priority each poll.</summary>
    public int Priority { get; set; }
    internal int Deferred;
    public Func<byte, bool>? VisibleTo { get; set; }
    public virtual void NetworkTick(double now) { }
    public virtual void Spawned() { }
    public virtual void Despawned() { }
    protected virtual void DefineNetwork() { }

    internal void Attach(ManaNetWorld world, string kind, uint id, byte owner, uint revision)
    {
        if (NetworkId != 0)
        {
            throw new InvalidOperationException("The factory must return a fresh object.");
        }
        Kind = kind;
        NetworkId = id;
        OwnerId = owner;
        Revision = revision;
        DefineNetwork();
        Network = world;
    }

    protected void Field<T>(string name, bool owner, Action<ManaNetWriter, T> write, Func<ManaNetReader, T> read,
        Func<T> get, Action<T> set)
    {
        var index = _fields.Count;
        Schema += $"|{name}:{typeof(T).FullName}:{owner}";
        if (owner)
        {
            OwnerFields |= 1UL << index;
        }
        _fields.Add(new(w => write(w, get()), r =>
        {
            var value = read(r);
            return () =>
            {
                _applying = index;
                try
                {
                    set(value);
                }
                finally
                {
                    _applying = -1;
                }
            };
        }));
    }

    protected void SetNet<T>(ref T field, T value, int index, Action<T, T>? changed)
    {
        var bit = 1UL << index;
        if (_applying != index && Network != null)
        {
            if (!Network.Session.IsHost && (!IsOwner || (OwnerFields & bit) == 0))
            {
                throw new InvalidOperationException("No authority to change this property.");
            }
        }
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }
        var old = field;
        field = value;
        if (_applying != index && Network != null)
        {
            Dirty |= bit;
            FromOwner &= ~bit;
        }
        changed?.Invoke(old, value);
    }

    protected void Rpc(string signature, ManaRpcRoute route, Func<byte, ManaNetReader, Action> read)
    {
        Schema += $"|{route}:{signature}";
        Calls.Add((route, read));
    }

    protected void InvokeNet(byte call, byte target, Action<ManaNetWriter> write)
    {
        ArgumentNullException.ThrowIfNull(Network);
        Network.Invoke(this, call, target, write);
    }

    internal void Write(ManaNetWriter writer, ulong mask)
    {
        writer.WriteLong((long)mask);
        for (var i = 0; i < _fields.Count; i++)
        {
            if ((mask & (1UL << i)) != 0)
            {
                _fields[i].Write(writer);
            }
        }
    }

    // Decode the entire update before mutating any property.
    internal bool Apply(ManaNetReader reader, bool fromHost, bool initial)
    {
        var mask = (ulong)reader.ReadLong();
        if ((mask & ~All) != 0 || (!fromHost && (mask & ~OwnerFields) != 0) || (initial && mask != All))
        {
            return false;
        }
        var actions = new List<Action>();
        for (var i = 0; i < _fields.Count; i++)
        {
            if ((mask & (1UL << i)) != 0)
            {
                actions.Add(_fields[i].Read(reader));
            }
        }
        if (reader.Remaining != 0)
        {
            return false;
        }
        foreach (var action in actions)
        {
            action();
        }
        if (!fromHost)
        {
            Dirty |= mask;
            FromOwner |= mask;
        }
        return true;
    }
}
