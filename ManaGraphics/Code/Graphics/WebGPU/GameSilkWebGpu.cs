using Silk.NET.Maths;
using ManaGraphics.Code.Graphics.Bindings;
using Silk.NET.Input;
using Silk.NET.Windowing;
using ManaGraphics.Code.Diagnostics;
using ManaCore.Graphics;
#if MANA_BROWSER
using ManaGraphics.Code.Graphics.Browser;
#endif

namespace ManaGraphics.Code.Graphics
{
    public sealed class GameSilkWebGpu
    {
        private readonly string _title;
        private readonly string? _requestedBackend;
        private readonly Func<ManaRenderScene>? _renderSceneProvider;
        private readonly Action<IWindow, IInputContext>? _inputReady;
        private readonly Action<double>? _beforeRender;
        private readonly Action<double>? _onRender;
        private readonly Action<ManaWebGpuContext, IInputContext>? _webGpuReady;
        private readonly string? _iconPath;
        private readonly Action? _onClosing;
        private bool _closed;
        private bool _rendering;
        private bool _closeRequested;
        private double _elapsedSeconds;
        private IWindow _window = null!;
        private IInputContext? _input;
        private ManaWebGpuContext? _webGpu;

        public GameSilkWebGpu(
            string title,
            string? requestedBackend,
            Func<ManaRenderScene>? renderSceneProvider = null,
            Action<IWindow, IInputContext>? inputReady = null,
            Action<double>? beforeRender = null,
            Action<double>? onRender = null,
            Action<ManaWebGpuContext, IInputContext>? webGpuReady = null,
            Vector2D<int>? windowSize = null,
            string? iconPath = null,
            Action? onClosing = null)
        {
            _title = title;
            _windowSize = windowSize ?? new Vector2D<int>(1920, 1080);
            if (windowSize == null && ManaLaunchOptions.WindowSize is { } requested)
            {
                _windowSize = new Vector2D<int>(requested.Width, requested.Height);
            }
            _requestedBackend = requestedBackend;
            _renderSceneProvider = renderSceneProvider;
            _inputReady = inputReady;
            _beforeRender = beforeRender;
            _onRender = onRender;
            _webGpuReady = webGpuReady;
            _iconPath = iconPath;
            _onClosing = onClosing;
        }

        private readonly Vector2D<int> _windowSize;

        public void Run()
        {
#if MANA_BROWSER
            RunBrowser();
#else
            if (ManaWebGpuNativeHost.Current is { } host)
            {
                // A phone's view: its Run fires Load and returns, and the platform's display link drives the frames.
                ManaConsole.WriteDiagnostic("Running WebGPU on the platform's own view.");
                _window = host.Window;
                _window.Load += Load;
                _window.Render += Render;
                _window.FramebufferResize += Resize;
                _window.Closing += Closing;
                _window.Run();
                return;
            }

            ManaConsole.WriteDiagnostic("Creating WebGPU Silk window.");
            var options = WindowOptions.Default;
            options.API = new GraphicsAPI(ContextAPI.None, new APIVersion(0, 0));
            options.Title = _title;
            options.Size = _windowSize;
            Place(ref options);
            options.WindowState = WindowState.Normal;
            options.FramesPerSecond = 90;
            options.UpdatesPerSecond = 90;
            options.ShouldSwapAutomatically = false;
            if (ManaWebGpuDevice.Uncapped)
            {
                // Zero is Silk's "as fast as it can".
                options.FramesPerSecond = 0;
                options.UpdatesPerSecond = 0;
                ManaConsole.WriteDiagnostic("MANA_UNCAPPED: frame limiter and vsync off.");
            }

            _window = Window.Create(options);
            if (!ManaWebGpuDevice.Uncapped)
            {
                // Once open (its monitor is known then): pace to the display -- a 90 cap held a 120 or 144 Hz screen short.
                _window.Load += () =>
                {
                    var rate = LimiterRate(_window.Monitor?.VideoMode.RefreshRate);
                    _window.FramesPerSecond = rate;
                    _window.UpdatesPerSecond = rate;
                    ManaConsole.WriteDiagnostic($"Frame limiter: {rate} fps. Window {_window.Size.X}x{_window.Size.Y} opened at {_window.Position.X},{_window.Position.Y}.");
                };
            }
            _window.Load += Load;
            _window.Render += Render;
            _window.FramebufferResize += Resize;
            _window.Closing += Closing;
            ManaConsole.WriteDiagnostic("Running WebGPU Silk window.");
            _window.Run();
#endif
        }

#if !MANA_BROWSER
        // In the middle of the main screen, clear of its menu bar and dock. Asked for before the window is made, so it
        // never shows anywhere else first.
        private static unsafe void Place(ref WindowOptions options)
        {
            try
            {
                var bounds = Silk.NET.Windowing.Monitor.GetMainMonitor(null).Bounds;
                var screen = (bounds.Origin.X, bounds.Origin.Y, bounds.Size.X, bounds.Size.Y);
                var glfw = Silk.NET.GLFW.Glfw.GetApi();
                var main = glfw.GetPrimaryMonitor();
                if (main != null)
                {
                    glfw.GetMonitorWorkarea(main, out var x, out var y, out var width, out var height);
                    if (width > 0 && height > 0)
                    {
                        screen = (x, y, width, height);
                    }
                }
                // A size somebody asked for, or a script's pictures depend on, is kept.
                var shrink = ManaLaunchOptions.WindowSize == null && !ManaLaunchOptions.Scripted;
                var placed = ManaWindowStart.Fit((options.Size.X, options.Size.Y), screen, shrink);
                options.Position = new Vector2D<int>(placed.X, placed.Y);
                options.Size = new Vector2D<int>(placed.Width, placed.Height);
                ManaConsole.WriteDiagnostic($"Window {placed.Width}x{placed.Height} at {placed.X},{placed.Y} on a screen with {screen.Item3}x{screen.Item4} free at {screen.Item1},{screen.Item2}.");
            }
            catch (Exception exception)
            {
                ManaConsole.WriteDiagnostic($"The window opens where the system puts it: {exception.Message}");
            }
        }
#endif

        /// <summary>The frame limiter's rate for a display refreshing <paramref name="refresh"/> times a second (unknown: 120).</summary>
        internal static int LimiterRate(int? refresh)
        {
            if (refresh is not { } hertz || hertz < 30)
            {
                return 120;
            }
            return Math.Min(hertz, 360);
        }

#if MANA_BROWSER
        // Browser entry point, exercised by both web hosts in a real WebGPU browser.
        private async void RunBrowser()
        {
            try
            {
                Console.WriteLine("[RunBrowser] Creating browser WebGPU window.");
                var browserWindow = new ManaBrowserWindow("#manaCanvas");
                _window = browserWindow;
                _window.Closing += Closing;
                _window.FramebufferResize += Resize;
                browserWindow.Initialize();
                Console.WriteLine($"[RunBrowser] Window initialized, framebuffer size = {_window.FramebufferSize}.");

                _input = new ManaBrowserInputContext();
                _inputReady?.Invoke(_window, _input);

                Console.WriteLine("[RunBrowser] Constructing ManaWebGpuContext (sync part: instance + surface)...");
                var browserWebGpu = new ManaWebGpuContext(_window, _input, _requestedBackend, _renderSceneProvider);
                _webGpu = browserWebGpu;
                Console.WriteLine("[RunBrowser] Sync part done. Awaiting CompleteBrowserInitializationAsync (adapter/device request)...");
                await browserWebGpu.CompleteBrowserInitializationAsync();
                Console.WriteLine("[RunBrowser] CompleteBrowserInitializationAsync returned.");
                if (_closed) { return; }

                _webGpuReady?.Invoke(_webGpu, _input);

                browserWindow.Render += Render;
                browserWindow.StartRenderLoop();
                Console.WriteLine("[RunBrowser] Render loop started.");
            }
            catch (Exception ex)
            {
                var wasClosing = _closeRequested;
                Closing();
                if (wasClosing) { return; }
                Console.WriteLine("[RunBrowser] Browser WebGPU bring-up failed.");
                Console.WriteLine(ex);

                // Not rethrown: this is async void, so a throw kills the wasm runtime (exit code 1) and the
                // loading overlay just sits at its last percentage with nothing saying why.
                ManaBrowserInterop.ReportLoadingFailed(
                    "WebGPU is unavailable in this browser (no graphics adapter was found).\n" +
                    "Try a current desktop Chrome or Edge with hardware acceleration on, or open the editor in its own tab.\n\n" +
                    ex.Message);
            }
        }
#endif

        private void Load()
        {
            try
            {
                ManaConsole.WriteDiagnosticElapsed("WebGPU window Load started.");
                ManaWindowIcon.Apply(_window, _iconPath);
#if MANA_BROWSER
                _input = _window.CreateInput();
#else
                _input = ManaWebGpuNativeHost.Current?.Input ?? _window.CreateInput();
                // Windows can drive a VR headset, whose controllers press keys and buttons through this.
                if (ManaWebGpuNativeHost.Current == null && OperatingSystem.IsWindows())
                {
                    _input = new Xr.ManaXrInputContext(_input);
                }
#endif

                // The game mode's Load runs here, and the background loading it starts races the rest of this method.
                _inputReady?.Invoke(_window, _input);
                ManaConsole.WriteDiagnosticElapsed("Game mode load dispatched; background loading may already be under way.");

                // Nothing can present until the device request and eager pipelines here finish.
                _webGpu = CreateContext();
                ManaConsole.WriteDiagnosticElapsed("WebGPU device and surface ready.");

                _webGpuReady?.Invoke(_webGpu, _input);
                ManaConsole.WriteDiagnosticElapsed("WebGPU context loaded; entering the frame loop next.");
            }
            catch (Exception ex)
            {
                ManaConsole.WriteDiagnostic("WebGPU Load failed.");
                ManaConsole.WriteDiagnostic(ex);
                throw;
            }
        }

        private ManaWebGpuContext CreateContext()
        {
            try
            {
                return new ManaWebGpuContext(_window, _input, _requestedBackend, _renderSceneProvider);
            }
            catch (ManaWebGpuDeviceLostException ex) when (OperatingSystem.IsWindows())
            {
                // Only the failed context has been disposed. Keep the window, input and loading game.
                var backend = string.IsNullOrWhiteSpace(_requestedBackend) && !ManaXr.Requested && !ManaLaunchOptions.VirtualReality
                    ? "dx12" : _requestedBackend;
                ManaConsole.WriteDiagnostic($"[WebGPU] {ex.Message}. Retrying startup once with {backend ?? "Vulkan"}.");
                return new ManaWebGpuContext(_window, _input, backend, _renderSceneProvider);
            }
        }

        private bool _loggedFirstRender;
        private string? _lastFailure;
        private int _repeatedFailures;
        private double _lastFailureLog;

        // The first of each failure in full; the same one again at most every 5 s, with how often it happened.
        private void ReportFailedFrame(Exception ex)
        {
            var key = ex.GetType().FullName + ex.Message + ex.StackTrace;
            var now = Environment.TickCount64 / 1000.0;
            if (key != _lastFailure)
            {
                _lastFailure = key;
                _repeatedFailures = 0;
                _lastFailureLog = now;
                Console.WriteLine($"[Render] Frame failed, carrying on: {ex}");
                return;
            }
            _repeatedFailures++;
            if (now - _lastFailureLog >= 5.0)
            {
                _lastFailureLog = now;
                Console.WriteLine($"[Render] Frame failed again ({_repeatedFailures} more): {ex.GetType().Name}: {ex.Message}");
                _repeatedFailures = 0;
            }
        }

        private void Render(double deltaTime)
        {
            if (_closeRequested)
            {
                return;
            }
            _rendering = true;
            try
            {
                RenderFrame(deltaTime);
            }
            catch (ManaWebGpuDeviceLostException ex)
            {
                ManaConsole.WriteDiagnostic($"[WebGPU] {ex.Message}. Closing the window because the active renderer is no longer usable.");
                _window.Close();
            }
            catch (Exception ex) when (OperatingSystem.IsBrowser())
            {
                // Thrown out of the loop, one bad frame stopped the browser game for good (it looked frozen): log it, go on.
                ReportFailedFrame(ex);
            }
            catch (Exception ex)
            {
                // In the log file as well: an app opened from the desktop has no console, and this ends it.
                ManaConsole.WriteDiagnostic($"[Render] Frame failed: {ex}");
                throw;
            }
            finally
            {
                _rendering = false;
                if (_closeRequested)
                {
                    Closing();
                }
            }
        }

        private void RenderFrame(double deltaTime)
        {
            if (!_loggedFirstRender)
            {
                _loggedFirstRender = true;

                // The first frame tick: compare with "WebGPU context loaded" to tell bring-up delay from frame cost.
                ManaConsole.WriteDiagnosticElapsed("First frame loop tick.");
            }

            _elapsedSeconds += deltaTime;
            _beforeRender?.Invoke(deltaTime);
            if (_closeRequested)
            {
                return;
            }
            _onRender?.Invoke(deltaTime);
            if (_closeRequested)
            {
                return;
            }

            var t = (float)_elapsedSeconds;
            var clearColor = new Color
            {
                R = 100 / 255.0f,
                G = 149 / 255.0f,
                B = 237 / 255.0f,
                A = 255 / 255.0f
            };

            _webGpu?.ClearFrame(clearColor);
#if !MANA_BROWSER
            PaceForHeadset();
#endif
        }

#if !MANA_BROWSER
        private bool _headsetPaced;
        private double _limitedFramesPerSecond;
        private double _limitedUpdatesPerSecond;

        // While a VR headset runs it paces the frames (xrWaitFrame); the window's limiter would only make it miss them.
        private void PaceForHeadset()
        {
            var running = _webGpu?.XrRunning == true;
            if (running == _headsetPaced || ManaWebGpuNativeHost.Current != null)
            {
                return;
            }
            _headsetPaced = running;
            if (running)
            {
                _limitedFramesPerSecond = _window.FramesPerSecond;
                _limitedUpdatesPerSecond = _window.UpdatesPerSecond;
                _window.FramesPerSecond = 0;
                _window.UpdatesPerSecond = 0;
                return;
            }
            _window.FramesPerSecond = _limitedFramesPerSecond;
            _window.UpdatesPerSecond = _limitedUpdatesPerSecond;
        }
#endif

        private void Resize(Vector2D<int> size)
        {
            _webGpu?.Resize(size);
        }

        private void Closing()
        {
            _closeRequested = true;
            // A command can close the window inside update/render; let that callback unwind first.
            if (_rendering || _closed)
            {
                return;
            }
            _closed = true;
            try
            {
                // Retire application work before releasing the device it may still target.
                _onClosing?.Invoke();
            }
            finally
            {
                _webGpu?.Dispose();
                _webGpu = null;
                _input?.Dispose();
                _input = null;
            }
        }
    }
}
