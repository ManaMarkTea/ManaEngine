using Mana.Code.Automation;
using ManaUI;

namespace Mana.Code.UI.ManaUi
{
    /// <summary>
    /// A small label along the bottom while a script drives the game, so that whoever sees it knows not to touch: what is
    /// being tried (the script's "describe") and about how long is left. Never in the script's own pictures and films.
    /// </summary>
    public static class ManaScriptBanner
    {
        private const float FontSize = 11.0f;
        // On a phone, read at arm's length, and clear of the screen's very edge.
        private const float TouchFontSize = 14.0f;
        private const float TouchLift = 8.0f;

        public static UiElement Build(UiTheme theme, Func<ManaCommandRunner?> script)
        {
            var size = FontSize;
            var lift = 0.0f;
            if (Input.ManaTouchInput.Shared.IsTouchScreen)
            {
                size = TouchFontSize;
                lift = TouchLift;
            }
            var label = new TextBlock().FontSize(size).Foreground(theme.TextOnAccent);
            label.BindTextPolled(() =>
            {
                if (script() is { } runner)
                {
                    return Describe(runner.Description, runner.SecondsLeft, runner.IsFinished, ManaCore.Diagnostics.ManaLog.Problems);
                }
                return string.Empty;
            });
            var banner = new Border().Fill(theme.Accent).PaddingOf(8.0f, 2.0f).Content(label).CenterH().Bottom();
            banner.Margin = new Thickness(0.0f, 0.0f, 0.0f, lift);
            banner.IsHitTestVisible = false;
            banner.BindPolled(el => el.Visibility, () =>
            {
                if (script() is { IsCapturing: false })
                {
                    return Visibility.Visible;
                }
                return Visibility.Collapsed;
            });
            return banner;
        }

        public static string Describe(string description, double secondsLeft, bool finished, int problems = 0)
        {
            var what = "Test";
            if (description.Length > 0)
            {
                what = $"Test: {description}";
            }
            if (problems > 0)
            {
                what += $" - {problems} did not load";
            }
            if (finished)
            {
                return $"{what} - done, reopen to play";
            }
            var seconds = (int)Math.Ceiling(secondsLeft);
            if (seconds <= 0)
            {
                return $"{what} - running";
            }
            return $"{what} - about {seconds / 60}:{seconds % 60:00} left";
        }
    }
}
