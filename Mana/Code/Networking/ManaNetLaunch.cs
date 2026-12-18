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
        public const string AppGame = "Mana";

        public static bool Requested => ManaLaunchOptions.NetHostPort != null || ManaLaunchOptions.NetJoinAddress != null;

        /// <summary>The session asked for, or null when neither option was given (or hosting is impossible here).</summary>
        public static ManaNetSession? Start()
        {
            var name = ManaLaunchOptions.NetPlayerName;
            if (ManaLaunchOptions.NetJoinAddress is { } address)
            {
                return ManaNetSession.Join(address, AppGame, name);
            }
            if (ManaLaunchOptions.NetHostPort is { } port && !OperatingSystem.IsBrowser())
            {
                return ManaNetSession.Host(AppGame, name, port);
            }
            return null;
        }
    }
}
