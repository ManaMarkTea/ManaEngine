using ManaCore.Loading;
using ManaUI;

namespace Mana.Code.UI.ManaUi
{
    /// <summary>
    /// Loading screens games bring for their own levels. A game registers a maker at startup; a level no maker answers
    /// for gets the engine's plain card (<see cref="ManaLoadingScreenManaView"/>). A game's screen is also shown while
    /// play goes from one level to the next, where the plain card is not.
    /// </summary>
    public static class ManaLoadingScreens
    {
        private static readonly List<Func<string, ManaLoadingViewModel, UiElement?>> Makers = new();

        /// <summary>What a phone's notch, camera and home bar take from each side; a screen fills the window, and keeps its words out of these.</summary>
        public static Func<Thickness> SafeArea { get; set; } = () => default;

        /// <summary>Adds a maker: given a level's path, its screen, or null when the level is not the game's.</summary>
        public static void Register(Func<string, ManaLoadingViewModel, UiElement?> maker) => Makers.Add(maker);

        /// <summary>A game's own screen for a level, or null when none has one.</summary>
        public static UiElement? For(string? level, ManaLoadingViewModel loading)
        {
            if (string.IsNullOrEmpty(level))
            {
                return null;
            }
            var path = level.Replace('\\', '/');
            foreach (var maker in Makers)
            {
                if (maker(path, loading) is { } screen)
                {
                    return screen;
                }
            }
            return null;
        }
    }
}
