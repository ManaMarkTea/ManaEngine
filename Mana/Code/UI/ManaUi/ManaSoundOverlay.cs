using ManaCore.Audio;
using ManaUI;

namespace Mana.Code.UI.ManaUi
{
    /// <summary>
    /// Every sound playing in a game, for finding one that should not be: a list with how loud each is, how far through its
    /// clip and where it comes from, and a marker in the world at each that has a place. F2 shows it and takes it away.
    /// </summary>
    public sealed class ManaSoundOverlay : UiElement
    {
        // ---- Tuning ----
        public const Key ToggleKey = Key.F2;
        /// <summary>A sound quieter than this cannot be heard, and is listed dimmed.</summary>
        public const float Audible = 0.0005f;
        /// <summary>The most rows shown; the rest are counted.</summary>
        private const int MostRows = 24;
        private const float RowHeight = 20.0f;
        private const float NameWidth = 210.0f;
        private const float BarWidth = 110.0f;
        private const float TimeWidth = 96.0f;
        private const float LoudWidth = 62.0f;
        private const float PlaceWidth = 190.0f;
        private const float Pad = 10.0f;

        private static readonly Vector4 Panel = new(0.05f, 0.06f, 0.08f, 0.94f);
        private static readonly Vector4 Track = new(1.0f, 1.0f, 1.0f, 0.14f);
        private static readonly Vector4 OneShot = new(1.0f, 0.78f, 0.25f, 1.0f);
        private static readonly Vector4 Looping = new(0.35f, 0.85f, 1.0f, 1.0f);

        /// <summary>Shown over whatever game is being played.</summary>
        public static bool Visible { get; set; }

        private readonly ManaContext _context;

        public ManaSoundOverlay(ManaContext context)
        {
            _context = context;
            IsHitTestVisible = false;
        }

        protected override Vector2 MeasureOverride(Vector2 availableSize) => Vector2.Zero;

        protected override void OnRender(ManaUiDrawList draw)
        {
            if (Root == null)
            {
                return;
            }
            var sounds = _context.Audio.Playing();
            if (_context.World.MainCamera is { } camera)
            {
                var place = camera._ViewMatrix * camera._ProjectionMatrix;
                // The furthest first, so the nearest is on top.
                foreach (var sound in sounds.Where(sound => sound.Position != null).OrderByDescending(sound => sound.Distance))
                {
                    Marker(draw, place, sound);
                }
            }
            List(draw, sounds);
        }

        private void List(ManaUiDrawList draw, IReadOnlyList<ManaPlayingSound> sounds)
        {
            var shown = Math.Min(sounds.Count, MostRows);
            var width = NameWidth + BarWidth + TimeWidth + LoudWidth + PlaceWidth + Pad * 6;
            var x = Bounds.X + 12.0f;
            var y = Bounds.Y + 12.0f;
            draw.FillRect(new UiRect(x, y, width, RowHeight * (shown + 1) + Pad * 2), Panel, new CornerRadius(6));
            x += Pad;
            y += Pad;
            var title = $"{sounds.Count} sounds playing, {sounds.Count(sound => sound.Loudness >= Audible)} to be heard";
            if (sounds.Count > shown)
            {
                title += $", {sounds.Count - shown} not listed";
            }
            Write(draw, title, x, y, width, Vector4.One);
            for (var i = 0; i < shown; i++)
            {
                y += RowHeight;
                Row(draw, sounds[i], x, y);
            }
        }

        private void Row(ManaUiDrawList draw, ManaPlayingSound sound, float x, float y)
        {
            var fade = 1.0f;
            if (sound.Loudness < Audible)
            {
                fade = 0.45f;
            }
            var ink = new Vector4(1.0f, 1.0f, 1.0f, fade);
            var colour = Colour(sound) with { W = fade };
            Write(draw, Title(sound), x, y, NameWidth, ink);
            x += NameWidth + Pad;
            draw.FillRect(new UiRect(x, y + 5.0f, BarWidth, 7.0f), Track);
            draw.FillRect(new UiRect(x, y + 5.0f, BarWidth * sound.Progress, 7.0f), colour);
            x += BarWidth + Pad;
            Write(draw, $"{sound.Seconds:0.0} / {sound.Duration:0.0} s", x, y, TimeWidth, ink);
            x += TimeWidth + Pad;
            Write(draw, $"{sound.Loudness * 100.0f:0.0} %", x, y, LoudWidth, ink);
            x += LoudWidth + Pad;
            Write(draw, Place(sound), x, y, PlaceWidth, ink);
        }

        private void Marker(ManaUiDrawList draw, in Matrix4x4 viewProjection, ManaPlayingSound sound)
        {
            var clip = Vector4.Transform(new Vector4(sound.Position!.Value, 1.0f), viewProjection);
            if (clip.W <= 0.0001f)
            {
                return;
            }
            var at = new Vector2((clip.X / clip.W * 0.5f + 0.5f) * Root!.Size.X, (0.5f - clip.Y / clip.W * 0.5f) * Root.Size.Y);
            if (!Bounds.Contains(at))
            {
                return;
            }
            var colour = Colour(sound);
            draw.FillRect(new UiRect(at.X - 7, at.Y - 7, 14, 14), new Vector4(0, 0, 0, 0.6f), new CornerRadius(7));
            draw.FillRect(new UiRect(at.X - 5, at.Y - 5, 10, 10), colour, new CornerRadius(5));
            var text = Layout($"{Title(sound)}  {sound.Distance:0} m", float.PositiveInfinity);
            draw.FillRect(new UiRect(at.X + 11, at.Y - 10, text.Size.X + 10, 20), Panel, new CornerRadius(4));
            text.Render(draw, new UiRect(at.X + 16, at.Y - 8, text.Size.X, text.Size.Y), colour);
        }

        private static Vector4 Colour(ManaPlayingSound sound)
        {
            if (sound.Loop)
            {
                return Looping;
            }
            return OneShot;
        }

        /// <summary>The file's own name, and whether it goes round.</summary>
        public static string Title(ManaPlayingSound sound)
        {
            var name = Path.GetFileNameWithoutExtension(sound.Name);
            if (string.IsNullOrEmpty(name))
            {
                name = "(no name)";
            }
            if (sound.Loop)
            {
                return name + " (loop)";
            }
            return name;
        }

        /// <summary>Where it comes from, in words.</summary>
        public static string Place(ManaPlayingSound sound)
        {
            if (sound.Position is not { } at)
            {
                return "everywhere";
            }
            return $"{sound.Distance:0} m   ({at.X:0}, {at.Y:0}, {at.Z:0})";
        }

        private void Write(ManaUiDrawList draw, string text, float x, float y, float width, Vector4 colour)
        {
            var layout = Layout(text, width);
            layout.Render(draw, new UiRect(x, y, width, RowHeight), colour);
        }

        private TextLayout Layout(string text, float width)
        {
            var layout = new TextLayout
            {
                Font = Root!.Fonts.Get(Root.Theme.FontFamilyMono, Root.Theme.FontSizeSmall, Root.Scale),
                Text = text,
                MaxWidth = width,
                Trimming = TextTrimming.CharacterEllipsis
            };
            layout.Update();
            return layout;
        }
    }
}
