#if MANA_BROWSER
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace ManaEditor.Web
{
    /// <summary>
    /// What the page's in-game menu (main.js) asks of the game: pause while it is open, and restart. Choosing another
    /// level is the page's own business -- it goes back to the selector, which starts a fresh game.
    /// </summary>
    [SupportedOSPlatform("browser")]
    public static partial class BrowserGameControls
    {
        [JSExport]
        internal static void SetPaused(bool paused)
        {
            BrowserPlayGameMode.Paused = paused;
        }

        /// <summary>True when the level's game mode handles Escape itself, so the page should not open its menu.</summary>
        [JSExport]
        internal static bool ModeHandlesEscape() => BrowserPlayGameMode.Current?.ModeHandlesEscape == true;

        /// <summary>The on-screen controls the level's modes want now: stick, swipe, pointer, twin, drive or fingers.</summary>
        [JSExport]
        internal static string TouchControls() => BrowserPlayGameMode.Current?.TouchControlsName ?? "stick";

        /// <summary>The context button the modes want now, as "label|key code"; empty for none.</summary>
        [JSExport]
        internal static string TouchAction() => BrowserPlayGameMode.Current?.TouchActionText ?? "";

        /// <summary>The layout only fits on its side, so a phone held upright should be asked to turn.</summary>
        [JSExport]
        internal static bool PrefersLandscape() => BrowserPlayGameMode.Current?.PrefersLandscape == true;

        /// <summary>The aiming stick: x and y up to 1, screen directions; zero when let go.</summary>
        [JSExport]
        internal static void SetTouchAim(double x, double y)
        {
            BrowserPlayGameMode.Current?.SetTouchAim(new Vector2((float)x, (float)y));
        }

        /// <summary>The page found itself on a phone or tablet: modes show their touch controls from here on.</summary>
        [JSExport]
        internal static void UseTouchScreen()
        {
            Mana.Code.Input.ManaTouchInput.Shared.IsTouchScreen = true;
            Mana.Code.UI.ManaUi.ManaStatusBar.Visible = false;
        }

        /// <summary>A finger for a mode's own controls: phase 0 down, 1 moved, 2 lifted; x and y shares of the canvas.</summary>
        [JSExport]
        internal static void TouchFinger(int phase, int id, double x, double y, double aspect)
        {
            var touch = Mana.Code.Input.ManaTouchInput.Shared;
            var at = new Vector2((float)x, (float)y);
            if (aspect > 0)
            {
                touch.Aspect = (float)aspect;
            }
            switch (phase)
            {
                case 0:
                    touch.Begin(id, at);
                    break;
                case 1:
                    touch.Move(id, at);
                    break;
                default:
                    touch.End(id);
                    break;
            }
        }

        [JSExport]
        internal static void TouchClear() => Mana.Code.Input.ManaTouchInput.Shared.Clear();

        /// <summary>The browser's deviceorientation beta and gamma, and how far the screen is turned (0, 90, 180, 270).</summary>
        [JSExport]
        internal static void SetTilt(double beta, double gamma, int screenAngle)
        {
            var g = Mana.Code.Input.ManaTouchInput.GravityFromOrientation((float)beta, (float)gamma);
            // Into the screen's frame: a phone turned on its side turns gravity the other way round.
            switch (((screenAngle % 360) + 360) % 360)
            {
                case 90:
                    g = new System.Numerics.Vector3(-g.Y, g.X, g.Z);
                    break;
                case 180:
                    g = new System.Numerics.Vector3(-g.X, -g.Y, g.Z);
                    break;
                case 270:
                    g = new System.Numerics.Vector3(g.Y, -g.X, g.Z);
                    break;
            }
            Mana.Code.Input.ManaTouchInput.Shared.Gravity = g;
        }

        [JSExport]
        internal static void Restart()
        {
            BrowserPlayGameMode.Current?.Restart();
        }
    }
}
#endif
