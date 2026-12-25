using ManaCore.Imaging;

namespace ManaStories
{
    /// <summary>
    /// Captions drawn here as pictures for ffmpeg to lay over a shot, as drawtext drew them before (so any ffmpeg will
    /// do, without drawtext): a spoken word in white with a black outline and a soft shadow, and a subtitle line on a
    /// translucent box.
    /// </summary>
    public static class StoryCaptions
    {
        /// <summary>A word picture is drawn this much larger than it settles at, so the pop-in stays sharp.</summary>
        public const double Pop = 1.3;

        /// <summary>One spoken word at <paramref name="size"/> pixels times <see cref="Pop"/>: outline size/9 (at least
        /// 4), shadow 4 by 6 at half black, as drawtext's borderw and shadowx/y had it.</summary>
        public static (int Width, int Height) RenderWord(string text, string fontPath, int size, string path)
        {
            var scale = Pop;
            var border = (int)Math.Round(Math.Max(4, size / 9) * scale);
            var shadowX = (int)Math.Round(4 * scale);
            var shadowY = (int)Math.Round(6 * scale);
            using var font = new StoryFont(fontPath, size * scale);
            var mask = TextMask.Draw(font, text, border + Math.Max(shadowX, shadowY));
            var outline = mask.Dilate(border);
            var picture = new float[mask.Width * mask.Height * 4];
            Composite(picture, mask.Width, outline, shadowX, shadowY, (0, 0, 0), 0.5f);
            Composite(picture, mask.Width, outline, 0, 0, (0, 0, 0), 1f);
            Composite(picture, mask.Width, mask, 0, 0, (1, 1, 1), 1f);
            Save(picture, mask.Width, mask.Height, path);
            return (mask.Width, mask.Height);
        }

        /// <summary>A subtitle line: white text on a box of black at 45% padded size/5 (at least 8), shadow 3 by 3 at
        /// 60% black, as drawtext's box and shadow had it.</summary>
        public static (int Width, int Height) RenderLine(string text, string fontPath, int size, string path)
        {
            var pad = Math.Max(8, size / 5);
            using var font = new StoryFont(fontPath, size);
            var mask = TextMask.Draw(font, text, pad);
            var picture = new float[mask.Width * mask.Height * 4];
            for (var i = 0; i < mask.Width * mask.Height; i++)
            {
                picture[i * 4 + 3] = 0.45f;
            }
            Composite(picture, mask.Width, mask, 3, 3, (0, 0, 0), 0.6f);
            Composite(picture, mask.Width, mask, 0, 0, (1, 1, 1), 1f);
            Save(picture, mask.Width, mask.Height, path);
            return (mask.Width, mask.Height);
        }

        // A coverage mask over a straight-alpha picture, moved by (dx, dy).
        private static void Composite(float[] picture, int width, TextMask mask, int dx, int dy, (float R, float G, float B) color, float alpha)
        {
            var height = picture.Length / 4 / width;
            for (var y = 0; y < height; y++)
            {
                var sy = y - dy;
                if (sy < 0 || sy >= mask.Height)
                {
                    continue;
                }
                for (var x = 0; x < width; x++)
                {
                    var sx = x - dx;
                    if (sx < 0 || sx >= mask.Width)
                    {
                        continue;
                    }
                    var sa = mask.Coverage[sy * mask.Width + sx] * alpha;
                    if (sa <= 0)
                    {
                        continue;
                    }
                    var i = (y * width + x) * 4;
                    var da = picture[i + 3];
                    var oa = sa + da * (1 - sa);
                    picture[i] = (color.R * sa + picture[i] * da * (1 - sa)) / oa;
                    picture[i + 1] = (color.G * sa + picture[i + 1] * da * (1 - sa)) / oa;
                    picture[i + 2] = (color.B * sa + picture[i + 2] * da * (1 - sa)) / oa;
                    picture[i + 3] = oa;
                }
            }
        }

        private static void Save(float[] picture, int width, int height, string path)
        {
            var bytes = new byte[picture.Length];
            for (var i = 0; i < picture.Length; i++)
            {
                bytes[i] = (byte)Math.Clamp(MathF.Round(picture[i] * 255f), 0, 255);
            }
            ManaImageCodec.SavePng(new ManaImage(width, height, bytes), path);
        }

        /// <summary>Text as coverage (0..1) in a box with a margin all round.</summary>
        private sealed class TextMask
        {
            public required int Width { get; init; }
            public required int Height { get; init; }
            public required float[] Coverage { get; init; }

            public static TextMask Draw(StoryFont font, string text, int margin)
            {
                var box = font.InkBox(text);
                var width = (int)Math.Ceiling(box.Right - box.Left) + margin * 2;
                var height = (int)Math.Ceiling(box.Bottom - box.Top) + margin * 2;
                var canvas = new StoryCanvas(width, height);
                font.Draw(canvas, text, margin - box.Left, margin - box.Top, (255, 255, 255, 255));
                return new TextMask { Width = canvas.Width, Height = canvas.Height, Coverage = canvas.AlphaChannel() };
            }

            /// <summary>The mask grown by a disc of <paramref name="radius"/>: an outline's coverage.</summary>
            public TextMask Dilate(int radius)
            {
                var offsets = new List<(int X, int Y)>();
                for (var y = -radius; y <= radius; y++)
                {
                    for (var x = -radius; x <= radius; x++)
                    {
                        if (x * x + y * y <= radius * radius)
                        {
                            offsets.Add((x, y));
                        }
                    }
                }
                var grown = new float[Coverage.Length];
                var source = Coverage;
                var width = Width;
                var height = Height;
                Parallel.For(0, height, y =>
                {
                    for (var x = 0; x < width; x++)
                    {
                        var best = 0f;
                        foreach (var (ox, oy) in offsets)
                        {
                            var sx = x + ox;
                            var sy = y + oy;
                            if (sx < 0 || sy < 0 || sx >= width || sy >= height)
                            {
                                continue;
                            }
                            var value = source[sy * width + sx];
                            if (value > best)
                            {
                                best = value;
                                if (best >= 1f)
                                {
                                    break;
                                }
                            }
                        }
                        grown[y * width + x] = best;
                    }
                });
                return new TextMask { Width = width, Height = height, Coverage = grown };
            }
        }
    }
}
