namespace ManaCore.Graphics
{
    public sealed class ManaLaunchOptions
    {
        public ManaGraphicsBackendKind GraphicsBackend { get; private init; } = ManaGraphicsBackendKind.WebGpu;
        public string? WebGpuBackend { get; private init; }

        /// <summary>
        /// Set by <c>--play &lt;level&gt;</c>: skip the editor and run that level as the game. This is what
        /// the editor's Play In New Window launches, so the two paths stay the same one.
        /// </summary>
        public string? PlayLevelPath { get; private init; }

        /// <summary>Set by <c>--play-menu</c>: the game opening on its start screen of levels, as the phone app does.</summary>
        public bool PlayMenu { get; private init; }

        /// <summary>Set by <c>--level &lt;level&gt;</c>: start the editor with that level already open.</summary>
        public string? EditLevelPath { get; private init; }

        /// <summary>
        /// Set by <c>--command-file &lt;path&gt;</c>: drives the editor from a JSON script (camera moves,
        /// screenshots, quit) instead of interactive input -- see ManaCommandRunner.
        /// </summary>
        public string? CommandFilePath { get; private init; }

        /// <summary>Set by <c>--import &lt;pack.zip&gt;</c>: import a downloaded scene pack into Library/Imported, headless, and exit.</summary>
        public string? ImportPath { get; private init; }

        /// <summary>Set by <c>--precache-thumbnails</c>: make every missing asset thumbnail, headless, and exit.</summary>
        public bool PrecacheThumbnails { get; private init; }

        /// <summary>Set by <c>--mute</c> (or <c>MANA_MUTE=1</c>): no sound at all -- scripted test runs pass it.</summary>
        public bool Mute { get; private init; }

        /// <summary>
        /// Set by <c>--window-size 1080x1920</c> (or <c>MANA_WINDOW_SIZE</c>): the main window's size in pixels -- a
        /// portrait window for phone videos, say. Process-wide, as there is one main window; null keeps 1920 x 1080.
        /// </summary>
        public static (int Width, int Height)? WindowSize { get; private set; }

        /// <summary>Running a <c>--command-file</c>: its pictures must come out the size they were asked for on any screen.</summary>
        public static bool Scripted { get; private set; }

        /// <summary>Set by <c>--title &lt;name&gt;</c>: the play window's title, for a game shipped on its own (Rally.exe).</summary>
        public static string? WindowTitle { get; private set; }

        /// <summary>Set by <c>--icon &lt;file.ico&gt;</c>: the play window's icon (relative to the exe), for a game shipped on its own.</summary>
        public static string? WindowIcon { get; private set; }

        /// <summary>
        /// Set by <c>--vr</c> (or <c>MANA_VR=1</c>): render to a PC VR headset through OpenXR (a Quest over Link or Air
        /// Link), the window mirroring it. Process-wide, as the graphics device is made for it.
        /// </summary>
        public static bool VirtualReality { get; private set; }

        /// <summary>
        /// Set by <c>--host</c> (or <c>--host=7778</c>): play hosts a multiplayer session others can join on that port
        /// (7777 by default). Process-wide, as the session outlives the levels played in it.
        /// </summary>
        public static int? NetHostPort { get; private set; }

        /// <summary>Set by <c>--join &lt;address&gt;</c>: play joins the session at that address (<c>host:port</c> or a ws/wss URL).</summary>
        public static string? NetJoinAddress { get; private set; }

        /// <summary>
        /// Set by <c>--runs &lt;address&gt;</c>: the server that keeps and ranks finished runs, such as
        /// <c>http://localhost:5080/runs</c> (<c>ManaRelay --runs &lt;folder&gt;</c>). Without it runs stay on this machine.
        /// </summary>
        public static string? NetRunsAddress { get; private set; }

        /// <summary>Set by <c>--name &lt;name&gt;</c>: what other players see this one called.</summary>
        public static string NetPlayerName { get; private set; } = "Player";

        /// <summary>
        /// What the platform calls this player (their Game Center nickname on an iPhone), once it has said; null without.
        /// A game may use it where the player has chosen no name. It can arrive some seconds after the game starts.
        /// </summary>
        public static string? PlatformPlayerName { get; set; }

        /// <summary>
        /// Set by <c>--net-lag 150</c> or <c>--net-lag 150:60</c>: this player's link held back that many milliseconds
        /// each way, plus up to the second number at random, to try a game on a bad connection.
        /// </summary>
        public static int NetLagMilliseconds { get; private set; }

        /// <summary>The random part of <c>--net-lag</c>, milliseconds.</summary>
        public static int NetJitterMilliseconds { get; private set; }

        /// <summary>The default port <c>--host</c> listens on, matching <c>ManaWebSocketRelayServer.DefaultPort</c>.</summary>
        public const int DefaultNetPort = 7777;

        public static ManaLaunchOptions Parse(string[] args)
        {
            var graphicsBackend = ParseGraphicsBackend(Environment.GetEnvironmentVariable("MANA_GRAPHICS_BACKEND"));
            var webGpuBackend = Environment.GetEnvironmentVariable("MANA_WGPU_BACKEND");
            string? playLevelPath = null;
            string? editLevelPath = null;
            string? commandFilePath = null;
            var precacheThumbnails = false;
            string? importPath = null;
            var playMenu = false;
            var mute = Environment.GetEnvironmentVariable("MANA_MUTE") is "1" or "true";
            if (Environment.GetEnvironmentVariable("MANA_VR") is "1" or "true")
            {
                VirtualReality = true;
            }
            if (ParseWindowSize(Environment.GetEnvironmentVariable("MANA_WINDOW_SIZE")) is { } sizeFromEnvironment)
            {
                WindowSize = sizeFromEnvironment;
            }

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg.Equals("--webgpu", StringComparison.OrdinalIgnoreCase))
                {
                    graphicsBackend = ManaGraphicsBackendKind.WebGpu;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--graphics", out var graphicsValue) ||
                    TryReadOptionValue(args, ref i, "--graphics-backend", out graphicsValue))
                {
                    graphicsBackend = ParseGraphicsBackend(graphicsValue);
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--wgpu-backend", out var webGpuBackendValue) ||
                    TryReadOptionValue(args, ref i, "--webgpu-backend", out webGpuBackendValue))
                {
                    webGpuBackend = webGpuBackendValue;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--play", out var playValue))
                {
                    playLevelPath = playValue;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--level", out var editValue))
                {
                    editLevelPath = editValue;
                    continue;
                }

                if (arg.Equals("--play-menu", StringComparison.OrdinalIgnoreCase))
                {
                    playMenu = true;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--import", out var importValue))
                {
                    importPath = importValue;
                    continue;
                }

                if (arg.Equals("--precache-thumbnails", StringComparison.OrdinalIgnoreCase))
                {
                    precacheThumbnails = true;
                    continue;
                }

                if (arg.Equals("--vr", StringComparison.OrdinalIgnoreCase))
                {
                    VirtualReality = true;
                    continue;
                }

                if (arg.Equals("--host", StringComparison.OrdinalIgnoreCase))
                {
                    NetHostPort = DefaultNetPort;
                    continue;
                }

                if (arg.StartsWith("--host=", StringComparison.OrdinalIgnoreCase))
                {
                    if (!int.TryParse(arg["--host=".Length..], out var port) || port <= 0 || port > 65535)
                    {
                        throw new ArgumentException($"{arg}: the port must be 1..65535.");
                    }
                    NetHostPort = port;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--join", out var joinValue))
                {
                    NetJoinAddress = joinValue;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--runs", out var runsValue))
                {
                    // Runs stay on this computer, whatever server the game would use by itself.
                    if (string.Equals(runsValue, "off", StringComparison.OrdinalIgnoreCase))
                    {
                        NetRunsAddress = "";
                        continue;
                    }
                    if (!Uri.TryCreate(runsValue, UriKind.Absolute, out var runs) || runs.Scheme is not ("http" or "https"))
                    {
                        throw new ArgumentException($"--runs {runsValue}: give an http or https address, or off.");
                    }
                    NetRunsAddress = runsValue;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--net-lag", out var lagValue) && lagValue != null)
                {
                    var parts = lagValue.Split(':');
                    if (!int.TryParse(parts[0], out var lag) || lag < 0 || lag > 5000)
                    {
                        throw new ArgumentException($"--net-lag {lagValue}: give milliseconds, 0..5000, and optionally :jitter.");
                    }
                    var jitter = 0;
                    if (parts.Length > 1 && (!int.TryParse(parts[1], out jitter) || jitter < 0 || jitter > 5000))
                    {
                        throw new ArgumentException($"--net-lag {lagValue}: the jitter must be 0..5000 ms.");
                    }
                    NetLagMilliseconds = lag;
                    NetJitterMilliseconds = jitter;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--name", out var nameValue) && !string.IsNullOrWhiteSpace(nameValue))
                {
                    NetPlayerName = nameValue.Trim();
                    continue;
                }

                if (arg.Equals("--mute", StringComparison.OrdinalIgnoreCase))
                {
                    mute = true;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--window-size", out var windowSizeValue))
                {
                    WindowSize = ParseWindowSize(windowSizeValue)
                        ?? throw new ArgumentException($"--window-size '{windowSizeValue}' is not WIDTHxHEIGHT, e.g. 1080x1920.");
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--icon", out var iconValue))
                {
                    WindowIcon = iconValue;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--title", out var titleValue))
                {
                    WindowTitle = titleValue;
                    continue;
                }

                if (TryReadOptionValue(args, ref i, "--command-file", out var commandFileValue))
                {
                    commandFilePath = commandFileValue;
                }
            }

            Scripted = !string.IsNullOrWhiteSpace(commandFilePath);
            return new ManaLaunchOptions
            {
                GraphicsBackend = graphicsBackend,
                WebGpuBackend = string.IsNullOrWhiteSpace(webGpuBackend) ? null : webGpuBackend,
                PlayLevelPath = string.IsNullOrWhiteSpace(playLevelPath) ? null : playLevelPath,
                EditLevelPath = string.IsNullOrWhiteSpace(editLevelPath) ? null : editLevelPath,
                CommandFilePath = string.IsNullOrWhiteSpace(commandFilePath) ? null : commandFilePath,
                PrecacheThumbnails = precacheThumbnails,
                ImportPath = string.IsNullOrWhiteSpace(importPath) ? null : importPath,
                Mute = mute,
                PlayMenu = playMenu
            };
        }

        /// <summary>"1080x1920" as (1080, 1920); null for anything else.</summary>
        public static (int Width, int Height)? ParseWindowSize(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }
            var parts = value.Trim().ToLowerInvariant().Split('x');
            if (parts.Length != 2
                || !int.TryParse(parts[0], out var width)
                || !int.TryParse(parts[1], out var height)
                || width < 64 || height < 64 || width > 16384 || height > 16384)
            {
                return null;
            }
            return (width, height);
        }

        private static ManaGraphicsBackendKind ParseGraphicsBackend(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return ManaGraphicsBackendKind.WebGpu;
            }

            return value.Trim().ToLowerInvariant() switch
            {
                "webgpu" or "wgpu" => ManaGraphicsBackendKind.WebGpu,
                "opengl" or "gl" => throw new ArgumentException("OpenGL support has been removed. Use WebGPU (--graphics webgpu)."),
                _ => ManaGraphicsBackendKind.WebGpu
            };
        }

        private static bool TryReadOptionValue(string[] args, ref int index, string optionName, out string? value)
        {
            value = null;
            var arg = args[index];
            if (arg.Equals(optionName, StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Length)
                {
                    return false;
                }

                value = args[++index];
                return true;
            }

            var prefix = optionName + "=";
            if (!arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            value = arg[prefix.Length..];
            return true;
        }
    }
}
