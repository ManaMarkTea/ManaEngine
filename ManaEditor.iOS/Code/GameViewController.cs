using CoreAnimation;
using Mana.Code.GameModes;
using ManaCore.Graphics;
using ManaGraphics.Code.Graphics;
using Silk.NET.Input;
using ManaGraphics.Code.Graphics.Bindings;
using Silk.NET.Windowing;

namespace ManaEditor.iOS;

/// <summary>
/// The game, full screen: the engine's WebGPU renderer drawing into a Metal layer (wgpu-native on Metal), with the
/// touch controls over it (on a bar the game's UI draws for them, its picture fitted above). Runs the same <see cref="VoxelPlayGameMode"/> as <c>ManaEditor --play</c>.
/// </summary>
public sealed class GameViewController : UIViewController
{
    private readonly IosInput _input = new();
    private IosWindow? _window;
    private TouchControlsView? _controls;
    private IosTextEntry? _textEntry;
    private VoxelPlayGameMode? _game;
    private NSObject[] _observers = Array.Empty<NSObject>();
    private readonly MetalView _metal = new();
    private readonly IosTilt _tilt = new();

    public override bool PrefersStatusBarHidden() => true;
    public override bool PrefersHomeIndicatorAutoHidden => true;
    // The game's controls sit near the edges: a first swipe there shows the home bar rather than leaving the app.
    public override UIRectEdge PreferredScreenEdgesDeferringSystemGestures => UIRectEdge.All;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.Black;
        _metal.Frame = View.Bounds;
        View.AddSubview(_metal);
        _window = new IosWindow(_metal, _input);
        IosHaptics.Install(View);
        _controls = new TouchControlsView(_input) { Frame = View.Bounds, AutoresizingMask = UIViewAutoresizing.FlexibleDimensions };
        View.AddSubview(_controls);
        _textEntry = new IosTextEntry(_input);
        View.AddSubview(_textEntry);

        _observers = new[]
        {
            NSNotificationCenter.DefaultCenter.AddObserver(UIApplication.WillResignActiveNotification, _ =>
            {
                _controls.Reset();
                _tilt.Stop();
                _window.SetPaused(true);
            }),
            NSNotificationCenter.DefaultCenter.AddObserver(UIApplication.DidBecomeActiveNotification, _ =>
            {
                _tilt.Start();
                _window.SetPaused(false);
            }),
        };
        _tilt.Start();
        // A game is played with no taps for a while (tilt, a held pedal): the screen must not dim and lock mid-race.
        UIApplication.SharedApplication.IdleTimerDisabled = true;
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        PlaceGame();
        _window?.RefreshSize();
    }

    /// <summary>The game fills the screen, moved up while the keyboard would cover what is being typed in.</summary>
    private void PlaceGame()
    {
        if (View == null)
        {
            return;
        }
        var frame = View.Bounds;
        frame.Y -= _textEntry?.Lift ?? 0;
        _metal.Frame = frame;
        if (_controls != null)
        {
            _controls.Frame = frame;
        }
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        if (_game != null || _window == null)
        {
            return;
        }
        AppDelegate.Trace($"View appeared, {View!.Bounds.Width} x {View.Bounds.Height} points; starting the game");
        // Started once the view has its real size: the surface is configured from it.
        _window.RefreshSize();
        try
        {
            ManaWebGpuNativeHost.Current = new IosWebGpuHost(_window, _input, (CAMetalLayer)_metal.Layer);
            // Opens on the start screen of levels; the pause button in play goes back to it.
            // An app of one game opens on its start level; the app of every game on the start screen.
            _game = new VoxelPlayGameMode(Mana.Code.GameModes.ManaGameApp.StartLevel, ManaGraphicsBackendKind.WebGpu)
            {
                OffersLevelSelect = true,
                MenuMusic = "Assets/Audio/Music/Monkeys Spinning Monkeys.wav",
                // The screen's own, which stay as they are while the game is moved up for the keyboard.
                SafeArea = () => new ManaUI.Thickness((float)View.SafeAreaInsets.Left, (float)View.SafeAreaInsets.Top,
                    (float)View.SafeAreaInsets.Right, (float)View.SafeAreaInsets.Bottom),
                // The controls explain themselves on screen: no hint bar.
                ControlsHint = string.Empty,
                CommandFilePath = CommandScript(),
                ControlsBar = () => (float)(_controls?.BarHeight ?? 0),
            };
            var game = _game;
            _controls!.GameControls = () => !game.IsLevelSelectOpen && !game.IsPaused && !game.IsLoading;
            _controls.Scheme = () => game.TouchControls;
            _controls.Action = () => game.TouchAction;
            // Looked for twice a second, not every frame: it walks the level.
            var frames = 0;
            var level = (Bow: false, SideOn: false);
            _controls.ShowsShoot = () =>
            {
                if (frames++ % 30 == 0)
                {
                    level = (Has<ManaEditor.Code.Gameplay.Course.BowComponent>(game), Has<Mana.Code.Components.ManaPlatformer2DComponent>(game));
                }
                return level.Bow;
            };
            _controls.SideOn = () => level.SideOn;
            _window.Render += _ => _controls.Refresh();
            _textEntry!.Box = () =>
            {
                if (game.TypingIn is not { } box)
                {
                    return null;
                }
                var screen = _metal.Bounds;
                return new CoreGraphics.CGRect(box.X * screen.Width, box.Y * screen.Height, box.Width * screen.Width, box.Height * screen.Height);
            };
            _textEntry.Finished = game.StopTyping;
            _window.Render += _ =>
            {
                if (_textEntry.Refresh())
                {
                    UIView.Animate(0.2, PlaceGame);
                }
            };
            // The runtime's limits once, then the heap every 10 s: the phone's .NET ran out of memory well short of its RAM.
            foreach (var (name, value) in GC.GetConfigurationVariables().Where(pair => pair.Key.Contains("Heap") || pair.Key.Contains("Region")))
            {
                AppDelegate.Trace($"GC {name} = {value}");
            }
            var memoryClock = System.Diagnostics.Stopwatch.StartNew();
            var drawn = 0;
            _window.Render += _ =>
            {
                drawn++;
                if (memoryClock.Elapsed.TotalSeconds < 10)
                {
                    return;
                }
                AppDelegate.Trace($"[Frames] {drawn / memoryClock.Elapsed.TotalSeconds:0.0} a second at {_window.FramebufferSize.X}x{_window.FramebufferSize.Y}; {_window.FrameRateReport}");
                drawn = 0;
                memoryClock.Restart();
                AppDelegate.Trace($"[Memory] {AppDelegate.MemoryReport()}; {AppDelegate.AddressSpaceReport()}");
            };
            _game.RunWebGpu(null);
            AppDelegate.Trace("Game running");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ManaEditor.iOS] The game failed to start: {ex}");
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
    /// Documents/commands.json, when one has been put there (devicectl copy to), drives the game as --command-file
    /// does on desktop: @@DOCUMENTS@@ in it becomes the Documents folder, so screenshots land where they can be fetched.
    /// It runs on the next launch only, and is deleted as it starts.
    /// </summary>
    private static string? CommandScript()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var script = Path.Combine(documents, "commands.json");
        if (!File.Exists(script))
        {
            return null;
        }
        var expanded = Path.Combine(documents, "commands.run.json");
        File.WriteAllText(expanded, File.ReadAllText(script).Replace("@@DOCUMENTS@@", documents));
        // Once only: a script left behind would drive every launch after it (it once left the runner on autopilot).
        File.Delete(script);
        AppDelegate.Trace($"Running the command script {script}");
        return expanded;
    }

    private void ShowFailure(Exception ex)
    {
        var label = new UILabel
        {
            Text = $"Mana could not start:\n\n{ex}",
            TextColor = UIColor.White,
            Lines = 0,
            Frame = View!.Bounds.Inset(24, 48),
        };
        if (UIFont.GetMonospacedSystemFont(11, UIFontWeight.Regular) is { } mono)
        {
            label.Font = mono;
        }
        View.AddSubview(label);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var observer in _observers)
            {
                NSNotificationCenter.DefaultCenter.RemoveObserver(observer);
            }
        }
        base.Dispose(disposing);
    }

    /// <summary>A view whose layer is a CAMetalLayer, for wgpu to draw into.</summary>
    private sealed class MetalView : UIView
    {
        [Export("layerClass")]
        public static ObjCRuntime.Class GetLayerClass() => new(typeof(CAMetalLayer));
    }
}

/// <summary>wgpu-native from the app's own framework, presenting into the game view's Metal layer.</summary>
public sealed unsafe class IosWebGpuHost : IManaWebGpuNativeHost
{
    private readonly CAMetalLayer _layer;

    public IosWebGpuHost(IosWindow window, IosInput input, CAMetalLayer layer)
    {
        Window = window;
        Input = input;
        _layer = layer;
    }

    public IWindow Window { get; }
    public IInputContext Input { get; }

    // The framework is embedded and linked, so it is already loaded; the bindings' imports are routed to it by path.
    public WebGPU CreateApi()
    {
        WgpuNative.UseLibrary(Path.Combine(NSBundle.MainBundle.PrivateFrameworksPath!, "wgpu_native.framework", "wgpu_native"));
        return WebGPU.GetApi();
    }

    public Surface* CreateSurface(WebGPU api, Instance* instance)
    {
        var metal = new SurfaceSourceMetalLayer
        {
            Chain = new ChainedStruct { SType = SType.SurfaceSourceMetalLayer },
            Layer = (void*)_layer.Handle,
        };
        var descriptor = new SurfaceDescriptor { NextInChain = &metal.Chain };
        return api.InstanceCreateSurface(instance, &descriptor);
    }
}
