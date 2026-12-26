using System.Runtime.InteropServices;
using global::Android.App;
using global::Android.Content.PM;
using global::Android.OS;
using global::Android.Views;
using global::Android.Widget;
using Mana.Code.GameModes;
using ManaCore.Graphics;
using ManaGraphics.Code.Graphics;
using ManaGraphics.Code.Graphics.Bindings;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace ManaEditor.Android;

/// <summary>
/// The game, full screen: the engine's WebGPU renderer drawing into a SurfaceView (wgpu-native on Vulkan), with the
/// touch controls over it (on a bar the game's UI draws for them, its picture fitted above). Runs the same
/// <see cref="VoxelPlayGameMode"/> as <c>ManaEditor --play</c> and the iPhone app.
/// </summary>
[Activity(MainLauncher = true, Exported = true, Theme = "@android:style/Theme.Black.NoTitleBar.Fullscreen",
    ScreenOrientation = ScreenOrientation.Sensor, LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode | ConfigChanges.Density)]
public sealed class MainActivity : Activity, ISurfaceHolderCallback
{
    private readonly AndroidInput _input = new();
    private AndroidWindow? _window;
    private SurfaceView? _surfaceView;
    private TouchControlsView? _controls;
    private AndroidTilt? _tilt;
    private VoxelPlayGameMode? _game;
    private nint _nativeWindow;
    private ManaUI.Thickness _insets;
    private float _density = 1;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AndroidLog.Trace($"Unhandled: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => AndroidLog.Trace($"Unobserved task exception: {e.Exception}");
        AndroidLog.Trace("Starting");
        // The engine finds Content/ and Assets/ beside its working folder, as when run from the repo; logs and command
        // scripts live where adb can reach them (Android/data/<app>/files).
        var shared = GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir!.AbsolutePath;
        System.Environment.SetEnvironmentVariable("MANA_LOG_ROOT", shared);
        System.Environment.CurrentDirectory = GameFiles.Unpack(this);
        AndroidAudioBackend.Install();
        AndroidHaptics.Install(this);
        _density = Resources!.DisplayMetrics!.Density;

        Window!.Attributes!.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.Always;
        Window.AddFlags(WindowManagerFlags.KeepScreenOn);
        var root = new FrameLayout(this);
        _surfaceView = new SurfaceView(this);
        _surfaceView.Holder!.AddCallback(this);
        root.AddView(_surfaceView, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _controls = new TouchControlsView(this, _input);
        _tilt = new AndroidTilt(this);
        root.AddView(_controls, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        root.SetOnApplyWindowInsetsListener(new InsetsListener(this));
        SetContentView(root);
        HideSystemBars();
        _window = new AndroidWindow(_input);
    }

    private void HideSystemBars()
    {
        // Immersive: the bars come back with a swipe from the edge and hide again by themselves.
        var controller = Window!.InsetsController;
        if (controller != null)
        {
            controller.Hide(WindowInsets.Type.SystemBars());
            controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
        }
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus)
        {
            HideSystemBars();
        }
    }

    private sealed class InsetsListener : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        private readonly MainActivity _activity;

        public InsetsListener(MainActivity activity)
        {
            _activity = activity;
        }

        public WindowInsets OnApplyWindowInsets(View view, WindowInsets insets)
        {
            // The camera cutout and the home gesture's strip stay clear; the bars themselves are hidden.
            var cutout = insets.GetInsets(WindowInsets.Type.DisplayCutout());
            var gestures = insets.GetInsetsIgnoringVisibility(WindowInsets.Type.MandatorySystemGestures());
            var density = _activity._density;
            _activity._insets = new ManaUI.Thickness(cutout.Left / density, cutout.Top / density, cutout.Right / density,
                Math.Max(cutout.Bottom, gestures.Bottom) / density);
            if (_activity._controls != null)
            {
                _activity._controls.Insets = _activity._insets;
            }
            return insets;
        }
    }

    // ----- The surface -----

    [DllImport("android")]
    private static extern nint ANativeWindow_fromSurface(nint env, nint surface);

    [DllImport("android")]
    private static extern void ANativeWindow_release(nint window);

    public void SurfaceCreated(ISurfaceHolder holder)
    {
        AndroidLog.Trace("Surface created");
    }

    public void SurfaceChanged(ISurfaceHolder holder, global::Android.Graphics.Format format, int width, int height)
    {
        if (_surfaceView == null || _window == null || _controls == null)
        {
            return;
        }
        if (_nativeWindow == 0)
        {
            _nativeWindow = ANativeWindow_fromSurface(global::Android.Runtime.JNIEnv.Handle, holder.Surface!.Handle);
            if (_game != null)
            {
                // Back from the background on a new surface: the renderer moves onto it before its next frame.
                ManaWebGpuNativeHost.SurfaceGeneration++;
            }
        }
        // Drawn at most at 2x: a phone's 3x screen is over twice the pixels to shade, for detail nobody sees at arm's
        // length. The compositor scales the smaller buffer up.
        var scale = Math.Min(2.0f, _density);
        var points = new Vector2D<int>(Math.Max(1, (int)MathF.Round(_surfaceView.Width / _density)), Math.Max(1, (int)MathF.Round(_surfaceView.Height / _density)));
        var pixels = new Vector2D<int>(Math.Max(1, (int)MathF.Round(points.X * scale)), Math.Max(1, (int)MathF.Round(points.Y * scale)));
        if (width != pixels.X || height != pixels.Y)
        {
            // Comes back here with the buffer at that size.
            holder.SetFixedSize(pixels.X, pixels.Y);
            return;
        }
        _window.SetSize(points, pixels);
        _window.SetPaused(false);
        if (_game == null)
        {
            StartGame();
        }
    }

    public void SurfaceDestroyed(ISurfaceHolder holder)
    {
        AndroidLog.Trace("Surface destroyed");
        _window?.SetPaused(true);
        if (_nativeWindow != 0)
        {
            ANativeWindow_release(_nativeWindow);
            _nativeWindow = 0;
        }
    }

    protected override void OnPause()
    {
        base.OnPause();
        _controls?.Reset();
        _tilt?.Stop();
        _window?.SetPaused(true);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _tilt?.Start();
        if (_game != null && _surfaceView?.Holder?.Surface?.IsValid == true)
        {
            _window?.SetPaused(false);
        }
    }

    private void StartGame()
    {
        if (_window == null || _controls == null)
        {
            return;
        }
        AndroidLog.Trace($"Starting the game at {_window.Size.X} x {_window.Size.Y} points, {_window.FramebufferSize.X} x {_window.FramebufferSize.Y} pixels");
        try
        {
            ManaWebGpuNativeHost.Current = new AndroidWebGpuHost(_window, _input, () => _nativeWindow);
            var controls = _controls;
            // An app of one game opens on its start level; the app of every game on the start screen.
            _game = new VoxelPlayGameMode(Mana.Code.GameModes.ManaGameApp.StartLevel, ManaGraphicsBackendKind.WebGpu)
            {
                OffersLevelSelect = true,
                MenuMusic = "Assets/Audio/Music/Monkeys Spinning Monkeys.wav",
                SafeArea = () => _insets,
                // The controls explain themselves on screen: no hint bar.
                ControlsHint = string.Empty,
                CommandFilePath = CommandScript(),
                ControlsBar = () => controls.BarHeight,
            };
            var game = _game;
            controls.GameControls = () => !game.IsLevelSelectOpen && !game.IsPaused && !game.IsLoading;
            controls.Scheme = () => game.TouchControls;
            controls.Action = () => game.TouchAction;
            // Looked for twice a second, not every frame: it walks the level.
            var frames = 0;
            var level = (Bow: false, SideOn: false);
            controls.ShowsShoot = () =>
            {
                if (frames++ % 30 == 0)
                {
                    level = (Has<ManaEditor.Code.Gameplay.Course.BowComponent>(game), Has<Mana.Code.Components.ManaPlatformer2DComponent>(game));
                }
                return level.Bow;
            };
            controls.SideOn = () => level.SideOn;
            _window.Render += _ => controls.Refresh();
            var memoryClock = System.Diagnostics.Stopwatch.StartNew();
            _window.Render += _ =>
            {
                if (memoryClock.Elapsed.TotalSeconds < 10)
                {
                    return;
                }
                memoryClock.Restart();
                AndroidLog.Trace($"[Memory] {AndroidLog.MemoryReport()}");
            };
            _game.RunWebGpu(null);
            AndroidLog.Trace("Game running");
        }
        catch (Exception ex)
        {
            AndroidLog.Trace($"The game failed to start: {ex}");
            ShowFailure(ex);
        }
    }

    /// <summary>Whether the open level has a script of this kind anywhere (a bow, a side-on player).</summary>
    private static bool Has<T>(VoxelPlayGameMode game)
    {
        if (game.IsLevelSelectOpen || game.IsLoading || game.Context?.World is not { } world)
        {
            return false;
        }
        lock (world.SceneLock)
        {
            return world.Scenes.Any(scene => scene.Children.Any(Holds));
        }

        static bool Holds(Mana.Code.Nodes.ManaSceneNode node) =>
            node.Components.Any(component => component is T) || node.Children.Any(Holds);
    }

    /// <summary>
    /// commands.json in the app's shared files folder (adb push), when one is there, drives the game as --command-file
    /// does on desktop: @@DOCUMENTS@@ in it becomes that folder, so screenshots land where adb pull finds them. Once only.
    /// </summary>
    private string? CommandScript()
    {
        var folder = GetExternalFilesDir(null)?.AbsolutePath;
        if (folder == null)
        {
            return null;
        }
        var script = Path.Combine(folder, "commands.json");
        if (!File.Exists(script))
        {
            return null;
        }
        var expanded = Path.Combine(folder, "commands.run.json");
        File.WriteAllText(expanded, File.ReadAllText(script).Replace("@@DOCUMENTS@@", folder));
        File.Delete(script);
        AndroidLog.Trace($"Running the command script {script}");
        return expanded;
    }

    private void ShowFailure(Exception ex)
    {
        var text = new TextView(this) { Text = $"Mana could not start:\n\n{ex}" };
        text.SetTextColor(global::Android.Graphics.Color.White);
        text.SetPadding(48, 96, 48, 48);
        SetContentView(text);
    }

    protected override void OnDestroy()
    {
        if (_nativeWindow != 0)
        {
            ANativeWindow_release(_nativeWindow);
            _nativeWindow = 0;
        }
        base.OnDestroy();
    }
}

/// <summary>wgpu-native from the apk's own lib folder, presenting into the SurfaceView's native window.</summary>
public sealed unsafe class AndroidWebGpuHost : IManaWebGpuNativeHost
{
    private readonly Func<nint> _nativeWindow;

    public AndroidWebGpuHost(IWindow window, IInputContext input, Func<nint> nativeWindow)
    {
        Window = window;
        Input = input;
        _nativeWindow = nativeWindow;
    }

    public IWindow Window { get; }
    public IInputContext Input { get; }

    public WebGPU CreateApi()
    {
        WgpuNative.UseLibrary("libwgpu_native.so");
        return WebGPU.GetApi();
    }

    public ManaGraphics.Code.Graphics.Bindings.Surface* CreateSurface(WebGPU api, Instance* instance)
    {
        var android = new SurfaceSourceAndroidNativeWindow
        {
            Chain = new ChainedStruct { SType = SType.SurfaceSourceAndroidNativeWindow },
            Window = (void*)_nativeWindow(),
        };
        var descriptor = new SurfaceDescriptor { NextInChain = &android.Chain };
        return api.InstanceCreateSurface(instance, &descriptor);
    }
}
