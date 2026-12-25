using Mana;
using ManaEditor.Code.Assets;
using ManaEditor.Code.Stories;
using ManaUI;
using Button = ManaUI.Button;

namespace ManaEditor.Code.UI.ManaUi;

/// <summary>
/// Panels > Story Timeline: a story's shots laid out on a timeline -- lines, actions, camera moves, cards and
/// sounds, each where it happens -- with buttons that play one shot, or the whole story, live in the viewport.
/// </summary>
internal static class StoryTimelineManaView
{
    public const string PanelId = "story-timeline";

    private const float PixelsPerSecond = 90.0f;
    private const float LaneLabelWidth = 64.0f;
    private const float LaneHeight = 22.0f;
    private const float RulerHeight = 16.0f;

    public static UiElement Build(UiTheme theme, ManaWorld world, StoryPreview preview)
    {
        var details = new Border();
        string? selected = null;

        TextBlock Muted(string text) => new TextBlock(text).Foreground(theme.TextMuted).FontSize(theme.FontSizeSmall);

        void Show(string path)
        {
            selected = path;
            StoryTimeline story;
            try
            {
                story = StoryTimeline.Load(path);
            }
            catch (Exception exception)
            {
                details.Child = new TextBlock($"{Path.GetFileName(path)}: {exception.Message}").Wrap().Foreground(theme.Warning);
                return;
            }

            var playAll = new Button().Label("Preview story").Variant(ButtonVariant.Primary).OnClick(() => preview.Request(story, null));
            playAll.BindPolled(b => b.IsEnabled, () => !preview.IsPreparing && !preview.IsPlaying);
            var stop = new Button().Label("Stop").OnClick(preview.Stop);
            stop.BindPolled(b => b.IsEnabled, () => preview.IsPlaying);
            var clear = new Button().Label("Clear stage").OnClick(preview.ClearStage);
            clear.BindPolled(b => b.IsEnabled, () => !preview.IsPlaying);
            var status = Muted("").Wrap();
            status.BindPolled(t => t.Text, () => preview.Status);

            var shots = new StackPanel().Vertical(10);
            foreach (var shot in story.Shots)
            {
                shots.Children.Add(ShotCard(theme, story, shot, preview));
            }
            var header = new StackPanel().Vertical(6).Children(
                new TextBlock(story.Title).FontSize(theme.FontSize + 6),
                Muted($"{story.Shots.Count} shots, {story.Seconds:0.0} s at {story.Fps} fps   /   {Path.GetFileName(path)}").Wrap(),
                new StackPanel().Horizontal(8).Children(playAll, stop, clear),
                status);
            details.Child = new Grid().Columns("*").Rows("Auto, *", 10).Children(
                header,
                shots.Scrollable().Scrolls(ScrollBarVisibility.Auto, ScrollBarVisibility.Auto).GridRow(1));
        }

        var picker = new ComboBox().StretchH();
        var paths = new List<string>();
        picker.OnSelected(index =>
        {
            if (index >= 0 && index < paths.Count && paths[index] != selected)
            {
                Show(paths[index]);
            }
        });

        void Refresh()
        {
            paths = StoryTimeline.Find(ManaContentLibrary.RootFor(world)).ToList();
            if (paths.Count == 0)
            {
                details.Child = new TextBlock("No stories yet: they live in a content folder's Stories/ (see Tools/Stories/README.md).").Wrap();
                return;
            }
            var index = paths.IndexOf(selected ?? "");
            if (index < 0)
            {
                index = paths.Count - 1;
            }
            picker.Options(paths, path => Path.GetFileNameWithoutExtension(path)).Selected(index);
            Show(paths[index]);
        }

        Refresh();
        // Follows a preview asked for elsewhere (a script command) onto its story.
        details.BindPolled(b => b.Tag, () =>
        {
            if (preview.RequestedStory is { } wanted && wanted != selected && paths.Contains(wanted))
            {
                Show(wanted);
                picker.SelectedIndex = paths.IndexOf(wanted);
            }
            return null;
        });
        return new Grid().Columns("*").Rows("Auto, *", 10).Padding(12).Children(
            new Grid().Columns("*, Auto", 8).Rows("Auto").Children(picker, new Button().Label("Refresh").OnClick(Refresh).GridColumn(1)),
            details.GridRow(1));
    }

    private static UiElement ShotCard(UiTheme theme, StoryTimeline story, StoryShot shot, StoryPreview preview)
    {
        var title = $"Shot {shot.Number}   {shot.LevelName}   {shot.Seconds:0.0} s";
        if (shot.Night)
        {
            title += "   night";
        }
        var play = new Button().Label("Preview shot").OnClick(() => preview.Request(story, shot.Number));
        play.BindPolled(b => b.IsEnabled, () => !preview.IsPreparing && !preview.IsPlaying);
        var top = new Grid().Columns("*, Auto", 8).Rows("Auto").Children(
            new TextBlock(title).CenterV(), play.GridColumn(1));
        var card = new Border().Fill(theme.Surface).Outline(theme.Surface, 2).Rounded(6).PaddingOf(10);
        card.BindPolled(b => b.BorderColor, () =>
        {
            if (preview.PlayingStory == story.Path && preview.PlayingShot == shot.Number)
            {
                return theme.Accent;
            }
            return theme.Surface;
        });
        card.Child = new StackPanel().Vertical(8).Children(top, Track(theme, story, shot, preview));
        return card;
    }

    private static UiElement Track(UiTheme theme, StoryTimeline story, StoryShot shot, StoryPreview preview)
    {
        var lanes = shot.Events.Select(e => e.Lane).Distinct().OrderBy(lane => lane).ToList();
        var width = LaneLabelWidth + (float)shot.Seconds * PixelsPerSecond + 8.0f;
        var height = RulerHeight + Math.Max(1, lanes.Count) * LaneHeight;
        var canvas = new Canvas().Size(width, height);

        // Ruler: a tick and its number each second.
        for (var second = 0; second <= (int)Math.Floor(shot.Seconds); second++)
        {
            var x = LaneLabelWidth + second * PixelsPerSecond;
            canvas.Children.Add(new Border().Fill(theme.Divider).Size(1, height).At(x, 0));
            canvas.Children.Add(new TextBlock($"{second}s").Foreground(theme.TextMuted).FontSize(theme.FontSizeSmall).At(x + 3, 0));
        }
        for (var row = 0; row < lanes.Count; row++)
        {
            var y = RulerHeight + row * LaneHeight;
            if (row % 2 == 0)
            {
                canvas.Children.Add(new Border().Fill(theme.RowAlternate).Size(width, LaneHeight).At(0, y).ZIndex(-1));
            }
            canvas.Children.Add(new TextBlock(lanes[row].ToString()).Foreground(theme.TextMuted).FontSize(theme.FontSizeSmall).At(4, y + 3));
            foreach (var item in shot.Events.Where(e => e.Lane == lanes[row]))
            {
                var length = Math.Max(10.0f, (float)item.Seconds * PixelsPerSecond);
                var left = LaneLabelWidth + (float)item.At * PixelsPerSecond;
                length = Math.Min(length, Math.Max(10.0f, width - left));
                var label = new TextBlock(item.Label).FontSize(theme.FontSizeSmall).Foreground(theme.TextOnAccent).Ellipsis();
                var chip = new Border().Fill(LaneColor(theme, item.Lane)).Rounded(4).PaddingOf(4, 1)
                    .Size(length, LaneHeight - 4).Clip().WithTooltip($"{item.At:0.00} s  {item.Label}").At(left, y + 2);
                chip.Child = label;
                canvas.Children.Add(chip);
            }
        }

        // The playhead, while this shot is being filmed.
        var head = new Border().Fill(theme.Danger).Size(2, height).At(0, 0).ZIndex(10);
        head.BindPolled(b => b.Visibility, () =>
        {
            if (preview.PlayingStory == story.Path && preview.PlayingShot == shot.Number)
            {
                return Visibility.Visible;
            }
            return Visibility.Collapsed;
        });
        head.BindPolled(b => b.Margin, () =>
        {
            var seconds = Math.Min(preview.ShotSeconds, shot.Seconds);
            return new Thickness(LaneLabelWidth + (float)seconds * PixelsPerSecond, 0, 0, 0);
        });
        canvas.Children.Add(head);
        return canvas;
    }

    private static System.Numerics.Vector4 LaneColor(UiTheme theme, StoryLane lane)
    {
        switch (lane)
        {
            case StoryLane.Lines:
                return theme.Accent;
            case StoryLane.Actions:
                return theme.AxisY;
            case StoryLane.Camera:
                return theme.AxisW;
            case StoryLane.Cards:
                return theme.Warning;
            default:
                return theme.AxisX;
        }
    }
}
