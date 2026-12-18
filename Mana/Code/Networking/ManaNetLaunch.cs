using ManaCore.Graphics;

namespace Mana.Code.Networking
{
    /// <summary>Starts the session the command line asks for (<c>--host</c>, <c>--join</c>), for a host app to own.</summary>
    public static class ManaNetLaunch
    {
        /// <summary>
        /// The relay's game name for sessions an app starts. Levels and modes are checked by the modes themselves (a
        /// mode's hello says which level it plays), so one session can carry players through stargates.
        /// </summary>
        public const string AppGame = ManaNetProtocol.AppGame;

        public static string RoomAddress(string room)
        {
            if (room.Length is < 1 or > 32 || !room.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                throw new ArgumentException("Use 1-32 letters, numbers or hyphens.");
            }
            return $"wss://hera.manamarktea.com/relay/{room}";
        }

        public static bool Requested => ManaLaunchOptions.NetHostPort != null || ManaLaunchOptions.NetJoinAddress != null;

        /// <summary>The session asked for, or null when neither option was given (or hosting is impossible here).</summary>
        public static ManaNetSession? Start()
        {
            var name = ManaLaunchOptions.NetPlayerName;
            ManaNetLag? lag = null;
            if (ManaLaunchOptions.NetLagMilliseconds > 0 || ManaLaunchOptions.NetJitterMilliseconds > 0)
            {
                lag = new ManaNetLag(ManaLaunchOptions.NetLagMilliseconds / 1000.0, ManaLaunchOptions.NetJitterMilliseconds / 1000.0);
                ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"[Net] Lagging each way by {ManaLaunchOptions.NetLagMilliseconds} ms + up to {ManaLaunchOptions.NetJitterMilliseconds} ms");
            }
            if (ManaLaunchOptions.NetJoinAddress is { } address)
            {
                var session = ManaNetSession.Join(address, AppGame, name, lag);
                session.ReconnectAttempts = 3;
                return session;
            }
            if (ManaLaunchOptions.NetHostPort is { } port && !OperatingSystem.IsBrowser())
            {
                return ManaNetSession.Host(AppGame, name, port, lag);
            }
            return null;
        }
    }
}
