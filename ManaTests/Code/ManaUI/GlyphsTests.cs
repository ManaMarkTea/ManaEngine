using ManaUI;

namespace ManaTests;

/// <summary>
/// Coverage for every character the library draws as an icon.
/// <para>
/// This suite exists because a missing glyph is invisible to the code that asks for it: stb maps an unknown
/// codepoint to glyph index 0, .notdef, which in most fonts is a hollow rectangle. It rasterises like any
/// other glyph, so every "fall back to a drawn shape if the font lacks this" path in the library was dead,
/// and the UI drew tofu boxes for its close buttons and tree arrows instead.
/// </para>
/// </summary>
public static class GlyphChecks
{
    /// <summary>
    /// Every non-ASCII character the library still asks a font for, with where it is used. Add a row when
    /// adding one, and this suite will say whether the shipped fonts can actually draw it.
    /// <para>
    /// The list is short on purpose. Arrows and ticks are drawn from primitives by <see cref="UiIcons"/>
    /// instead, because relying on a font for chrome means the chrome changes shape -- or vanishes into a
    /// tofu box -- whenever the theme's typeface does.
    /// </para>
    /// </summary>
    private static readonly (int Codepoint, string Where)[] IconGlyphs =
    {
        (0x00D7, "window and tab close buttons")
    };

    /// <summary>A clock that has only shown 0:00 when the atlas fills up used to show nothing but its zeros from then on.</summary>
    private static void FullAtlas(ManaFontManager shared, Action<string, bool, string> check)
    {
        using var fonts = new ManaFontManager(new ManaGlyphAtlas(128, 128));
        foreach (var directory in shared.SearchDirectories)
        {
            fonts.AddSearchDirectory(directory);
        }
        var clock = fonts.Get("Roboto", 30);
        clock.GetGlyph('0');
        for (var letter = 'A'; letter <= 'Z'; letter++)
        {
            fonts.Get("Roboto", 40).GetGlyph(letter);
        }
        check("a full atlas has no room for the other digits", fonts.Atlas.IsFull && !clock.GetGlyph('5').HasPixels && clock.GetGlyph('0').HasPixels, "");
        var before = fonts.Atlas.Generation;
        var root = new UiRoot(fonts);
        root.UpdateLayout(new Vector2(800, 600));
        check("the next frame makes room, and they are drawn", !fonts.Atlas.IsFull && fonts.Atlas.Width == 256 && fonts.Atlas.Generation > before
            && "0123456789".All(digit => clock.GetGlyph(digit).HasPixels), $"{fonts.Atlas.Width}x{fonts.Atlas.Height}");
        check("an atlas with room is left alone", !fonts.Atlas.MakeRoom(), "");
        var largest = new ManaGlyphAtlas(ManaGlyphAtlas.MaxSize, ManaGlyphAtlas.MaxSize);
        while (largest.TryPack(1000, 1000, out _, out _))
        {
        }
        check("the largest is emptied instead, though not every frame", largest.MakeRoom() && largest.Width == ManaGlyphAtlas.MaxSize
            && largest.TryPack(1000, 1000, out _, out _), "");
    }

    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        FullAtlas(fonts, Check);

        var theme = UiTheme.Dark();
        var font = fonts.Get(theme.FontFamily, theme.FontSize);

        // ---------------------------------------------------------------- the detection itself
        Check("ASCII is present", font.HasGlyph('A') && font.HasGlyph('z') && font.HasGlyph('0'),
            "letters and digits");

        // A codepoint no font has. If this ever reports present, the detection is broken and every check
        // below is meaningless.
        Check("an unmapped codepoint is reported missing", !font.HasGlyph(0x10FFFD),
            "private use area");

        var tofu = font.GetGlyph(0x10FFFD);
        Check("a missing glyph is flagged", tofu.IsMissing, "IsMissing set");
        Check("and is not drawable even though it has pixels",
            !tofu.IsDrawable, $"HasPixels {tofu.HasPixels}, IsMissing {tofu.IsMissing}");

        var real = font.GetGlyph('A');
        Check("a real glyph is drawable", real.IsDrawable && !real.IsMissing, "A");

        // Whitespace has pixels nowhere but is not missing, so the two flags must not be conflated.
        var space = font.GetGlyph(' ');
        Check("a space is empty but not missing", !space.HasPixels && !space.IsMissing,
            $"advance {space.Advance:F2}");

        // ---------------------------------------------------------------- icon coverage
        // The point of the suite. Every icon the library draws has to exist in the font it asks, or the
        // control silently renders a box where its arrow should be.
        foreach (var (codepoint, where) in IconGlyphs)
        {
            Check(
                $"U+{codepoint:X4} available for {where}",
                font.HasGlyph(codepoint),
                $"'{char.ConvertFromUtf32(codepoint)}' in {theme.FontFamily}");
        }

        // The medium and mono families are used for headings, tabs and the debug readout, so anything drawn
        // in them needs the same coverage.
        foreach (var family in new[] { theme.FontFamilyMedium, theme.FontFamilyMono })
        {
            var other = fonts.Get(family, theme.FontSize);
            Check($"{family} covers ASCII", other.HasGlyph('A') && other.HasGlyph('9'), family);
        }

        // ---------------------------------------------------------------- fallback chain
        // Roboto covers Latin and nothing else, so symbols come from a fallback font at the same size and
        // into the same atlas. Whether any given machine has one is not guaranteed, so these report what
        // was found rather than demanding a particular font.
        Check("the font has a fallback chain", font.Fallbacks.Count > 0,
            string.Join(", ", font.Fallbacks.Select(f => f.Name)));

        foreach (var (codepoint, description) in new[]
                 {
                     (0x25B6, "submenu arrow"),
                     (0x25BC, "combo box arrow"),
                     (0x2713, "check mark")
                 })
        {
            var source = font.FindFontFor(codepoint);
            Check($"U+{codepoint:X4} resolves for the {description}",
                source != null,
                source == null ? "no font on this machine has it" : $"from {source.Name}");

            if (source != null)
            {
                // The borrowed glyph has to be a real one, not the fallback's own .notdef.
                var borrowed = font.GetGlyph(codepoint);
                Check($"U+{codepoint:X4} comes back drawable", borrowed.IsDrawable && !borrowed.IsMissing,
                    $"{borrowed.Size.X:F1}x{borrowed.Size.Y:F1}px");
            }
        }

        // A fallback must not change the primary font's own metrics.
        Check("the primary font still measures its own text",
            font.MeasureWidth("Hello") > 10.0f, $"{font.MeasureWidth("Hello"):F1}px");

        // ---------------------------------------------------------------- drawn icons
        // The arrows and ticks the font cannot supply. These are the characters that used to render as
        // boxes, so the checks are that the drawn versions put ink on screen where the glyphs did not.
        var root = new UiRoot(fonts);
        var drawList = root.DrawList;

        foreach (var direction in Enum.GetValues<UiIconDirection>())
        {
            drawList.Reset();
            UiIcons.Triangle(drawList, new UiRect(0.0f, 0.0f, 10.0f, 10.0f), direction, UiColor.White);
            drawList.Finish();

            Check($"a {direction} triangle draws", drawList.InstanceCount > 3,
                $"{drawList.InstanceCount} instances");
        }

        drawList.Reset();
        UiIcons.Triangle(drawList, new UiRect(0.0f, 0.0f, 0.0f, 0.0f), UiIconDirection.Up, UiColor.White);
        drawList.Finish();
        Check("an empty box draws nothing", drawList.InstanceCount == 0, $"{drawList.InstanceCount}");

        // Two strokes each, one instance per stroke. This was about forty instances when a diagonal had to
        // be faked with a run of dots -- per checkbox, per frame.
        drawList.Reset();
        UiIcons.Check(drawList, new UiRect(0.0f, 0.0f, 12.0f, 12.0f), UiColor.White);
        drawList.Finish();
        Check("a check mark is two strokes", drawList.InstanceCount == 2, $"{drawList.InstanceCount} instances");

        Check("drawn at an angle",
            drawList.Instances.ToArray().All(i => i.Rotation != 0.0f),
            "both rotated");

        // A rotated box covers more than its rect, so the bounds are what has to stay inside the icon --
        // checking the rect would pass while the stroke poked out of whatever the icon sits in.
        Check("and inside its box",
            drawList.Instances.ToArray().All(i =>
            {
                var bounds = ManaUiDrawList.RotatedBounds(
                    UiRect.FromEdges(i.Rect.X, i.Rect.Y, i.Rect.Z, i.Rect.W), i.Rotation);

                return bounds.X >= -1.5f && bounds.Y >= -1.5f && bounds.Right <= 13.5f && bounds.Bottom <= 13.5f;
            }),
            "within bounds");

        drawList.Reset();
        UiIcons.Cross(drawList, new UiRect(0.0f, 0.0f, 10.0f, 10.0f), UiColor.White);
        drawList.Finish();
        Check("a cross is two strokes", drawList.InstanceCount == 2, $"{drawList.InstanceCount} instances");

        // A triangle is stacked rows, so it must stay inside the box it was given -- a row that overhung
        // would poke out of whatever the icon sits in.
        drawList.Reset();
        var bounds = new UiRect(4.0f, 6.0f, 10.0f, 8.0f);
        UiIcons.Triangle(drawList, bounds, UiIconDirection.Right, UiColor.White);
        drawList.Finish();

        var inside = true;
        foreach (var instance in drawList.Instances)
        {
            // Rect is (minX, minY, maxX, maxY), not position and size. Half a pixel of slack on the far
            // edges, because consecutive rows overlap slightly so no seam shows between them.
            inside &= instance.Rect.X >= bounds.X - 0.01f
                && instance.Rect.Y >= bounds.Y - 0.01f
                && instance.Rect.Z <= bounds.Right + 0.6f
                && instance.Rect.W <= bounds.Bottom + 0.6f;
        }

        Check("a triangle stays inside its box", inside, bounds.ToString());
    }
}
