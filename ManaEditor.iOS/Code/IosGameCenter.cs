using System.Reflection;
using GameKit;
using ManaCore.Graphics;

namespace ManaEditor.iOS;

/// <summary>
/// The player's Game Center nickname, for a game to call them by (<see cref="ManaLaunchOptions.PlatformPlayerName"/>).
/// Only an app built with ManaGameCenter=true asks: Game Center turns away one that Apple does not know.
/// </summary>
internal static class IosGameCenter
{
    public static void SignIn()
    {
        var enabled = typeof(IosGameCenter).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(m => m.Key == "ManaGameCenter");
        if (!enabled)
        {
            return;
        }
        GKLocalPlayer.Local.AuthenticateHandler = (signIn, error) =>
        {
            if (GKLocalPlayer.Local.Authenticated)
            {
                ManaLaunchOptions.PlatformPlayerName = GKLocalPlayer.Local.Alias;
                AppDelegate.Trace("Game Center: signed in");
                return;
            }
            // Signed out since: back to the game's own name.
            ManaLaunchOptions.PlatformPlayerName = null;
            // A player who is not signed in is offered a sheet here. It is left alone: the game plays the same without.
            if (error != null)
            {
                AppDelegate.Trace($"Game Center: {error.LocalizedDescription}");
            }
        };
    }
}
