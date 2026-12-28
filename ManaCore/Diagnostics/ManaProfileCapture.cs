using System.Text.RegularExpressions;

namespace ManaCore.Diagnostics
{
    /// <summary>
    /// Records a run of frames for a <see cref="ManaProfileReport"/>: every frame's length and CPU scopes, what each GPU
    /// pass took and what it drew. Off, it costs a flag test; <see cref="ManaFrameProfiler"/> feeds it as each frame ends.
    /// </summary>
    public static class ManaProfileCapture
    {
        /// <summary>The GPU half of the main thread's frame; it runs outside the "Frame: " scopes.</summary>
        public const string DrawScope = "GPU: ClearFrame Total";
        /// <summary>Handing the picture over, inside <see cref="DrawScope"/>, which can wait for the screen.</summary>
        public const string PresentScope = "GPU: Present";
        /// <summary>Waiting for a picture to draw into, before <see cref="DrawScope"/> starts.</summary>
        public const string AcquireScope = "GPU: Wait for Screen";

        // ---- Tuning ----
        /// <summary>Slow frames kept with what they spent their time on.</summary>
        private const int SlowFramesKept = 5;
        private const int ScopesPerSlowFrame = 5;

        private static readonly object Gate = new();
        private static readonly List<double> Frames = [];
        private static readonly List<double> Busy = [];
        private static readonly List<double> GpuFrames = [];
        private static readonly Dictionary<string, Series> Scopes = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, Series> Passes = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, (long Draws, long Triangles)> Drawn = new(StringComparer.Ordinal);
        private static readonly List<ManaProfileReport.SlowFrame> Slow = [];
        private static string _pass = "Other";
        private static double _allocatedMb;
        private static int _collections;
        private static int _drawnFrames;
        private static double _pauseMs;

        /// <summary>True between <see cref="Begin"/> and <see cref="End"/>: passes are timed and draws counted.</summary>
        public static bool Recording { get; private set; }

        /// <summary>Frames recorded so far.</summary>
        public static int FrameCount
        {
            get
            {
                lock (Gate)
                {
                    return Frames.Count;
                }
            }
        }

        private sealed class Series
        {
            public double Total;
            public double Peak;
            public long Calls;
            public long Bytes;

            public void Add(double ms, long calls, long bytes)
            {
                Total += ms;
                Peak = Math.Max(Peak, ms);
                Calls += calls;
                Bytes += bytes;
            }
        }

        public static void Begin()
        {
            lock (Gate)
            {
                Frames.Clear();
                Busy.Clear();
                GpuFrames.Clear();
                Scopes.Clear();
                Passes.Clear();
                Drawn.Clear();
                Slow.Clear();
                _pass = "Other";
                _allocatedMb = 0.0;
                _collections = 0;
                _drawnFrames = 0;
                _pauseMs = 0.0;
                Recording = true;
            }
        }

        /// <summary>Stops, and sums up what was recorded; <paramref name="meshes"/> is what the scene holds.</summary>
        public static ManaProfileReport End(string title, IEnumerable<ManaProfileReport.MeshCost> meshes, string setting = "")
        {
            lock (Gate)
            {
                Recording = false;
                var frames = Math.Max(1, Frames.Count);
                var gpuFrames = Math.Max(1, GpuFrames.Count);
                var passes = new List<ManaProfileReport.PassCost>();
                foreach (var name in Passes.Keys.Union(Drawn.Keys))
                {
                    Passes.TryGetValue(name, out var time);
                    Drawn.TryGetValue(name, out var drawn);
                    passes.Add(new ManaProfileReport.PassCost(name, (time?.Total ?? 0.0) / gpuFrames, time?.Peak ?? 0.0,
                        drawn.Draws / frames, drawn.Triangles / frames));
                }
                return new ManaProfileReport
                {
                    Title = title,
                    Setting = setting,
                    Frames = Frames.Count,
                    DrawnFrames = _drawnFrames,
                    FrameMs = ManaProfileReport.Spread.Of(Frames),
                    CpuMs = ManaProfileReport.Spread.Of(Busy),
                    GpuMs = ManaProfileReport.Spread.Of(GpuFrames),
                    AllocatedMb = _allocatedMb / frames,
                    Collections = _collections,
                    CollectorMs = _pauseMs,
                    Passes = [.. passes.OrderByDescending(pass => pass.Ms).ThenByDescending(pass => pass.Triangles)],
                    Scopes = [.. Scopes.Select(scope => new ManaProfileReport.ScopeCost(scope.Key, scope.Value.Total / frames,
                        scope.Value.Peak, scope.Value.Calls / (double)frames, scope.Value.Bytes / 1024.0 / frames)).OrderByDescending(scope => scope.Ms)],
                    Meshes = [.. meshes.OrderByDescending(mesh => mesh.Triangles)],
                    SlowFrames = [.. Slow]
                };
            }
        }

        /// <summary>The GPU pass draws are counted against from here on.</summary>
        public static void EnterPass(string name) => _pass = name;

        /// <summary>One draw call of <paramref name="triangles"/>, times <paramref name="copies"/>, in the current pass.</summary>
        public static void Draw(long triangles, long copies)
        {
            if (!Recording)
            {
                return;
            }
            lock (Gate)
            {
                Drawn.TryGetValue(_pass, out var drawn);
                Drawn[_pass] = (drawn.Draws + 1, drawn.Triangles + triangles * copies);
            }
        }

        /// <summary>One frame's passes as the GPU timed them, start and end in milliseconds; they come back a few frames late.</summary>
        public static void AddGpuFrame(IReadOnlyList<(string Name, double Start, double End)> passes)
        {
            lock (Gate)
            {
                if (!Recording || passes.Count == 0)
                {
                    return;
                }
                foreach (var pass in OwnTimes(passes).GroupBy(pass => pass.Name))
                {
                    if (!Passes.TryGetValue(pass.Key, out var series))
                    {
                        series = new Series();
                        Passes[pass.Key] = series;
                    }
                    series.Add(pass.Sum(own => own.Ms), pass.Count(), 0);
                }
                GpuFrames.Add(OwnTimes(passes).Sum(pass => pass.Ms));
            }
        }

        /// <summary>
        /// What each pass kept the GPU for: from when the ones finishing before it were done. Passes overlap on a tiled GPU,
        /// where a late one starts early and then waits for the picture it reads, so its whole length says little. These add
        /// up to the time the GPU was busy.
        /// </summary>
        public static List<(string Name, double Ms)> OwnTimes(IEnumerable<(string Name, double Start, double End)> passes)
        {
            var own = new List<(string, double)>();
            var reached = double.NegativeInfinity;
            foreach (var (name, start, end) in passes.OrderBy(pass => pass.End))
            {
                own.Add((name, end - Math.Max(start, reached)));
                reached = end;
            }
            return own;
        }

        internal static void AddFrame(double frameMs, IReadOnlyList<(string Name, double Ms, int Calls, long Bytes)> scopes,
            double allocatedMb, int collections, double pauseMs)
        {
            lock (Gate)
            {
                if (!Recording)
                {
                    return;
                }
                Frames.Add(frameMs);
                _allocatedMb += allocatedMb;
                _collections += collections;
                _pauseMs += pauseMs;

                var busy = 0.0;
                foreach (var (name, ms, calls, bytes) in scopes)
                {
                    if (!Scopes.TryGetValue(name, out var series))
                    {
                        series = new Series();
                        Scopes[name] = series;
                    }
                    series.Add(ms, calls, bytes);
                    if (name == DrawScope || name.StartsWith(ManaFrameProfiler.FrameScopePrefix, StringComparison.Ordinal))
                    {
                        busy += ms;
                    }
                    if (name == PresentScope)
                    {
                        _drawnFrames++;
                        busy -= ms;
                    }
                }
                Busy.Add(Math.Max(0.0, busy));

                if (Slow.Count == SlowFramesKept && frameMs <= Slow[^1].Ms)
                {
                    return;
                }
                var worst = scopes.Where(scope => !scope.Name.StartsWith(ManaFrameProfiler.FrameScopePrefix, StringComparison.Ordinal))
                    .OrderByDescending(scope => scope.Ms).Take(ScopesPerSlowFrame).Select(scope => $"{scope.Name} {scope.Ms:0.0}");
                Slow.Add(new ManaProfileReport.SlowFrame(Frames.Count, frameMs, pauseMs, string.Join(", ", worst)));
                Slow.Sort(static (a, b) => b.Ms.CompareTo(a.Ms));
                if (Slow.Count > SlowFramesKept)
                {
                    Slow.RemoveAt(SlowFramesKept);
                }
            }
        }

        /// <summary>A mesh's name with its numbers taken out, so a hundred trees are one line.</summary>
        public static string GroupName(string name) => Regex.Replace(name, "-?[0-9]+", "#");
    }
}
