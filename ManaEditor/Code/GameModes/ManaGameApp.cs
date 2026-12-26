namespace Mana.Code.GameModes
{
    /// <summary>
    /// An app that is one game rather than the start screen of all of them (the phone apps built per game): set before
    /// the host starts play, from the app's own build. Null <see cref="Game"/> is the app of every level.
    /// </summary>
    public static class ManaGameApp
    {
        /// <summary>The game's folder name (<c>Games/&lt;Game&gt;/Content</c>).</summary>
        public static string? Game { get; set; }

        /// <summary>The level it opens on, a path from the app's game folder (its <c>game.json</c> <c>start</c>).</summary>
        public static string? StartLevel { get; set; }

        /// <summary>Whether a level belongs to this app's game: the only ones its level list offers.</summary>
        public static bool Offers(string levelPath)
        {
            if (Game == null)
            {
                return true;
            }
            var path = levelPath.Replace('\\', '/');
            return path.Contains($"Games/{Game}/", StringComparison.OrdinalIgnoreCase);
        }
    }
}
