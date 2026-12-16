using Silk.NET.Core.Contexts;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace ManaEditor.Android;

/// <summary>
/// The game's surface as a Silk.NET window, as IosWindow is on the iPhone: the engine reads its sizes and subscribes to
/// Load/Update/Render. Run fires Load and returns -- Android owns the main loop -- and Choreographer drives the frames
/// on the UI thread, one per display refresh, held to about 60 a second.
/// </summary>
public sealed class AndroidWindow : IWindow
{
    // Choreographer calls a Java object; the window itself stays a plain one.
    private sealed class FrameCallback : Java.Lang.Object, global::Android.Views.Choreographer.IFrameCallback
    {
        private readonly AndroidWindow _window;

        public FrameCallback(AndroidWindow window)
        {
            _window = window;
        }

        public void DoFrame(long frameTimeNanos) => _window.DoFrame(frameTimeNanos);
    }

    private readonly FrameCallback _callback;
    private readonly AndroidInput _input;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private Vector2D<int> _size = new(1, 1);
    private Vector2D<int> _framebufferSize = new(1, 1);
    private bool _loaded;
    private bool _paused;
    private bool _posted;
    private long _lastFrameNanos;
    private long _frames;

    public AndroidWindow(AndroidInput input)
    {
        _input = input;
        _callback = new FrameCallback(this);
    }

    /// <summary>The view's size in density-independent points and the surface's in pixels; the activity calls it on layout.</summary>
    public void SetSize(Vector2D<int> size, Vector2D<int> framebuffer)
    {
        if (size == _size && framebuffer == _framebufferSize)
        {
            return;
        }
        _size = size;
        _framebufferSize = framebuffer;
        if (_loaded)
        {
            Resize?.Invoke(_size);
            FramebufferResize?.Invoke(_framebufferSize);
        }
    }

    private void DoFrame(long frameTimeNanos)
    {
        _posted = false;
        if (IsClosing || _paused)
        {
            return;
        }
        Post();
        // A 120 Hz panel calls every 8 ms: skip a refresh rather than draw twice as many frames for the battery.
        var gap = frameTimeNanos - _lastFrameNanos;
        if (_lastFrameNanos != 0 && gap < 14_000_000)
        {
            return;
        }
        if (_frames++ == 0)
        {
            AndroidLog.Trace("First frame");
        }
        double delta = gap / 1e9;
        if (_lastFrameNanos == 0 || delta > 0.25)
        {
            delta = 1.0 / 60.0;
        }
        _lastFrameNanos = frameTimeNanos;
        Update?.Invoke(delta);
        Render?.Invoke(delta);
        _input.EndFrame();
    }

    private void Post()
    {
        if (_posted)
        {
            return;
        }
        _posted = true;
        global::Android.Views.Choreographer.Instance!.PostFrameCallback(_callback);
    }

    /// <summary>Stops drawing while the app is in the background or its surface is gone.</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        _lastFrameNanos = 0;
        if (!paused && _loaded)
        {
            Post();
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
        Post();
    }

    // ----- IView -----
    public nint Handle => 0;
    public bool IsClosing { get; set; }
    public double Time => _clock.Elapsed.TotalSeconds;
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

    // The game's Quit just stops the frames; the activity stays until the player leaves it.
    public void Close()
    {
        if (IsClosing)
        {
            return;
        }
        AndroidLog.Trace("The game closed its window");
        IsClosing = true;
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
    public string WindowClass => "ManaEditor.Android";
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
    public IWindow CreateWindow(WindowOptions opts) => throw new NotSupportedException("An Android app has one surface.");
    public IGLContext? GLContext => null;
    public IVkSurface? VkSurface => null;
    public INativeWindow? Native => null;

    public void Dispose()
    {
        IsClosing = true;
    }
}
