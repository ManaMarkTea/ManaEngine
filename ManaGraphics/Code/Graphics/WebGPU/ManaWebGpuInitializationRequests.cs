using System.Collections.Concurrent;

namespace ManaGraphics.Code.Graphics;

// Browser adapter and device requests settle asynchronously, possibly after their context closed or a newer one started.
// The callback's userdata is a request ID, never a pointer to managed state, so a late answer finds nothing to route to.
internal static class ManaWebGpuInitializationRequests
{
    private static long _nextId;
    private static readonly ConcurrentDictionary<int, Func<nint, bool>> Pending = new();

    internal static int Register(Func<nint, bool> accept)
    {
        var id = Interlocked.Increment(ref _nextId);
        if (id <= 0 || id > int.MaxValue)
        {
            throw new InvalidOperationException("WebGPU initialization request IDs exhausted.");
        }
        Pending[(int)id] = accept;
        return (int)id;
    }

    /// <summary>Hands <paramref name="handle"/> (0 on failure) to its request; false when nobody took it, and the
    /// caller releases it.</summary>
    internal static bool Complete(int id, nint handle) =>
        Pending.TryRemove(id, out var accept) && accept(handle);

    internal static void Cancel(int id) => Pending.TryRemove(id, out _);
}
