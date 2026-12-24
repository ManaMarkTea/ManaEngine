using Mana;
using Mana.Code.Content;
using ManaCore.Assets;
using ManaEditor.Code.Assets;
using ManaUI;
using Button = ManaUI.Button;

namespace ManaEditor.Code.UI.ManaUi;

/// <summary>Profiles are scoped to a content mount. Only the selected prefab needs a thumbnail.</summary>
internal static class CharactersManaView
{
    public const string PanelId = "characters";

    public static UiElement Build(UiTheme theme, ManaWorld world)
    {
        var root = ManaContentLibrary.RootFor(world);
        var model = ProjectAssetViewModel.For(world);
        var listing = new StackPanel().Vertical(3);
        var details = new Border();
        string? selected = null;

        TextBlock Label(string text) => new TextBlock(text).Foreground(theme.TextMuted).FontSize(theme.FontSizeSmall);

        void Show(ManaCharacterProfile profile)
        {
            selected = profile.Path;
            var path = ManaContentMounts.FullPath(root, profile.Prefab);
            var info = new StackPanel().Vertical(6).CenterV().Children(
                new TextBlock(profile.Name).FontSize(theme.FontSize + 8),
                new TextBlock(profile.Role).Foreground(theme.Accent).Wrap(),
                Label($"{profile.Id}   /   {profile.Height:0.##} m").Wrap());
            UiElement preview = new TextBlock("Prefab missing").Wrap().Foreground(theme.Warning);
            if (path != null && File.Exists(path))
            {
                preview = Preview(model, path);
                var edit = new Button().Label("Edit prefab").OnClick(() => model.OpenPrefab(path));
                edit.BindPolled(b => b.IsEnabled, () => model.CanEdit && !model.IsEditing);
                info.Children.Add(edit);
            }
            var card = new Grid().Columns("124, *", 14).Rows("Auto").Children(preview.Center(), info.GridColumn(1));
            var voice = new Grid().Columns("*, Auto", 8).Rows("Auto").Children(
                Label("OPENAI VOICECASTER ID").CenterV(), new Button().Label("Copy ID")
                    .OnClick(() => TextBox.Clipboard.Text = profile.OpenAiVoiceCasterId).GridColumn(1));
            var body = new StackPanel().Vertical(10).Children(
                new Border().Fill(theme.Surface).Rounded(6).PaddingOf(10).Content(card),
                Label("BACKSTORY"), new TextBlock(profile.Backstory).Wrap(),
                voice, Label(profile.OpenAiVoiceCasterId).Wrap(),
                new TextBlock(profile.Direction).Wrap(),
                Label("PREFAB"), new TextBlock(profile.Prefab).Wrap(),
                new StackPanel().Horizontal(8).Children(
                    new Button().Label("Copy config").OnClick(() => TextBox.Clipboard.Text = profile.Config.ToString()),
                    new Button().Label("Copy file path").OnClick(() => TextBox.Clipboard.Text = profile.Path)));
            details.Child = body.Scrollable();
        }

        void Refresh()
        {
            listing.Children.Clear();
            var profiles = new List<ManaCharacterProfile>();
            foreach (var mount in ManaContentMounts.For(root))
            {
                var errors = new List<string>();
                var items = ManaCharacterProfile.ReadAll(mount.Root, errors.Add).ToList();
                if (items.Count == 0 && errors.Count == 0)
                {
                    continue;
                }
                var heading = mount.Name;
                if (mount.IsMain)
                {
                    heading = "Project";
                }
                listing.Children.Add(Label(heading).Wrap());
                foreach (var profile in items)
                {
                    profiles.Add(profile);
                    var button = new Button().Label(profile.Name).StretchH().OnClick(() => Show(profile));
                    button.BindPolled(b => b.Variant, () =>
                    {
                        if (selected == profile.Path)
                        {
                            return ButtonVariant.Primary;
                        }
                        return ButtonVariant.Subtle;
                    });
                    listing.Children.Add(button);
                }
                foreach (var error in errors)
                {
                    listing.Children.Add(new TextBlock(error).Wrap().Foreground(theme.Warning));
                }
            }
            if (profiles.Count == 0)
            {
                details.Child = new TextBlock("Add a character JSON file under Content/Characters, then refresh.").Wrap();
                return;
            }
            Show(profiles.FirstOrDefault(p => p.Path == selected) ?? profiles[0]);
        }

        Refresh();
        return new Grid().Columns("155, *", 14).Rows("*").Padding(12).Children(
            new Grid().Columns("*").Rows("Auto, *", 10).Children(
                new Button().Label("Refresh").OnClick(Refresh), listing.Scrollable().GridRow(1)),
            details.GridColumn(1));
    }

    private static UiImage Preview(ProjectAssetViewModel model, string path)
    {
        var image = new UiImage
        {
            Fit = UiImageFit.Contain, Width = 124, Height = 124,
            SourceSize = new Vector2(MeshThumbnailCache.ThumbnailSize)
        };
        var sync = MeshImportManaView.Throttled<object?>(() =>
        {
            if (image.Root is { } owner && MeshImportManaView.IsThumbnailRequestVisible(image))
            {
                var images = MeshThumbnailImages.For(owner);
                images.Touch(owner, path);
                model.Assets.Thumbnails?.Request(path);
                if (images.HasImage(path))
                {
                    image.SourceUv = images.UvFor(path);
                }
            }
            return null;
        });
        image.BindPolled(el => el.Tag, sync);
        return image;
    }
}
