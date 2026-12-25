using System.Runtime.InteropServices;
using System.Text.Json;
using ManaPixelFx;
using ManaPixelFx.Core;
using ManaUI;

namespace ManaTests;

/// <summary>
/// The C# port of pixelfx draws what the JavaScript does: every ported effect is played one run at its fps, as
/// pixelfx's sheet renderer plays it, and both buffers of every third frame -- colour and light -- are hashed and
/// compared with the hashes pixelfx itself wrote (Tools/PixelFx/parity.mjs, ManaTests/Data/PixelFx/); a frame whose
/// hash differs must still look the same within a small tolerance (last-bit maths differs between platforms).
/// </summary>
public static class PixelFxParityChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> report)
    {
        void check(string what, bool ok, string detail = "") => report(what, ok, detail);

        // ---- the core, against values pixelfx computes
        check("hash and rand match pixelfx's (rand(1, 2, 3) = 0.6755...)", Math.Abs(PixelMath.Rand(1, 2, 3) - Js.Rand123) < 1e-12, $"{PixelMath.Rand(1, 2, 3):R}");
        var rng = new PixelRng(7);
        check("the seeded generator matches mulberry32 (Rng(7) twice)", Math.Abs(rng.Next() - Js.Rng7First) < 1e-12 && Math.Abs(rng.Next() - Js.Rng7Second) < 1e-12);
        check("colours keep pixelfx's byte order (R low)", PixelColor.Hex("#123456") == 0xff563412u, $"{PixelColor.Hex("#123456"):x8}");
        check("rounding is JavaScript's, halves up", PixelMath.Round(-2.5) == -2 && PixelMath.Round(2.5) == 3);

        // ---- every ported effect: every third frame drawn and compared (state carries between them, so a divergence
        // anywhere shows), the effects side by side
        var effects = PixelEffects.All.Where(effect => !effect.Meta.Id.StartsWith("test/", StringComparison.Ordinal)).ToList();
        var results = new (string What, bool Ok, string Detail)[effects.Count];
        Parallel.For(0, effects.Count, n => results[n] = Compare(effects[n]));
        foreach (var (what, ok, detail) in results)
        {
            check(what, ok, detail);
        }
    }

    private const int Every = 3;

    private static (string What, bool Ok, string Detail) Compare(PixelEffect effect)
    {
        var id = effect.Meta.Id;
        var file = Path.Combine(["ManaTests", "Data", "PixelFx", .. id.Split('/')]) + ".json";
        if (!File.Exists(file))
        {
            return ($"{id}: has pixelfx's frames to compare with (node Tools/PixelFx/parity.mjs {id})", false, file);
        }
        using var json = JsonDocument.Parse(File.ReadAllText(file));
        var expected = json.RootElement.GetProperty("frames").EnumerateArray().Select(frame => frame.GetString() ?? "").ToList();
        var looks = new List<int[]>();
        if (json.RootElement.TryGetProperty("looks", out var looksElement))
        {
            looks = looksElement.EnumerateArray()
                .Select(look => (look.GetString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray())
                .ToList();
        }
        var size = json.RootElement.GetProperty("size");
        var (width, height) = (size[0].GetInt32(), size[1].GetInt32());
        var count = PixelFxRun.FrameCount(effect.Meta, effect.Meta.Fps);
        var actual = new Dictionary<int, (string Hash, int[] Look)>();
        PixelFxRun.Play(effect, null, 0, (i, frame) => actual[i] = ($"{Fnv(frame.Color)} {Fnv(frame.Light)}", Look(frame.Color, frame.Light, width, height)),
            i => i % Every == 0 || i == count - 1);
        var what = $"{id}: draws what pixelfx draws, frame for frame";
        if (expected.Count != count)
        {
            return (what, false, $"{count} frames, pixelfx drew {expected.Count}");
        }
        // Exact first; then, as V8 and .NET round sin, cos and exp differently from platform to platform (pixelfx's own
        // references differ between a PC and a Mac), the frame's look within a small tolerance.
        var close = 0;
        foreach (var (i, (hash, look)) in actual.OrderBy(pair => pair.Key))
        {
            if (expected[i] == hash)
            {
                continue;
            }
            if (i >= looks.Count)
            {
                return (what, false, $"frame {i} differs (colour, light: pixelfx {expected[i]}, ours {hash}); no look to compare within tolerance");
            }
            if (Mismatch(looks[i], look) is { } why)
            {
                return (what, false, $"frame {i} differs beyond tolerance: {why}");
            }
            close++;
        }
        var detail = $"{actual.Count} of {count} frames";
        if (close > 0)
        {
            detail += $", {close} within tolerance";
        }
        return (what, true, detail);
    }

    // A frame's look as Tools/PixelFx/parity.mjs takes it: for the colour and the light buffer, the pixels with anything
    // in them and each channel's total, then where the colour's pixels are, as counts in a 4 x 4 grid.
    private static int[] Look(uint[] color, uint[] light, int width, int height)
    {
        var look = new List<int>();
        foreach (var words in new[] { color, light })
        {
            long count = 0, r = 0, g = 0, b = 0, a = 0;
            foreach (var v in words)
            {
                if (v == 0)
                {
                    continue;
                }
                count++;
                r += v & 255;
                g += (v >> 8) & 255;
                b += (v >> 16) & 255;
                a += v >> 24;
            }
            look.AddRange([(int)count, (int)r, (int)g, (int)b, (int)a]);
        }
        var grid = new int[16];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if ((color[y * width + x] >> 24) != 0)
                {
                    grid[Math.Min(3, y * 4 / height) * 4 + Math.Min(3, x * 4 / width)]++;
                }
            }
        }
        look.AddRange(grid);
        return look.ToArray();
    }

    // Within 1% (or a few pixels' worth) everywhere: a pixel moved by a rounded last bit, not a missing burst, a wrong
    // colour or something in the wrong place. Null when close enough, else what is off.
    private static string? Mismatch(int[] expected, int[] actual)
    {
        string[] names = ["colour pixels", "colour red", "colour green", "colour blue", "colour alpha",
            "light pixels", "light red", "light green", "light blue", "light alpha"];
        for (var i = 0; i < Math.Min(expected.Length, actual.Length); i++)
        {
            var isCount = i == 0 || i == 5 || i >= 10;
            var slack = Math.Max(isCount ? 6 : 6 * 255, 0.01 * Math.Max(Math.Abs(expected[i]), Math.Abs(actual[i])));
            if (Math.Abs(expected[i] - actual[i]) > slack)
            {
                var name = i < names.Length ? names[i] : $"grid cell {i - 10}";
                return $"{name}: pixelfx {expected[i]}, ours {actual[i]}";
            }
        }
        return null;
    }

    // 32-bit FNV-1a over a buffer's bytes, as the reference tool hashes them.
    private static string Fnv(uint[] words)
    {
        var h = 0x811c9dc5u;
        foreach (var b in MemoryMarshal.AsBytes(words.AsSpan()))
        {
            h ^= b;
            h = unchecked(h * 0x01000193u);
        }
        return h.ToString("x8");
    }

    // Values printed by pixelfx's own math.js (node -e), so the core is checked against the original, not itself.
    private static class Js
    {
        public const double Rand123 = 0.6754740150645375;
        public const double Rng7First = 0.011704753153026104;
        public const double Rng7Second = 0.06195825757458806;
    }
}
