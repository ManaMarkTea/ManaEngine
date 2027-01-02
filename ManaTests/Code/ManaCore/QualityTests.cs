using ManaCore.Graphics;
using ManaUI;

namespace ManaTests;

/// <summary>The quality a GPU's name starts at, and how slow or quick frames move it.</summary>
public static class QualityChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Gpu(string name, ManaQualityLevel expected)
        {
            var level = ManaQuality.Detect(name);
            check($"{name} starts at {expected}", level == expected, level.ToString());
        }

        Gpu("amd gcn-5", ManaQualityLevel.Low);
        Gpu("ANGLE (AMD, AMD Radeon(TM) Vega 8 Graphics (0x000015D8) Direct3D11 vs_5_0 ps_5_0, D3D11)", ManaQualityLevel.Low);
        Gpu("AMD Radeon RX Vega 11 Graphics", ManaQualityLevel.Low);
        Gpu("AMD Radeon(TM) Graphics (Vulkan, integrated)", ManaQualityLevel.Low);
        Gpu("AMD Radeon(TM) R5 Graphics", ManaQualityLevel.Low);
        Gpu("AMD Radeon 780M Graphics", ManaQualityLevel.Medium);
        Gpu("AMD Radeon RX 6700M", ManaQualityLevel.High);
        Gpu("AMD Radeon RX 7800 XT (Vulkan, discrete)", ManaQualityLevel.High);
        Gpu("Radeon RX Vega 64", ManaQualityLevel.High);
        Gpu("amd rdna-2", ManaQualityLevel.Medium);
        Gpu("Intel(R) UHD Graphics 620", ManaQualityLevel.Low);
        Gpu("intel gen-9", ManaQualityLevel.Low);
        Gpu("Intel(R) Iris(R) Xe Graphics", ManaQualityLevel.Medium);
        Gpu("Intel(R) Arc(TM) A770 Graphics", ManaQualityLevel.High);
        Gpu("NVIDIA GeForce RTX 5070 Ti (Vulkan, discrete)", ManaQualityLevel.High);
        Gpu("nvidia lovelace", ManaQualityLevel.High);
        Gpu("NVIDIA GeForce MX150", ManaQualityLevel.Medium);
        Gpu("Apple M1 (Metal, integrated)", ManaQualityLevel.High);
        Gpu("apple metal-3", ManaQualityLevel.High);
        Gpu("Google SwiftShader", ManaQualityLevel.Low);
        Gpu("", ManaQualityLevel.High);

        check("a level is read by its name, and nothing else is one",
            ManaQuality.Parse(" low\n") == ManaQualityLevel.Low && ManaQuality.Parse("auto") == null && ManaQuality.Parse("7") == null && ManaQuality.Parse(null) == null, "");

        // Frames that get quicker with every pixel left out.
        var filling = new ManaAutoQuality(ManaQualityLevel.High);
        Play(filling, 60, q => 20.0f + 80.0f * q.Scale * q.Scale);
        check("a GPU short of pixels drops the level first, then resolution until frames keep up",
            filling.Level == ManaQualityLevel.Low && filling.Scale == 0.55f, $"{filling.Level} {filling.Scale}");

        var processor = new ManaAutoQuality(ManaQualityLevel.Low);
        Play(processor, 40, _ => 90.0f);
        check("a slow processor keeps its resolution: fewer pixels did not help", processor.Scale == 0.75f, $"{processor.Scale}");

        var quick = new ManaAutoQuality(ManaQualityLevel.Low);
        Play(quick, 120, _ => 16.0f);
        check("a fast machine taken for a slow one climbs to the top", quick.Level == ManaQualityLevel.High && quick.Scale == 1.0f, $"{quick.Level} {quick.Scale}");

        var steady = new ManaAutoQuality(ManaQualityLevel.Low);
        Play(steady, 120, q => q.Level == ManaQualityLevel.Low ? 16.0f : 32.0f);
        check("a level it cannot hold is given up, and not tried again", steady.Level == ManaQualityLevel.Low, $"{steady.Level}");
        check("nothing changes once it is settled", Play(steady, 120, q => q.Level == ManaQualityLevel.Low ? 16.0f : 32.0f) == 0, "");

        var between = new ManaAutoQuality(ManaQualityLevel.Low);
        float Between(ManaAutoQuality q) => q.Scale > 0.5f ? 50.0f * q.Scale : 16.0f;
        between.Frame(1.0f, counts: true);
        Play(between, 20, q => 60.0f + q.Scale * 40.0f * q.Scale);
        Play(between, 300, Between);
        var later = Play(between, 300, Between);
        check("a resolution it cannot hold is tried less and less often", later <= 4, $"{later} changes in five minutes");

        var chosen = new ManaAutoQuality(ManaQualityLevel.High, levelHeld: true);
        Play(chosen, 60, q => 200.0f * q.Scale);
        check("a level the player chose holds; only its resolution gives", chosen.Level == ManaQualityLevel.High && chosen.Scale == 0.4f, $"{chosen.Level} {chosen.Scale}");

        var full = new ManaAutoQuality(ManaQualityLevel.Low, levelHeld: true, pixelsHeld: true);
        check("resolution asked for in full stays full", Play(full, 60, _ => 90.0f) == 0 && full.Scale == 1.0f, $"{full.Scale}");

        var hidden = new ManaAutoQuality(ManaQualityLevel.High);
        for (var i = 0; i < 1000; i++)
        {
            hidden.Frame(100.0f, counts: false);
        }
        check("a hidden tab or a pause menu changes nothing", hidden.Level == ManaQualityLevel.High && hidden.Scale == 1.0f, "");
    }

    private static int Play(ManaAutoQuality quality, float seconds, Func<ManaAutoQuality, float> cost)
    {
        var changes = 0;
        for (var time = 0.0f; time < seconds * 1000.0f;)
        {
            var frame = cost(quality);
            time += frame;
            if (quality.Frame(frame, counts: true))
            {
                changes++;
            }
        }
        return changes;
    }
}
