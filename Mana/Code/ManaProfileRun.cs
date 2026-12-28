using ManaCore.Diagnostics;

namespace Mana
{
    /// <summary>
    /// One profile from start to page: records so many frames, then writes the report and, beside it, the numbers a later
    /// run is compared with. Started by the World Perf panel's button or the <c>profile_report</c> command.
    /// </summary>
    public static class ManaProfileRun
    {
        /// <summary>A few seconds: long enough for a collection or a hitch to show.</summary>
        public const int DefaultFrames = 600;

        private static ManaContext? _context;
        private static string _path = "";
        private static string? _before;
        private static int _frames;
        private static double _seconds;
        private static readonly System.Diagnostics.Stopwatch _clock = new();
        private static string _setting = "";

        public static bool Running { get; private set; }

        /// <summary>The last report written; empty before the first.</summary>
        public static string LastPath { get; private set; } = "";

        /// <summary>Records <paramref name="frames"/> frames, or for <paramref name="seconds"/> when given, into <paramref name="path"/> (.md, its numbers beside it as .json);
        /// <paramref name="before"/> is an earlier run's .json to compare with.</summary>
        public static void Start(ManaContext context, string path, int frames = DefaultFrames, string? before = null, double seconds = 0.0)
        {
            _context = context;
            _path = Path.ChangeExtension(path, ".md");
            _before = before;
            _frames = frames;
            if (_frames <= 0)
            {
                _frames = DefaultFrames;
            }
            _seconds = seconds;
            _clock.Restart();
            var build = "a release build";
#if DEBUG
            build = "a debug build, whose CPU times run long";
#endif
            var size = context.Window.FramebufferSize;
            _setting = $"{ManaGpuInfo.Description}, {size.X} x {size.Y}, {build}. ";
            Running = true;
            ManaProfileCapture.Begin();
        }

        /// <summary>Once a frame: writes the report when enough of them are in.</summary>
        internal static void Update()
        {
            if (!Running || _context == null)
            {
                return;
            }
            var done = ManaProfileCapture.FrameCount >= _frames;
            if (_seconds > 0.0)
            {
                done = _clock.Elapsed.TotalSeconds >= _seconds;
            }
            if (!done)
            {
                return;
            }
            Running = false;
            var groups = new Dictionary<string, (int Count, long Triangles)>();
            foreach (var mesh in _context.World.CreateRenderScene().Meshes)
            {
                var name = ManaProfileCapture.GroupName(mesh.Name);
                var copies = mesh.Copies?.Count ?? 1;
                groups.TryGetValue(name, out var group);
                groups[name] = (group.Count + copies, group.Triangles + (long)copies * mesh.MeshData.Indexes.Length / 3);
            }
            var recorded = ManaProfileCapture.End(Path.GetFileNameWithoutExtension(_path),
                groups.Select(group => new ManaProfileReport.MeshCost(group.Key, group.Value.Count, group.Value.Triangles)), _setting);
            string? before = null;
            if (_before != null && File.Exists(_before))
            {
                before = File.ReadAllText(_before);
            }
            if (Path.GetDirectoryName(Path.GetFullPath(_path)) is { } folder)
            {
                Directory.CreateDirectory(folder);
            }
            File.WriteAllText(_path, recorded.ToMarkdown(before));
            File.WriteAllText(Path.ChangeExtension(_path, ".json"), recorded.ToJson());
            LastPath = _path;
            ManaLog.WriteDiagnostic($"Profile: {recorded.Verdict} frame {recorded.FrameMs.Median:0.0} ms, CPU {recorded.CpuMs.Median:0.0}, GPU {recorded.GpuMs.Median:0.0}. {_path}");
        }
    }
}
