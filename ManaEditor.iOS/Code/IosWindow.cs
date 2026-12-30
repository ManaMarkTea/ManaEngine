using CoreAnimation;
using ManaCore.Graphics;
using ManaGraphics.Code.Graphics;
using Silk.NET.Core.Contexts;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace ManaEditor.iOS;

/// <summary>
/// The game's view as a Silk.NET window, as ManaBrowserWindow is for the web: the engine reads its sizes and
/// subscribes to Load/Update/Render. Run fires Load and returns -- UIKit owns the main loop -- and a CADisplayLink
/// drives the frames, at 60 Hz or what the game asks for (ProMotion could do 120; the battery prefers not).
/// </summary>
public sealed class IosWindow : IWindow
{
    private readonly UIView _view;
    private readonly IosInput _input;
    private CADisplayLink? _link;
    private double _lastTimestamp;
    private Vector2D<int> _size = new(1, 1);
    private Vector2D<int> _framebufferSize = new(1, 1);
    private bool _loaded;
    private long _frames;
    private int _frameRate;

    public IosWindow(UIView view, IosInput input)
    {
        _view = view;
        _input = input;
        RefreshSize();
    }

    /// <summary>The view's size in points, and in pixels at the screen's native scale; the view calls it on layout.</summary>
    public void RefreshSize()
    {
        // Every pixel of the screen for the UI, whose small text was blurred by anything less. The scene stays at 1.5x: a
        // 3x screen is four times the pixels to shade, for detail nobody sees at arm's length.
        var scale = (double)(_view.Window?.Screen.NativeScale ?? UIScreen.MainScreen.NativeScale);
        // MANA_SCREEN_SCALE=1.5 draws the UI with fewer too, to see what the full number costs.
        if (double.TryParse(Environment.GetEnvironmentVariable("MANA_SCREEN_SCALE"), out var limit) && limit > 0.0)
        {
            scale = Math.Min(scale, limit);
        }
        ManaSceneScale.Value = (float)Math.Min(1.0, 1.5 / scale);
        var size = new Vector2D<int>(Math.Max(1, (int)Math.Round(_view.Bounds.Width)), Math.Max(1, (int)Math.Round(_view.Bounds.Height)));
        var framebuffer = new Vector2D<int>(Math.Max(1, (int)Math.Round(_view.Bounds.Width * scale)), Math.Max(1, (int)Math.Round(_view.Bounds.Height * scale)));
        if (size == _size && framebuffer == _framebufferSize)
        {
            return;
        }
        _size = size;
        _framebufferSize = framebuffer;
        if (_view.Layer is CAMetalLayer layer)
        {
            layer.ContentsScale = (System.Runtime.InteropServices.NFloat)scale;
            // Frames are sRGB, as on desktop; said so, iOS converts them for the P3 panel instead of showing them raw.
            layer.ColorSpace ??= CoreGraphics.CGColorSpace.CreateSrgb();
        }
        if (_loaded)
        {
            Resize?.Invoke(_size);
            FramebufferResize?.Invoke(_framebufferSize);
        }
    }

    /// <summary>What the frames are held to, for the log: asked for, what the screen can do now, and why iOS may give less.</summary>
    public string FrameRateReport => $"asked for {_frameRate}, screen {UIScreen.MainScreen.MaximumFramesPerSecond} Hz, a refresh each {(_link?.Duration ?? 0) * 1000:0.0} ms, "
        + $"low power {NSProcessInfo.ProcessInfo.LowPowerModeEnabled}, heat {NSProcessInfo.ProcessInfo.ThermalState}";

    // At most 60, not ProMotion's 120, for the battery and the heat; a game may ask for fewer (ManaFrameRate).
    private void SetFrameRate()
    {
        _frameRate = ManaFrameRate.Phone;
        var rate = Math.Clamp(_frameRate, 30, 60);
        // The least is the rate itself: given room down to 30, iOS held the screen at 60 Hz and drew 40 as 30.
        var range = new CAFrameRateRange { Minimum = rate, Maximum = rate, Preferred = rate };
        // MANA_FRAME_RANGE=40,120,40 (least, most, wanted) tries another without a new build.
        var tried = (Environment.GetEnvironmentVariable("MANA_FRAME_RANGE") ?? "").Split(',');
        if (tried.Length == 3 && float.TryParse(tried[0], out var least) && float.TryParse(tried[1], out var most) && float.TryParse(tried[2], out var wanted))
        {
            range = new CAFrameRateRange { Minimum = least, Maximum = most, Preferred = wanted };
        }
        _link!.PreferredFrameRateRange = range;
    }

    private void Frame()
    {
        if (IsClosing || _link == null)
        {
            return;
        }
        if (_frameRate != ManaFrameRate.Phone)
        {
            SetFrameRate();
        }
        var now = _link.Timestamp;
        // The first frame, and one after the app comes back from the background, count as a normal frame, not the gap.
        if (_frames++ == 0)
        {
            AppDelegate.Trace("First frame");
        }
        var delta = _lastTimestamp == 0 || now - _lastTimestamp > 0.25 ? 1.0 / 60.0 : now - _lastTimestamp;
        _lastTimestamp = now;
        Update?.Invoke(delta);
        Render?.Invoke(delta);
        _input.EndFrame();
    }

    /// <summary>Stops drawing while the app is in the background, where Metal may not be used.</summary>
    public void SetPaused(bool paused)
    {
        if (_link != null)
        {
            _link.Paused = paused;
            _lastTimestamp = 0;
        }
    }

    public void Run(Action onFrame)
    {
        if (_loaded)
        {
            return;
        }
        _loaded = true;
        Load?.Invoke();
        _link = CADisplayLink.Create(Frame);
        SetFrameRate();
        _link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
    }

    // ----- IView -----
    public nint Handle => _view.Handle;
    public bool IsClosing { get; set; }
    public double Time => CAAnimation.CurrentMediaTime();
    public Vector2D<int> FramebufferSize => _framebufferSize;
    public bool IsInitialized => _loaded;

    public event Action<Vector2D<int>>? Resize;
    public event Action<Vector2D<int>>? FramebufferResize;
    public event Action? Closing;
    public event Action<bool>? FocusChanged { add { } remove { } }
    public event Action? Load;
    public event Action<double>? Update;
    public event Action<double>? Render;

    public void Initialize() { }
    public void DoRender() { }
    public void DoUpdate() { }
    public void DoEvents() { }
    public void ContinueEvents() { }
    public void Reset() { }
    public void Focus() { }

    // An iOS app is never closed by itself; the game's Quit just stops the frames.
    public void Close()
    {
        if (IsClosing)
        {
            return;
        }
        AppDelegate.Trace($"The game closed its window: {Environment.StackTrace}");
        IsClosing = true;
        _link?.Invalidate();
        _link = null;
        Closing?.Invoke();
    }

    public Vector2D<int> PointToClient(Vector2D<int> point) => point;
    public Vector2D<int> PointToScreen(Vector2D<int> point) => point;
    public Vector2D<int> PointToFramebuffer(Vector2D<int> point) => point;
    public object Invoke(Delegate d, params object[] args) => d.DynamicInvoke(args)!;

    // ----- IWindowProperties / IViewProperties -----
    public bool IsVisible { get; set; } = true;
    public Vector2D<int> Position { get; set; }
    public Vector2D<int> Size { get => _size; set { } }
    public string Title { get; set; } = string.Empty;
    public WindowState WindowState { get; set; } = WindowState.Fullscreen;
    public WindowBorder WindowBorder { get; set; } = WindowBorder.Hidden;
    public bool TransparentFramebuffer => false;
    public bool TopMost { get; set; }
    public IGLContext? SharedContext => null;
    public string WindowClass => "ManaEditor.iOS";
    public bool ShouldSwapAutomatically { get; set; }
    public bool IsEventDriven { get; set; }
    public bool IsContextControlDisabled { get; set; }
    public double FramesPerSecond { get; set; }
    public double UpdatesPerSecond { get; set; }
    public GraphicsAPI API { get; set; } = new(ContextAPI.None, new APIVersion(0, 0));
    public bool VSync { get; set; } = true;
    public VideoMode VideoMode => VideoMode.Default;
    public int? PreferredDepthBufferBits => null;
    public int? PreferredStencilBufferBits => null;
    public Vector4D<int>? PreferredBitDepth => null;
    public int? Samples => null;

    // ----- IWindow -----
    public IWindowHost? Parent => null;
    public IMonitor? Monitor { get; set; }
    public Rectangle<int> BorderSize => new(0, 0, 0, 0);
    public event Action<Vector2D<int>>? Move { add { } remove { } }
    public event Action<WindowState>? StateChanged { add { } remove { } }
    public event Action<string[]>? FileDrop { add { } remove { } }
    public void SetWindowIcon(ReadOnlySpan<Silk.NET.Core.RawImage> icons) { }
    public IWindow CreateWindow(WindowOptions opts) => throw new NotSupportedException("An iOS app has one view.");
    public IGLContext? GLContext => null;
    public IVkSurface? VkSurface => null;
    public INativeWindow? Native => null;

    public void Dispose()
    {
        _link?.Invalidate();
        _link = null;
    }
}
