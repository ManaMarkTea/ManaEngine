namespace Mana.Code.Networking
{
    /// <summary>
    /// Frames between a client and the relay. Every frame starts with one of these bytes. The relay knows nothing of
    /// games: it numbers peers, forwards <see cref="Data"/> and keeps the clock everyone shares.
    /// </summary>
    public static class ManaNetProtocol
    {
        /// <summary>Bumped whenever a frame changes shape; the relay refuses a client of another version.</summary>
        public const ushort Version = 2;
        public const string AppGame = "Mana";

        /// <summary>Peer ids are 1..<see cref="MaxPeers"/>; 0 in a Data frame's target means everyone else.</summary>
        public const int MaxPeers = 32;

        public const byte Everyone = 0;

        // Client to relay.
        /// <summary>Hello: ushort version, string game, string player name.</summary>
        public const byte Hello = 1;
        /// <summary>Data: byte target (0 = all others), then the payload.</summary>
        public const byte Data = 2;
        /// <summary>Ping: double client time.</summary>
        public const byte Ping = 3;

        // Relay to client.
        /// <summary>Welcome: byte your id, double relay time, byte host, uint term, byte peer count, then (byte id, string name) each, you included.</summary>
        public const byte Welcome = 10;
        /// <summary>Joined: byte id, string name.</summary>
        public const byte Joined = 11;
        /// <summary>Left: byte id, byte host, uint term.</summary>
        public const byte Left = 12;
        /// <summary>Forwarded: byte sender id, then the payload.</summary>
        public const byte Forwarded = 13;
        /// <summary>Pong: double client time echoed, double relay time.</summary>
        public const byte Pong = 14;
        /// <summary>Refused: string reason. The relay closes the link after it.</summary>
        public const byte Refused = 15;
    }
}
