using System.Numerics;
using ManaGraphics.Code.Graphics;
using ManaUI;

namespace ManaTests;

/// <summary>The night sky's lookup table: every star and line a pixel could show is listed for its patch of sky, and few others are.</summary>
public static class ConstellationCellsChecks
{
    // How near the shader (star_catalogue.wgsl) draws a star and a line, radians.
    private const double StarEdge = 0.01415;
    private const double LineEdge = 0.0011;

    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        var words = ManaConstellationCells.Build();
        var stars = Enumerable.Range(0, ManaConstellationTable.Stars.Length / 4).Select(ManaConstellationCells.Star).ToArray();
        var segments = Enumerable.Range(0, ManaConstellationTable.Segments.Length / 4)
            .Select(i => (A: stars[ManaConstellationTable.Segments[i * 4]], B: stars[ManaConstellationTable.Segments[i * 4 + 1]])).ToArray();
        var random = new Random(7);
        var lostStars = 0;
        var lostLines = 0;
        var seenStars = 0;
        var seenLines = 0;
        for (var i = 0; i < 60000; i++)
        {
            // All over the sky, and thickly round the stars and along the lines, where a miss would show.
            var toward = new Vector3(Next(), Next(), Next());
            if (i % 3 == 1)
            {
                toward = stars[random.Next(stars.Length)] + toward * 0.014f;
            }
            else if (i % 3 == 2)
            {
                var (a, b) = segments[random.Next(segments.Length)];
                toward = Vector3.Normalize(Vector3.Lerp(a, b, random.NextSingle())) + toward * 0.001f;
            }
            toward = Vector3.Normalize(toward);
            var cell = ManaConstellationCells.CellOf(toward) * 8;
            for (var star = 0; star < stars.Length; star++)
            {
                if (Vector3.Distance(toward, stars[star]) < StarEdge)
                {
                    seenStars++;
                    lostStars += (words[cell + star / 32] >> (star % 32) & 1) == 0 ? 1 : 0;
                }
            }
            for (var line = 0; line < segments.Length; line++)
            {
                var (a, b) = segments[line];
                var normal = Vector3.Normalize(Vector3.Cross(a, b));
                if (Vector3.Dot(Vector3.Cross(a, toward), normal) > 0.0f && Vector3.Dot(Vector3.Cross(toward, b), normal) > 0.0f
                    && Math.Abs(Vector3.Dot(toward, normal)) < LineEdge)
                {
                    seenLines++;
                    lostLines += (words[cell + 4 + line / 32] >> (line % 32) & 1) == 0 ? 1 : 0;
                }
            }
        }
        check("the sky's patches list every star near enough to show", lostStars == 0 && seenStars > 10000, $"{lostStars} of {seenStars} missing");
        check("the sky's patches list every constellation line that shows", lostLines == 0 && seenLines > 10000, $"{lostLines} of {seenLines} missing");
        var most = Enumerable.Range(0, words.Length / 8).Max(cell => Enumerable.Range(0, 8).Sum(word => BitOperations.PopCount(words[cell * 8 + word])));
        var average = words.Sum(BitOperations.PopCount) / (words.Length / 8.0);
        check("a patch lists few of them", average < 5.0 && most < 40, $"{average:0.0} on average, {most} at most");

        float Next() => random.NextSingle() * 2.0f - 1.0f;
    }
}
