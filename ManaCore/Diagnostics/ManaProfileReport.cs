using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ManaCore.Diagnostics
{
    /// <summary>
    /// What a run of frames cost and where it went, as a page to read (<see cref="ToMarkdown"/>) and as numbers to compare
    /// another run with (<see cref="ToJson"/>). Recorded by <see cref="ManaProfileCapture"/>.
    /// </summary>
    public sealed class ManaProfileReport
    {
        // ---- Tuning ----
        private const int RowsShown = 20;
        /// <summary>Scopes quicker than this on average are left out of the page.</summary>
        private const double LeastMs = 0.03;
        /// <summary>One side has to take this much longer than the other to be called what holds the frame up.</summary>
        private const double ClearlyLonger = 1.15;
        /// <summary>With fewer of the frames drawn than this the run is no measure of the game.</summary>
        private const double MostDrawn = 0.95;
        /// <summary>With both sides done in this share of the frame, the frame is waiting for the screen.</summary>
        private const double Waiting = 0.8;

        /// <summary>Milliseconds: the middle frame, the slowest one in twenty, the slowest one in a hundred, and the worst.</summary>
        public readonly record struct Spread(double Median, double P95, double P99, double Worst)
        {
            public static Spread Of(IEnumerable<double> values)
            {
                var sorted = values.Order().ToArray();
                if (sorted.Length == 0)
                {
                    return default;
                }
                double At(double share) => sorted[Math.Min(sorted.Length - 1, (int)(share * sorted.Length))];
                return new Spread(At(0.5), At(0.95), At(0.99), sorted[^1]);
            }
        }

        public readonly record struct PassCost(string Name, double Ms, double PeakMs, long Draws, long Triangles);

        public readonly record struct ScopeCost(string Name, double Ms, double PeakMs, double Calls, double Kb);

        public readonly record struct MeshCost(string Name, int Count, long Triangles);

        public readonly record struct SlowFrame(int Frame, double Ms, double CollectorMs, string Scopes);

        public string Title { get; init; } = "";
        /// <summary>The machine, the build and the picture's size: what the numbers hold for.</summary>
        public string Setting { get; init; } = "";
        public int Frames { get; init; }
        public Spread FrameMs { get; init; }
        /// <summary>The main thread's own work: update and render without waiting for the screen or the GPU.</summary>
        public Spread CpuMs { get; init; }
        /// <summary>Zero where the GPU cannot be timed (the browser, some drivers).</summary>
        public Spread GpuMs { get; init; }
        public double AllocatedMb { get; init; }
        public int Collections { get; init; }
        public double CollectorMs { get; init; }
        public IReadOnlyList<PassCost> Passes { get; init; } = [];
        public IReadOnlyList<ScopeCost> Scopes { get; init; } = [];
        public IReadOnlyList<MeshCost> Meshes { get; init; } = [];
        public IReadOnlyList<SlowFrame> SlowFrames { get; init; } = [];

        /// <summary>Frames that got a picture; a covered or hidden window gets none, and its numbers mean nothing.</summary>
        public int DrawnFrames { get; init; }

        /// <summary>What holds the frame up, in a sentence.</summary>
        public string Verdict
        {
            get
            {
                if (DrawnFrames < Frames * MostDrawn)
                {
                    return $"Only {DrawnFrames} of {Frames} frames were drawn: the window was covered or hidden, so these numbers mean nothing. Run it again in view.";
                }
                if (GpuMs.Median <= 0.0)
                {
                    return "The GPU could not be timed here, so only the CPU's side is known.";
                }
                var longest = Math.Max(CpuMs.Median, GpuMs.Median);
                if (longest < FrameMs.Median * Waiting)
                {
                    if (CpuMs.Median + GpuMs.Median > FrameMs.Median)
                    {
                        return "The CPU and the GPU take turns rather than overlap: time off either shortens the frame.";
                    }
                    return "Both the CPU and the GPU finish early: the frame waits for the screen.";
                }
                if (GpuMs.Median > CpuMs.Median * ClearlyLonger)
                {
                    return "The GPU holds the frame up: look at the passes.";
                }
                if (CpuMs.Median > GpuMs.Median * ClearlyLonger)
                {
                    return "The CPU holds the frame up: look at the scopes.";
                }
                return "The CPU and the GPU take about as long as each other: both have to come down.";
            }
        }

        /// <summary>The page. <paramref name="before"/>, an earlier run's <see cref="ToJson"/>, adds what changed since.</summary>
        public string ToMarkdown(string? before = null)
        {
            var old = Read(before);
            var page = new StringBuilder();
            page.AppendLine(Invariant($"# {Title}"));
            page.AppendLine();
            page.AppendLine(Invariant($"{Setting}{Frames} frames."));
            page.AppendLine();
            page.AppendLine(Invariant($"**{Verdict}**"));
            page.AppendLine();
            page.AppendLine("| ms | median | 1 in 20 | 1 in 100 | worst | before |");
            page.AppendLine("|---|--:|--:|--:|--:|--:|");
            Row("Frame", FrameMs, "frame");
            Row("CPU work", CpuMs, "cpu");
            Row("GPU work", GpuMs, "gpu");
            page.AppendLine();
            if (FrameMs.Median > 0.0)
            {
                page.AppendLine(Invariant($"{1000.0 / FrameMs.Median:0} fps at the median. {AllocatedMb:0.00} MB allocated a frame; {Collections} collections paused it for {CollectorMs:0.0} ms in all."));
                page.AppendLine();
            }

            page.AppendLine("## GPU passes");
            page.AppendLine();
            page.AppendLine("Passes overlap: each is charged from when the ones before it were done, so they add up to the GPU's work.");
            page.AppendLine();
            page.AppendLine("| pass | ms | before | peak | draws | triangles |");
            page.AppendLine("|---|--:|--:|--:|--:|--:|");
            foreach (var pass in Passes)
            {
                page.AppendLine(Invariant($"| {pass.Name} | {pass.Ms:0.00} | {Before("passes", pass.Name)} | {pass.PeakMs:0.00} | {pass.Draws} | {pass.Triangles:N0} |"));
            }
            page.AppendLine();

            page.AppendLine("## CPU scopes");
            page.AppendLine();
            page.AppendLine("Scopes nest, so one inside another counts in both.");
            page.AppendLine();
            page.AppendLine("| scope | ms | before | peak | calls | KB |");
            page.AppendLine("|---|--:|--:|--:|--:|--:|");
            foreach (var scope in Scopes.Where(scope => scope.Ms >= LeastMs).Take(RowsShown))
            {
                page.AppendLine(Invariant($"| {scope.Name} | {scope.Ms:0.00} | {Before("scopes", scope.Name)} | {scope.PeakMs:0.00} | {scope.Calls:0.#} | {scope.Kb:0} |"));
            }
            page.AppendLine();

            page.AppendLine("## Heaviest objects");
            page.AppendLine();
            page.AppendLine("What the scene hands the renderer, by name with the numbers taken out.");
            page.AppendLine();
            page.AppendLine("| objects | meshes | triangles |");
            page.AppendLine("|---|--:|--:|");
            foreach (var mesh in Meshes.Take(RowsShown))
            {
                page.AppendLine(Invariant($"| {mesh.Name} | {mesh.Count} | {mesh.Triangles:N0} |"));
            }
            page.AppendLine(Invariant($"| all | {Meshes.Sum(mesh => mesh.Count)} | {Meshes.Sum(mesh => mesh.Triangles):N0} |"));
            page.AppendLine();

            page.AppendLine("## Slowest frames");
            page.AppendLine();
            page.AppendLine("| frame | ms | collector | took longest |");
            page.AppendLine("|--:|--:|--:|---|");
            foreach (var slow in SlowFrames)
            {
                page.AppendLine(Invariant($"| {slow.Frame} | {slow.Ms:0.0} | {slow.CollectorMs:0.0} | {slow.Scopes} |"));
            }
            return page.ToString();

            void Row(string name, Spread spread, string key)
            {
                page.AppendLine(Invariant($"| {name} | {spread.Median:0.00} | {spread.P95:0.00} | {spread.P99:0.00} | {spread.Worst:0.00} | {Before("totals", key)} |"));
            }

            string Before(string group, string name)
            {
                if (old?[group]?[name] is not JsonValue value || !value.TryGetValue<double>(out var ms))
                {
                    return "";
                }
                return ms.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }

        /// <summary>The numbers another run is compared with.</summary>
        public string ToJson()
        {
            var json = new JsonObject
            {
                ["title"] = Title,
                ["frames"] = Frames,
                ["drawn"] = DrawnFrames,
                ["totals"] = new JsonObject { ["frame"] = FrameMs.Median, ["cpu"] = CpuMs.Median, ["gpu"] = GpuMs.Median, ["frame95"] = FrameMs.P95 }
            };
            var passes = new JsonObject();
            foreach (var pass in Passes)
            {
                passes[pass.Name] = pass.Ms;
            }
            json["passes"] = passes;
            var scopes = new JsonObject();
            foreach (var scope in Scopes)
            {
                scopes[scope.Name] = scope.Ms;
            }
            json["scopes"] = scopes;
            return json.ToJsonString();
        }

        private static JsonNode? Read(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            try
            {
                return JsonNode.Parse(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
    }
}
