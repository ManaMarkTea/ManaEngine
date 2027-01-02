using System.Numerics;
using Mana;
using Mana.Code;
using Mana.Code.Nodes;
using ManaCore.Graphics;
using ManaCore.Imaging;
using ManaGeoTools.Code.Planet;
using ManaUI;

namespace ManaTests;

/// <summary>The pictures of facts a painted planet wears, and the settings its shader is given.</summary>
public static class PlanetPaintChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string name, bool passed, string detail = "") => check(name, passed, detail);

        var worst = 0.0f;
        foreach (var metres in new[] { -10_900.0f, -3500.0f, -200.0f, -5.0f, 0.0f, 5.0f, 150.0f, 700.0f, 2600.0f, 8800.0f })
        {
            worst = MathF.Max(worst, MathF.Abs(PlanetFacts.UnpackHeight(PlanetFacts.PackHeight(metres)) - metres));
        }
        Check("a height packs and unpacks", worst < 2.0f, $"{worst}");

        // Ten metres higher each pixel east, so the ground faces west; all land but the last column.
        const int size = 8;
        var heights = new float[size * size];
        var land = new float[size * size];
        for (var i = 0; i < heights.Length; i++)
        {
            heights[i] = 100.0f + i % size * 10.0f;
            land[i] = i % size == size - 1 ? 0.0f : 1.0f;
        }
        var picture = PlanetFacts.Pack(heights, land, size, size, -0.004f, 0.004f, 0.001f, 9.0f);
        var middle = (3 * size + 3) * 4;
        var height = PlanetFacts.UnpackHeight(Linear(picture.Pixels[middle]));
        Check("the shader reads the height back", MathF.Abs(height - 130.0f) < 15.0f, $"{height}");
        var across = Linear(picture.Pixels[middle + 1]) * 2.0f - 1.0f;
        var down = Linear(picture.Pixels[middle + 2]) * 2.0f - 1.0f;
        Check("ground rising to the east slopes that way only", across is > 0.58f and < 0.69f && MathF.Abs(down) < 0.02f, $"{across} {down}");
        Check("land and sea are told apart", picture.Pixels[middle + 3] == 255 && picture.Pixels[(3 * size + 7) * 4 + 3] == 0);

        var fromHeight = PlanetFacts.Pack([-10.0f, 10.0f], null, 2, 1, -0.5f, 0.5f, 1.0f, 9.0f);
        Check("without coastlines the sea's level decides", fromHeight.Pixels[3] == 0 && fromHeight.Pixels[7] == 255);

        Check("only its own pictures are painted", PlanetFacts.IsFacts("a/Facts-8192-v1" + PlanetFacts.Extension) && !PlanetFacts.IsFacts("a/b.jpg") && !PlanetFacts.IsFacts(null));

        var schema = ManaWebGpuCustomUniformSchemaCache.GetSchema(ManaWebGpuCustomUniformSchemaCache.PaintedEarthShader);
        var names = schema.Fields.Select(field => field.Name).ToHashSet();
        string[] wanted = ["lowland", "hills", "highland", "mountains", "peaks", "ice", "shallows", "shelf", "deep", "abyss", "relief", "light", "centre", "north"];
        Check("the shader takes every setting the script gives", wanted.All(names.Contains), string.Join(",", names));
        Check("a painted planet is drawn as solid ground is", ManaWebGpuCustomUniformSchemaCache.IsPbr(ManaWebGpuCustomUniformSchemaCache.PaintedEarthShader));
    }

    private static float Linear(byte stored)
    {
        var value = stored / 255.0f;
        return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    }
}
