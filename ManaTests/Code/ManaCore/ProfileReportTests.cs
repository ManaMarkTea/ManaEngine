using ManaCore.Diagnostics;
using ManaUI;

namespace ManaTests;

/// <summary>A profile's sums: what it calls the hold-up, how overlapping passes count, and what it says changed.</summary>
public static class ProfileReportChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);

        // Overlapping passes are counted once, and a gap between two is not work.
        var own = ManaProfileCapture.OwnTimes([("a", 0.0, 4.0), ("b", 2.0, 6.0), ("c", 8.0, 9.0)]);
        Check("overlapping passes count once and gaps not at all", Math.Abs(own.Sum(pass => pass.Ms) - 7.0) < 0.001, $"{own.Sum(pass => pass.Ms):0.0} ms");
        // A blur that started with the scene and waited for it is charged for the blur alone.
        var blur = ManaProfileCapture.OwnTimes([("Bloom", 0.5, 10.5), ("Scene", 0.0, 10.0)]).Single(pass => pass.Name == "Bloom").Ms;
        Check("a pass that waited is not charged for the wait", Math.Abs(blur - 0.5) < 0.001, $"{blur:0.0} ms");
        Check("a hundred trees are one line", ManaProfileCapture.GroupName("Tree 12,-40") == "Tree #,#", ManaProfileCapture.GroupName("Tree 12,-40"));

        var gpu = Capture(cpu: 4.0, wait: 6.0, gpuMs: 10.0);
        Check("a long GPU frame is the GPU's fault, the wait for it not the CPU's",
            gpu.Verdict.StartsWith("The GPU", StringComparison.Ordinal) && Math.Abs(gpu.CpuMs.Median - 4.0) < 0.001, $"{gpu.Verdict} cpu {gpu.CpuMs.Median:0.0}");
        var cpu = Capture(cpu: 9.0, wait: 0.5, gpuMs: 3.0);
        Check("a long CPU frame is the CPU's", cpu.Verdict.StartsWith("The CPU holds", StringComparison.Ordinal), cpu.Verdict);
        var early = Capture(cpu: 2.0, wait: 7.0, gpuMs: 3.0);
        Check("with both done early it waits for the screen", early.Verdict.Contains("waits for the screen"), early.Verdict);

        ManaFrameProfiler.Reset();
        ManaProfileCapture.Begin();
        ManaFrameProfiler.Record("Frame: Render", 0.1);
        ManaFrameProfiler.EndFrame(0.3);
        var hidden = ManaProfileCapture.End("hidden", []);
        Check("a covered window is called out, not reported as fast", hidden.Verdict.Contains("mean nothing"), hidden.Verdict);

        var scene = gpu.Passes.Single(pass => pass.Name == "Scene");
        Check("draws and triangles are per frame, copies counted", scene is { Draws: 2, Triangles: 1100 }, $"{scene.Draws} draws, {scene.Triangles} triangles");

        // The page round-trips through the numbers: the later run shows the earlier one's beside its own.
        var page = cpu.ToMarkdown(gpu.ToJson());
        Check("a later run shows what a pass took before", page.Contains("| Scene | 3.00 | 10.00 |"), page.Split('\n').FirstOrDefault(line => line.Contains("| Scene")) ?? "no line");
        Check("numbers that do not parse are ignored", cpu.ToMarkdown("not json").Contains("| Scene | 3.00 |  |"));
        Check("nothing is recorded once it ends", !ManaProfileCapture.Recording);
        ManaFrameProfiler.Reset();
    }

    // Ten 10 ms frames: so long on the CPU, so long waiting, so long on the GPU.
    private static ManaProfileReport Capture(double cpu, double wait, double gpuMs)
    {
        ManaFrameProfiler.Reset();
        ManaProfileCapture.Begin();
        for (var i = 0; i < 10; i++)
        {
            ManaProfileCapture.EnterPass("Scene");
            ManaProfileCapture.Draw(100, 1);
            ManaProfileCapture.Draw(100, 10);
            ManaFrameProfiler.Record("Frame: Render", 1.0);
            ManaFrameProfiler.Record(ManaProfileCapture.DrawScope, cpu - 1.0 + wait);
            ManaFrameProfiler.Record(ManaProfileCapture.PresentScope, wait);
            ManaProfileCapture.AddGpuFrame([("Scene", 0.0, gpuMs)]);
            ManaFrameProfiler.EndFrame(10.0);
        }
        return ManaProfileCapture.End("test", []);
    }
}
