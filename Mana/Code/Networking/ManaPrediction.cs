namespace Mana.Code.Networking;

/// <summary>Fixed-step prediction for immutable states. The step must be deterministic and free of side effects.
/// Send each input with Tick. The authority replies with its state after the last processed input.</summary>
public sealed class ManaPrediction<TState, TInput>
{
    private readonly Func<TState, TInput, TState> _step;
    private readonly TInput[] _history;
    private long _confirmed = -1;

    public ManaPrediction(TState initial, Func<TState, TInput, TState> step, int capacity = 128)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _history = new TInput[capacity];
        _step = step;
        State = initial;
    }

    public TState State { get; private set; }
    public long Tick { get; private set; }

    public long Predict(TInput input)
    {
        State = _step(State, input);
        _history[Tick % _history.Length] = input;
        return ++Tick;
    }

    /// <summary>Replay unacknowledged inputs. If the history expired, request a fresh baseline.</summary>
    public bool Reconcile(long tick, TState authoritative)
    {
        if (tick <= _confirmed || tick > Tick || Tick - tick > _history.Length)
        {
            return false;
        }
        _confirmed = tick;
        State = authoritative;
        for (var i = tick; i < Tick; i++)
        {
            State = _step(State, _history[i % _history.Length]);
        }
        return true;
    }

    public void Reset(long tick, TState state)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tick);
        Array.Clear(_history);
        _confirmed = Tick = tick;
        State = state;
    }
}
