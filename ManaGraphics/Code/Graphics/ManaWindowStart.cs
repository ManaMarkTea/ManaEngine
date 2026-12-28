namespace ManaGraphics.Code.Graphics
{
    /// <summary>
    /// Where the app's window opens: in the middle of the screen, and no bigger than fits there. A size made for a desktop
    /// monitor ran off the edge of a laptop's, title bar and all.
    /// </summary>
    public static class ManaWindowStart
    {
        // ---- Tuning ----
        /// <summary>Room kept for the window's own title bar, in screen units.</summary>
        public const int TitleBar = 32;
        /// <summary>A shrunk window leaves this much of the screen round it.</summary>
        public const int Margin = 12;

        /// <param name="wanted">The size asked for, without the title bar.</param>
        /// <param name="screen">The part of the screen windows may use.</param>
        /// <param name="shrink">Whether a window too big for the screen is made smaller, keeping its shape.</param>
        /// <returns>The place and size of the picture, under its title bar.</returns>
        public static (int X, int Y, int Width, int Height) Fit(
            (int Width, int Height) wanted, (int X, int Y, int Width, int Height) screen, bool shrink)
        {
            var (width, height) = wanted;
            if (screen.Width <= 0 || screen.Height <= 0 || width <= 0 || height <= 0)
            {
                return (50, 50, width, height);
            }
            var roomWidth = Math.Max(1, screen.Width - Margin * 2);
            var roomHeight = Math.Max(1, screen.Height - TitleBar - Margin * 2);
            var scale = Math.Min(1.0, Math.Min(roomWidth / (double)width, roomHeight / (double)height));
            if (shrink && scale < 1.0)
            {
                width = Math.Max(1, (int)(width * scale));
                height = Math.Max(1, (int)(height * scale));
            }
            // One too big to centre keeps its left edge and title bar on the screen: they are what moves the window.
            var x = screen.X + Math.Max(0, (screen.Width - width) / 2);
            var y = screen.Y + TitleBar + Math.Max(0, (screen.Height - TitleBar - height) / 2);
            return (x, y, width, height);
        }
    }
}
