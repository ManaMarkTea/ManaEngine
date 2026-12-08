#if !MANA_BROWSER
using System.Numerics;
using Silk.NET.Input;

namespace ManaGraphics.Code.Graphics.Xr
{
    /// <summary>
    /// The desktop's input with the VR controllers pressing keys and mouse buttons on top: the engine polls held keys
    /// (the pawn, the fly camera, game modes), as the phone's touch controls rely on, so every game plays in VR
    /// unchanged. The real devices' events pass through with this context's devices as sender; virtual presses raise
    /// their own. Which control presses what is <see cref="ManaXrControllerKeys"/>.
    /// </summary>
    public sealed class ManaXrInputContext : IInputContext
    {
        private readonly IInputContext _inner;

        public ManaXrInputContext(IInputContext inner)
        {
            _inner = inner;
            var keyboards = new List<IKeyboard>();
            for (var i = 0; i < inner.Keyboards.Count; i++)
            {
                if (i == 0)
                {
                    Keyboard = new ManaXrKeyboard(inner.Keyboards[i]);
                    keyboards.Add(Keyboard);
                }
                else
                {
                    keyboards.Add(inner.Keyboards[i]);
                }
            }
            var mice = new List<IMouse>();
            for (var i = 0; i < inner.Mice.Count; i++)
            {
                if (i == 0)
                {
                    Mouse = new ManaXrMouse(inner.Mice[i]);
                    mice.Add(Mouse);
                }
                else
                {
                    mice.Add(inner.Mice[i]);
                }
            }
            Keyboards = keyboards;
            Mice = mice;
            Current = this;
        }

        /// <summary>The context the app runs on, for the renderer's VR code to press keys through.</summary>
        public static ManaXrInputContext? Current { get; private set; }

        public ManaXrKeyboard? Keyboard { get; }
        public ManaXrMouse? Mouse { get; }

        public nint Handle => _inner.Handle;
        public IReadOnlyList<IGamepad> Gamepads => _inner.Gamepads;
        public IReadOnlyList<IJoystick> Joysticks => _inner.Joysticks;
        public IReadOnlyList<IKeyboard> Keyboards { get; }
        public IReadOnlyList<IMouse> Mice { get; }
        public IReadOnlyList<IInputDevice> OtherDevices => _inner.OtherDevices;

        public event Action<IInputDevice, bool>? ConnectionChanged
        {
            add { _inner.ConnectionChanged += value; }
            remove { _inner.ConnectionChanged -= value; }
        }

        /// <summary>Lets go of every virtual key and button: VR stopped, or the controllers went away.</summary>
        public void ReleaseVirtual()
        {
            Keyboard?.ReleaseVirtual();
            Mouse?.ReleaseVirtual();
        }

        public void Dispose()
        {
            if (Current == this)
            {
                Current = null;
            }
            _inner.Dispose();
        }
    }

    public sealed class ManaXrKeyboard : IKeyboard
    {
        private readonly IKeyboard _inner;
        private readonly HashSet<Key> _virtual = new();

        public ManaXrKeyboard(IKeyboard inner)
        {
            _inner = inner;
            _inner.KeyDown += (_, key, code) => KeyDown?.Invoke(this, key, code);
            _inner.KeyUp += (_, key, code) => KeyUp?.Invoke(this, key, code);
            _inner.KeyChar += (_, character) => KeyChar?.Invoke(this, character);
        }

        public string Name => _inner.Name;
        public int Index => _inner.Index;
        public bool IsConnected => _inner.IsConnected;
        public IReadOnlyList<Key> SupportedKeys => _inner.SupportedKeys;

        public string ClipboardText
        {
            get { return _inner.ClipboardText; }
            set { _inner.ClipboardText = value; }
        }

        public event Action<IKeyboard, Key, int>? KeyDown;
        public event Action<IKeyboard, Key, int>? KeyUp;
        public event Action<IKeyboard, char>? KeyChar;

        public bool IsKeyPressed(Key key) => _inner.IsKeyPressed(key) || _virtual.Contains(key);
        public bool IsScancodePressed(int scancode) => _inner.IsScancodePressed(scancode);
        public void BeginInput() => _inner.BeginInput();
        public void EndInput() => _inner.EndInput();

        /// <summary>Holds or lets go of a key on the controllers' behalf, raising KeyDown/KeyUp on the change.</summary>
        public void SetVirtual(Key key, bool down)
        {
            if (down)
            {
                if (_virtual.Add(key) && !_inner.IsKeyPressed(key))
                {
                    KeyDown?.Invoke(this, key, 0);
                }
                return;
            }
            if (_virtual.Remove(key) && !_inner.IsKeyPressed(key))
            {
                KeyUp?.Invoke(this, key, 0);
            }
        }

        public void ReleaseVirtual()
        {
            foreach (var key in _virtual.ToArray())
            {
                SetVirtual(key, false);
            }
        }
    }

    public sealed class ManaXrMouse : IMouse
    {
        private readonly IMouse _inner;
        private readonly HashSet<MouseButton> _virtual = new();

        public ManaXrMouse(IMouse inner)
        {
            _inner = inner;
            _inner.MouseDown += (_, button) => MouseDown?.Invoke(this, button);
            _inner.MouseUp += (_, button) => MouseUp?.Invoke(this, button);
            _inner.Click += (_, button, position) => Click?.Invoke(this, button, position);
            _inner.DoubleClick += (_, button, position) => DoubleClick?.Invoke(this, button, position);
            _inner.MouseMove += (_, position) => MouseMove?.Invoke(this, position);
            _inner.Scroll += (_, wheel) => Scroll?.Invoke(this, wheel);
        }

        public string Name => _inner.Name;
        public int Index => _inner.Index;
        public bool IsConnected => _inner.IsConnected;
        public IReadOnlyList<MouseButton> SupportedButtons => _inner.SupportedButtons;
        public IReadOnlyList<ScrollWheel> ScrollWheels => _inner.ScrollWheels;
        public ICursor Cursor => _inner.Cursor;

        public Vector2 Position
        {
            get { return _inner.Position; }
            set { _inner.Position = value; }
        }

        public int DoubleClickTime
        {
            get { return _inner.DoubleClickTime; }
            set { _inner.DoubleClickTime = value; }
        }

        public int DoubleClickRange
        {
            get { return _inner.DoubleClickRange; }
            set { _inner.DoubleClickRange = value; }
        }

        public event Action<IMouse, MouseButton>? MouseDown;
        public event Action<IMouse, MouseButton>? MouseUp;
        public event Action<IMouse, MouseButton, Vector2>? Click;
        public event Action<IMouse, MouseButton, Vector2>? DoubleClick;
        public event Action<IMouse, Vector2>? MouseMove;
        public event Action<IMouse, ScrollWheel>? Scroll;

        public bool IsButtonPressed(MouseButton button) => _inner.IsButtonPressed(button) || _virtual.Contains(button);

        /// <summary>Holds or lets go of a button on the controllers' behalf, raising MouseDown/MouseUp on the change.</summary>
        public void SetVirtual(MouseButton button, bool down)
        {
            if (down)
            {
                if (_virtual.Add(button) && !_inner.IsButtonPressed(button))
                {
                    MouseDown?.Invoke(this, button);
                }
                return;
            }
            if (_virtual.Remove(button) && !_inner.IsButtonPressed(button))
            {
                MouseUp?.Invoke(this, button);
            }
        }

        public void ReleaseVirtual()
        {
            foreach (var button in _virtual.ToArray())
            {
                SetVirtual(button, false);
            }
        }
    }
}
#endif
