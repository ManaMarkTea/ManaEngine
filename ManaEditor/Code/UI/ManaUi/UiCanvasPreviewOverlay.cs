using Mana;
using Mana.Code.Components;
using Mana.Code.Content;
using Mana.Code.UI;
using Mana.Code.GameModes;
using ManaEditor.Code.Levels;
using ManaUI;

namespace ManaEditor.Code.UI.ManaUi
{
    /// <summary>
    /// The level's UI canvases drawn over the viewport while editing, so a HUD is seen where it will sit before play.
    /// Bound to the mode's view model type only: bindings show their design-time values, and nothing takes the pointer.
    /// </summary>
    public sealed class UiCanvasPreviewOverlay : Grid
    {
        // Polling the layout files' times is disk work; a few times a second is enough to follow the UI Designer.
        private const int FileCheckInterval = 30;

        private readonly UiTheme _theme;
        private readonly ManaWorld _world;
        private readonly Dictionary<ManaUiCanvasComponent, Preview> _previews = new();
        private readonly Dictionary<string, Type?> _viewModelTypes = new(StringComparer.OrdinalIgnoreCase);
        private long _pass;
        private int _passesSinceFileCheck;

        public UiCanvasPreviewOverlay(UiTheme theme, ManaWorld world)
        {
            _theme = theme;
            _world = world;
            IsHitTestVisible = false;
            this.BindPolled(o => o.Visibility, () => Shows(world) switch
            {
                true => Visibility.Visible,
                false => Visibility.Collapsed
            });
            this.BindPolled(o => o.CanvasPass, () => world.UiCanvasPass);
        }

        // Play draws the real canvases with live view models; gizmos off is a picture of the scene alone.
        private static bool Shows(ManaWorld world)
        {
            if (!ManaEditorGizmos.Visible)
            {
                return false;
            }
            return world.Context?.GameMode is not VoxelEditorGameMode { IsPlaying: true } and not VoxelEditorGameMode { IsEjected: true };
        }

        /// <summary>Binding target only: a new world update means the canvas list may have changed.</summary>
        public long CanvasPass
        {
            get => _pass;
            set
            {
                if (_pass == value)
                {
                    return;
                }
                _pass = value;
                if (Visibility == Visibility.Visible)
                {
                    Sync();
                }
            }
        }

        private void Sync()
        {
            var live = _world.UiCanvases.Where(c => c.Space == ManaCanvasSpace.Screen).ToArray();
            var checkFiles = ++_passesSinceFileCheck >= FileCheckInterval;
            if (checkFiles)
            {
                _passesSinceFileCheck = 0;
            }

            foreach (var (canvas, preview) in _previews.ToArray())
            {
                if (!live.Contains(canvas) || preview.Key != KeyOf(canvas) || (checkFiles && preview.Written != WrittenAt(canvas)))
                {
                    Children.Remove(preview.Host);
                    _previews.Remove(canvas);
                }
            }

            foreach (var canvas in live)
            {
                if (_previews.ContainsKey(canvas))
                {
                    continue;
                }

                var layout = canvas.Build(_theme, viewModelType: ViewModelType(canvas.BindingSource));
                var host = new Border { Child = layout.Root, IsHitTestVisible = false };
                host.BindPolled(b => b.Visibility, () => canvas.Visible switch
                {
                    true => Visibility.Visible,
                    false => Visibility.Collapsed
                });
                _previews.Add(canvas, new Preview(host, KeyOf(canvas), WrittenAt(canvas)));
                Children.Add(host);
            }
        }

        private Type? ViewModelType(string source)
        {
            if (string.IsNullOrEmpty(source))
            {
                return null;
            }
            if (!_viewModelTypes.TryGetValue(source, out var type))
            {
                type = ManaLevelGameModes.Create(source)?.HudViewModelType;
                _viewModelTypes[source] = type;
            }
            return type;
        }

        private static string KeyOf(ManaUiCanvasComponent canvas)
            => $"{canvas.Layout.AssetId}|{canvas.Layout.AssetPath}|{canvas.BindingSource}";

        private static DateTime WrittenAt(ManaUiCanvasComponent canvas)
        {
            if (ManaContentAssets.Resolve(canvas.Layout, UiMarkup.Extension) is { } file && File.Exists(file))
            {
                return File.GetLastWriteTimeUtc(file);
            }
            return default;
        }

        private readonly record struct Preview(Border Host, string Key, DateTime Written);
    }
}
