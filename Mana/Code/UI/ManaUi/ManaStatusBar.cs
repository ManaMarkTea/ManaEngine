using System.Globalization;
using ManaUI;

namespace Mana.Code.UI.ManaUi
{
    /// <summary>
    /// The slim line along the bottom of every game: frames a second, the time a frame takes, the slowest frame of the
    /// last couple of seconds (a stutter an average hides), and the time of day. F7 takes it away and brings it back.
    /// </summary>
    public static class ManaStatusBar
    {
        public const Key ToggleKey = Key.F7;

        public const float Height = 20.0f;

        /// <summary>Seconds a slow frame stays on the readout.</summary>
        private const double SlowestSeconds = 2.0;

        /// <summary>The numbers change this often: every frame, they cannot be read.</summary>
        private const double RefreshSeconds = 0.25;

        // A frame longer than this is a stutter you can see, at 60 frames a second.
        private const double StutterMilliseconds = 25.0;

        /// <summary>Off to begin with on a touch screen: a phone has no room for it, and no F7.</summary>
        public static bool Visible { get; set; } = !Input.ManaTouchInput.Shared.IsTouchScreen;

        /// <summary><paramref name="content"/> with the bar under it, so nothing of the game's own is covered.</summary>
        public static Grid Under(UiElement content, UiTheme theme)
        {
            var bar = Build(theme);
            bar.BindPolled(el => el.Visibility, () =>
            {
                if (Visible)
                {
                    return Visibility.Visible;
                }
                return Visibility.Collapsed;
            });
            return new Grid().Columns("*").Rows("*, Auto").Children(content.GridRow(0), bar.GridRow(1));
        }

        private static UiElement Build(UiTheme theme)
        {
            var frames = new ManaFrameReadout(SlowestSeconds, RefreshSeconds);
            var rate = Field(theme, 58.0f);
            // The one binding that runs every frame the bar shows, so it is also what counts them.
            rate.BindTextPolled(() =>
            {
                frames.Add(ManaTime.GlobalTime.DeltaTime.TotalSeconds);
                return $"{frames.FramesPerSecond:0} fps";
            });
            var time = Field(theme, 62.0f);
            time.BindTextPolled(() => $"{frames.Milliseconds:0.0} ms");
            var slowest = Field(theme, 110.0f);
            slowest.BindTextPolled(() => $"slowest {frames.SlowestMilliseconds:0} ms");
            slowest.BindPolled(el => el.Foreground, () =>
            {
                if (frames.SlowestMilliseconds > StutterMilliseconds)
                {
                    return theme.Warning;
                }
                return theme.TextMuted;
            });
            var clock = Field(theme, 80.0f).Right();
            clock.BindTextPolled(() => DateTime.Now.ToString("t", CultureInfo.CurrentCulture));

            var row = new Grid().Columns("Auto, Auto, Auto, *").Rows("*").Children(
                rate.GridColumn(0), time.GridColumn(1), slowest.GridColumn(2), clock.GridColumn(3));
            var bar = new Border().Fill(theme.Surface).PaddingOf(8.0f, 0.0f).Content(row);
            bar.Height = Height;
            bar.IsHitTestVisible = false;
            return bar;
        }

        // A fixed width each, so a digit more or less moves nothing.
        private static TextBlock Field(UiTheme theme, float width)
        {
            return new TextBlock()
                .FontFamily(theme.FontFamilyMono)
                .FontSize(theme.FontSizeSmall)
                .Foreground(theme.Text)
                .Align(TextAlignment.Right)
                .CenterV()
                .Width(width);
        }
    }

    /// <summary>Frame times gathered into numbers that hold still long enough to read.</summary>
    public sealed class ManaFrameReadout(double slowestSeconds, double refreshSeconds)
    {
        private readonly Queue<(double At, double Seconds)> _recent = new();
        private double _now;
        private double _gathered;
        private int _count;

        public double FramesPerSecond { get; private set; }
        public double Milliseconds { get; private set; }
        public double SlowestMilliseconds { get; private set; }

        public void Add(double seconds)
        {
            if (seconds <= 0.0 || !double.IsFinite(seconds))
            {
                return;
            }
            _now += seconds;
            _gathered += seconds;
            _count++;
            _recent.Enqueue((_now, seconds));
            while (_recent.Peek().At < _now - slowestSeconds)
            {
                _recent.Dequeue();
            }
            if (_gathered < refreshSeconds)
            {
                return;
            }
            FramesPerSecond = _count / _gathered;
            Milliseconds = _gathered / _count * 1000.0;
            SlowestMilliseconds = _recent.Max(frame => frame.Seconds) * 1000.0;
            _gathered = 0.0;
            _count = 0;
        }
    }
}
