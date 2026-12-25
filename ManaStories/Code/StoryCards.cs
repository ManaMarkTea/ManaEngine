using System.Globalization;
using System.Text.Json.Nodes;
using static ManaStories.StoryJson;

namespace ManaStories
{
    /// <summary>
    /// Cards a story lays over the picture after it is filmed -- a phone notification sliding down, a text-message
    /// bubble popping in, a bold sticker -- drawn sharp (the retro filter never touches them) and moved by ffmpeg's overlay.
    /// </summary>
    public static class StoryCards
    {
        public static readonly string[] Styles = ["banner", "bubble", "label"];
        private const double Slide = 0.28;

        private static (byte, byte, byte, byte) Hex(JsonNode? value, string fallback, byte alpha = 255)
        {
            var text = (Str(value) ?? fallback).TrimStart('#');
            if (text.Length < 6)
            {
                text = fallback.TrimStart('#');
            }
            return (byte.Parse(text[..2], NumberStyles.HexNumber), byte.Parse(text[2..4], NumberStyles.HexNumber),
                byte.Parse(text[4..6], NumberStyles.HexNumber), alpha);
        }

        private static List<string> Wrapped(string text, StoryFont face, double width)
        {
            var lines = new List<string>();
            foreach (var paragraph in text.Split('\n'))
            {
                var line = "";
                foreach (var word in paragraph.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    var trial = (line + " " + word).Trim();
                    if (line.Length > 0 && face.Length(trial) > width)
                    {
                        lines.Add(line);
                        line = word;
                    }
                    else
                    {
                        line = trial;
                    }
                }
                lines.Add(line);
            }
            return lines;
        }

        private static string Text(JsonNode? node, string fallback = "")
        {
            if (node == null)
            {
                return fallback;
            }
            return Str(node) ?? node.ToJsonString();
        }

        /// <summary>Draws one card to a transparent PNG sized for a picture <paramref name="width"/> wide; returns its size.</summary>
        public static (int Width, int Height) Render(JsonObject card, int width, string path, StoryWorkspace workspace)
        {
            var style = Str(card.Get("style")) ?? "banner";
            var unit = width / 100.0;
            var fonts = new List<StoryFont>();
            StoryFont Font(string weight, double size)
            {
                var font = new StoryFont(workspace.InEngine($"Assets/Fonts/Roboto/Roboto-{weight}.ttf"), size);
                fonts.Add(font);
                return font;
            }
            int R(double value) => RoundInt(value);
            try
            {
                StoryCanvas canvas;
                if (style == "banner")
                {
                    var w = R(92 * unit);
                    int pad = R(4 * unit), icon = R(11.5 * unit);
                    var appFont = Font("Medium", R(3.7 * unit));
                    var titleFont = Font("Bold", R(4.8 * unit));
                    var bodyFont = Font("Regular", R(4.5 * unit));
                    var textLeft = pad * 2 + icon;
                    var body = Wrapped(Text(card.Get("text")), bodyFont, w - textLeft - pad);
                    var line = R(6 * unit);
                    var h = pad * 2 + R(5.2 * unit) + line * (1 + body.Count);
                    canvas = new StoryCanvas(w, h);
                    canvas.RoundedRectangle(0, 0, w - 1, h - 1, R(5.5 * unit), (246, 246, 248, 240));
                    canvas.RoundedRectangle(pad, pad, pad + icon, pad + icon, R(2.8 * unit), Hex(card.Get("color"), "#3a7bd5"));
                    var letterSource = Str(card.Get("icon"));
                    if (string.IsNullOrEmpty(letterSource))
                    {
                        letterSource = Str(card.Get("app"));
                    }
                    if (string.IsNullOrEmpty(letterSource))
                    {
                        letterSource = "!";
                    }
                    var letter = letterSource[..1].ToUpperInvariant();
                    Font("Bold", R(6.6 * unit)).Draw(canvas, letter, pad + icon / 2.0, pad + icon / 2.0, (255, 255, 255, 255), "mm");
                    appFont.Draw(canvas, Text(card.Get("app"), "Messages").ToUpperInvariant(), textLeft, pad, (120, 120, 128, 255));
                    appFont.Draw(canvas, Text(card.Get("when"), "now"), w - pad, pad, (150, 150, 158, 255), "ra");
                    var y = pad + R(5.2 * unit);
                    titleFont.Draw(canvas, Text(card.Get("title")), textLeft, y, (20, 20, 24, 255));
                    for (var number = 0; number < body.Count; number++)
                    {
                        bodyFont.Draw(canvas, body[number], textLeft, y + line * (number + 1), (50, 50, 58, 255));
                    }
                }
                else if (style == "bubble")
                {
                    var mine = (Str(card.Get("side")) ?? "right") == "right";
                    var face = Font("Regular", R(5.6 * unit));
                    var lines = Wrapped(Text(card.Get("text")), face, 70 * unit);
                    int pad = R(4 * unit), line = R(7.2 * unit);
                    var textWidth = lines.Max(face.Length);
                    string? sender = null;
                    if (!mine)
                    {
                        sender = Str(card.Get("from"));
                    }
                    var top = 0;
                    if (!string.IsNullOrEmpty(sender))
                    {
                        top = R(5.4 * unit);
                    }
                    var w = R(textWidth + pad * 2);
                    var h = top + pad * 2 + line * lines.Count - R(1.5 * unit);
                    canvas = new StoryCanvas(w, h);
                    var fill = Hex(card.Get("color"), "#e5e5ea");
                    (byte, byte, byte, byte) ink = (20, 20, 24, 255);
                    if (mine)
                    {
                        fill = Hex(card.Get("color"), "#1f8bff");
                        ink = (255, 255, 255, 255);
                    }
                    if (!string.IsNullOrEmpty(sender))
                    {
                        Font("Medium", R(3.8 * unit)).Draw(canvas, sender, pad, 0, (235, 235, 240, 255));
                    }
                    canvas.RoundedRectangle(0, top, w - 1, h - 1, R(6 * unit), fill);
                    for (var number = 0; number < lines.Count; number++)
                    {
                        face.Draw(canvas, lines[number], pad, top + pad + line * number - R(0.6 * unit), ink);
                    }
                }
                else
                {
                    var size = Num(card.Get("size"), 7);
                    var face = Font("Black", R(size * unit));
                    var lines = Wrapped(Text(card.Get("text")), face, 86 * unit);
                    var line = R(size * 1.2 * unit);
                    var pad = R(2.4 * unit);
                    var w = R(lines.Max(face.Length) + pad * 2);
                    var h = line * lines.Count + pad * 2;
                    canvas = new StoryCanvas(w, h);
                    canvas.RoundedRectangle(0, 0, w - 1, h - 1, R(2.5 * unit), Hex(card.Get("color"), "#ffd60a"));
                    var ink = Hex(card.Get("ink"), "#111111");
                    for (var number = 0; number < lines.Count; number++)
                    {
                        face.Draw(canvas, lines[number], w / 2.0, pad + line * number, ink, "ma");
                    }
                }
                canvas.Save(path);
                return (canvas.Width, canvas.Height);
            }
            finally
            {
                foreach (var font in fonts)
                {
                    font.Dispose();
                }
            }
        }

        /// <summary>The filter graph pieces for one card input (a looped PNG as input [index]) over [label] into [out].</summary>
        public static string[] Overlay(JsonObject card, int index, string label, string output, double seconds, int width, int height)
        {
            var at = Num(card.Get("at"));
            var end = Math.Min(seconds, at + Num(card.Get("seconds"), 2.5));
            var style = Str(card.Get("style")) ?? "banner";
            var fade = $"[{index}:v]format=rgba,fade=t=in:st={F(at, 3)}:d=0.15:alpha=1,fade=t=out:st={F(Math.Max(at, end - 0.2), 3)}:d=0.2:alpha=1[c{index}]";
            var defaultShare = style switch
            {
                "banner" => 0.05,
                "bubble" => 0.3,
                _ => 0.16,
            };
            var share = Num(card.Get("y"), defaultShare);
            var y = F(share * height, 0);
            if (style == "banner")
            {
                // Slides down from above the frame, and back up as it goes.
                var drop = $"min(1\\,max(0\\,(t-{F(at, 3)})/{F(Slide)}))*min(1\\,max(0\\,({F(end, 3)}-t)/{F(Slide)}))";
                y = $"{F(share * height, 0)}-(1-{drop})*({F(share * height, 0)}+h)";
            }
            var x = "(W-w)/2";
            if (style == "bubble")
            {
                if ((Str(card.Get("side")) ?? "right") == "right")
                {
                    x = $"W-w-{F(0.05 * width, 0)}";
                }
                else
                {
                    x = F(0.05 * width, 0);
                }
            }
            var place = $"[{label}][c{index}]overlay=x='{x}':y='{y}':enable='between(t\\,{F(at, 3)}\\,{F(end, 3)})'[{output}]";
            return [fade, place];
        }
    }
}
