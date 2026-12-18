namespace Mana.Code.Networking
{
    /// <summary>
    /// One client's link to a relay: whole frames in order (WebSocket messages, or in-process queues for tests and the
    /// host's own player). Send may be called from any thread and never blocks; frames arrive on the game's thread
    /// through <see cref="TryReceive"/>.
    /// </summary>
    public interface IManaNetTransport : IDisposable
    {
        /// <summary>Connected and not yet closed. False while still connecting.</summary>
        bool IsOpen { get; }

        /// <summary>Closed, by either end or by an error.</summary>
        bool IsClosed { get; }

        /// <summary>Why it closed, when it was not asked to.</summary>
        string? Error { get; }

        void Send(byte[] frame);

        bool TryReceive(out byte[] frame);
    }
}
