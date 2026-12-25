using System.Runtime.InteropServices;
using ManaCore.Imaging;
using StbTrueTypeSharp;

namespace ManaStories
{
    /// <summary>
    /// One TrueType face at one size, measured and drawn as Pillow's ImageFont did for the Python tools: the size is
    /// the em in pixels, and text is placed by its ascender line ("a" anchors) or its middle ("m").
    /// </summary>
    public sealed unsafe class StoryFont : IDisposable
    {
        private readonly StbTrueType.stbtt_fontinfo _info = new();
        private GCHandle _pin;

        public StoryFont(string path, double size)
        {
            var data = File.ReadAllBytes(path);
            _pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            var pointer = (byte*)_pin.AddrOfPinnedObject();
            if (StbTrueType.stbtt_InitFont(_info, pointer, StbTrueType.stbtt_GetFontOffsetForIndex(pointer, 0)) == 0)
            {
                _pin.Free();
                throw new InvalidDataException($"{path} is not a font stb_truetype can read.");
            }
            Scale = StbTrueType.stbtt_ScaleForMappingEmToPixels(_info, (float)size);
            int ascent, descent, gap;
            StbTrueType.stbtt_GetFontVMetrics(_info, &ascent, &descent, &gap);
            Ascent = ascent * Scale;
            Descent = descent * Scale;
        }

        public float Scale { get; }
        /// <summary>Pixels above the baseline (positive) and below it (negative).</summary>
        public double Ascent { get; }
        public double Descent { get; }

        /// <summary>Pillow's textlength: advances and kerning, in pixels.</summary>
        public double Length(string text)
        {
            double x = 0;
            var codepoints = Codepoints(text);
            for (var i = 0; i < codepoints.Count; i++)
            {
                int advance, bearing;
                StbTrueType.stbtt_GetCodepointHMetrics(_info, codepoints[i], &advance, &bearing);
                x += advance * Scale;
                if (i + 1 < codepoints.Count)
                {
                    x += StbTrueType.stbtt_GetCodepointKernAdvance(_info, codepoints[i], codepoints[i + 1]) * Scale;
                }
            }
            return x;
        }

        /// <summary>Pillow's textbbox at (0, 0): the inked box, x from the pen's start, y down from the ascender line.</summary>
        public (double Left, double Top, double Right, double Bottom) InkBox(string text)
        {
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            foreach (var (codepoint, x) in Layout(text))
            {
                int x0, y0, x1, y1;
                StbTrueType.stbtt_GetCodepointBitmapBoxSubpixel(_info, codepoint, Scale, Scale, (float)(x - Math.Floor(x)), 0, &x0, &y0, &x1, &y1);
                if (x1 <= x0 || y1 <= y0)
                {
                    continue;
                }
                left = Math.Min(left, Math.Floor(x) + x0);
                right = Math.Max(right, Math.Floor(x) + x1);
                top = Math.Min(top, Ascent + y0);
                bottom = Math.Max(bottom, Ascent + y1);
            }
            if (left == double.MaxValue)
            {
                return (0, 0, Length(text), Ascent - Descent);
            }
            return (Math.Min(0, left), top, Math.Max(right, Length(text)), bottom);
        }

        private List<(int Codepoint, double X)> Layout(string text)
        {
            var placed = new List<(int, double)>();
            double x = 0;
            var codepoints = Codepoints(text);
            for (var i = 0; i < codepoints.Count; i++)
            {
                placed.Add((codepoints[i], x));
                int advance, bearing;
                StbTrueType.stbtt_GetCodepointHMetrics(_info, codepoints[i], &advance, &bearing);
                x += advance * Scale;
                if (i + 1 < codepoints.Count)
                {
                    x += StbTrueType.stbtt_GetCodepointKernAdvance(_info, codepoints[i], codepoints[i + 1]) * Scale;
                }
            }
            return placed;
        }

        private static List<int> Codepoints(string text)
        {
            var list = new List<int>();
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length)
                {
                    list.Add(char.ConvertToUtf32(text[i], text[i + 1]));
                    i++;
                }
                else
                {
                    list.Add(text[i]);
                }
            }
            return list;
        }

        /// <summary>Draws text with its pen starting at x and its ascender line at y (Pillow's "la" anchor).</summary>
        public void Draw(StoryCanvas canvas, string text, double x, double y, (byte R, byte G, byte B, byte A) color)
        {
            var baseline = y + Ascent;
            foreach (var (codepoint, offset) in Layout(text))
            {
                var penX = x + offset;
                var whole = Math.Floor(penX);
                var shift = (float)(penX - whole);
                var baseWhole = Math.Floor(baseline);
                var shiftY = (float)(baseline - baseWhole);
                int x0, y0, x1, y1;
                StbTrueType.stbtt_GetCodepointBitmapBoxSubpixel(_info, codepoint, Scale, Scale, shift, shiftY, &x0, &y0, &x1, &y1);
                var width = x1 - x0;
                var height = y1 - y0;
                if (width <= 0 || height <= 0)
                {
                    continue;
                }
                var mask = new byte[width * height];
                fixed (byte* output = mask)
                {
                    StbTrueType.stbtt_MakeCodepointBitmapSubpixel(_info, output, width, height, width, Scale, Scale, shift, shiftY, codepoint);
                }
                canvas.Blend(mask, width, height, (int)whole + x0, (int)baseWhole + y0, color);
            }
        }

        /// <summary>Draws text placed by an anchor as Pillow names them: "la" (default), "ma", "ra", "mm".</summary>
        public void Draw(StoryCanvas canvas, string text, double x, double y, (byte R, byte G, byte B, byte A) color, string anchor)
        {
            var length = Length(text);
            switch (anchor[0])
            {
                case 'm':
                    x -= length / 2;
                    break;
                case 'r':
                    x -= length;
                    break;
            }
            if (anchor[1] == 'm')
            {
                // The middle between ascender and descender.
                y -= (Ascent - Descent) / 2;
            }
            Draw(canvas, text, x, y, color);
        }

        public void Dispose()
        {
            if (_pin.IsAllocated)
            {
                _pin.Free();
            }
        }
    }

    /// <summary>A transparent RGBA picture to draw cards and titles into, saved as PNG.</summary>
    public sealed class StoryCanvas
    {
        private readonly float[] _pixels;   // straight alpha, 0..1

        public StoryCanvas(int width, int height)
        {
            Width = Math.Max(1, width);
            Height = Math.Max(1, height);
            _pixels = new float[Width * Height * 4];
        }

        public int Width { get; }
        public int Height { get; }

        private void Over(int x, int y, (byte R, byte G, byte B, byte A) color, float coverage)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height || coverage <= 0)
            {
                return;
            }
            var i = (y * Width + x) * 4;
            var sa = coverage * color.A / 255f;
            var da = _pixels[i + 3];
            var oa = sa + da * (1 - sa);
            if (oa <= 0)
            {
                return;
            }
            _pixels[i] = (color.R / 255f * sa + _pixels[i] * da * (1 - sa)) / oa;
            _pixels[i + 1] = (color.G / 255f * sa + _pixels[i + 1] * da * (1 - sa)) / oa;
            _pixels[i + 2] = (color.B / 255f * sa + _pixels[i + 2] * da * (1 - sa)) / oa;
            _pixels[i + 3] = oa;
        }

        public void Blend(byte[] mask, int width, int height, int left, int top, (byte R, byte G, byte B, byte A) color)
        {
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    Over(left + x, top + y, color, mask[y * width + x] / 255f);
                }
            }
        }

        /// <summary>A filled rounded rectangle over pixels x0..x1, y0..y1 inclusive (Pillow's box), edges smoothed.</summary>
        public void RoundedRectangle(double x0, double y0, double x1, double y1, double radius, (byte R, byte G, byte B, byte A) color)
        {
            var right = x1 + 1;
            var bottom = y1 + 1;
            radius = Math.Max(0, Math.Min(radius, Math.Min(right - x0, bottom - y0) / 2));
            for (var y = Math.Max(0, (int)Math.Floor(y0)); y < Math.Min(Height, (int)Math.Ceiling(bottom)); y++)
            {
                for (var x = Math.Max(0, (int)Math.Floor(x0)); x < Math.Min(Width, (int)Math.Ceiling(right)); x++)
                {
                    var px = x + 0.5;
                    var py = y + 0.5;
                    // Distance outside the rounded box: negative inside.
                    var cx = Math.Clamp(px, x0 + radius, right - radius);
                    var cy = Math.Clamp(py, y0 + radius, bottom - radius);
                    var dx = px - cx;
                    var dy = py - cy;
                    double distance;
                    if (dx == 0 && dy == 0)
                    {
                        distance = -Math.Min(Math.Min(px - x0, right - px), Math.Min(py - y0, bottom - py));
                    }
                    else
                    {
                        distance = Math.Sqrt(dx * dx + dy * dy) - radius;
                    }
                    Over(x, y, color, (float)Math.Clamp(0.5 - distance, 0, 1));
                }
            }
        }

        /// <summary>Each pixel's coverage, 0..1, row by row.</summary>
        public float[] AlphaChannel()
        {
            var alpha = new float[Width * Height];
            for (var i = 0; i < alpha.Length; i++)
            {
                alpha[i] = _pixels[i * 4 + 3];
            }
            return alpha;
        }

        public void Save(string path)
        {
            var bytes = new byte[_pixels.Length];
            for (var i = 0; i < _pixels.Length; i++)
            {
                bytes[i] = (byte)Math.Clamp(MathF.Round(_pixels[i] * 255f), 0, 255);
            }
            ManaImageCodec.SavePng(new ManaImage(Width, Height, bytes), path);
        }
    }
}
