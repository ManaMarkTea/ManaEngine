using System.Numerics;
using global::Android.Content;
using global::Android.Graphics;
using global::Android.Views;
using Mana.Code.GameModes;
using Mana.Code.Input;
using Silk.NET.Input;

namespace ManaEditor.Android;

/// <summary>
/// On-screen controls as a gamepad (letters, never words), the Android twin of the iPhone's view: a thumbstick on the
/// bar under the picture holding W/A/S/D, an A/B/X/Y diamond (A jump, B run, Y camera, X the mode's context key or the
/// bow), RT gas and LT brake when driving, swipes for the runner, or nothing at all for a mode with controls of its own
/// (fingers go to <see cref="ManaTouchInput.Shared"/>); over the game a drag looks round and a tap clicks.
/// Sizes are in density-independent points, as the engine's UI is.
/// </summary>
public sealed class TouchControlsView : View
{
    private const float StickRadius = 60;
    private const float TapSlop = 10;
    private const float SwipeDistance = 26;
    private const float BarContent = 124;
    // ManaUI scrolls 48 points a wheel notch (ScrollViewer.WheelStep).
    private const float PointsPerNotch = 48.0f;

    private readonly AndroidInput _input;
    private readonly float _density;
    private readonly Dictionary<int, Finger> _fingers = new();
    private readonly TouchButton[] _buttons;
    private readonly Paint _fill = new(PaintFlags.AntiAlias) { };
    private readonly Paint _stroke = new(PaintFlags.AntiAlias) { };
    private readonly Paint _text = new(PaintFlags.AntiAlias) { TextAlign = Paint.Align.Center };
    private string _shown = string.Empty;
    private bool _stickShown;
    private Vector2 _stickCentre;
    private Vector2 _stickKnob;
    private Vector2 _stickHome;

    /// <summary>The screen's edges the system keeps (cutout, gesture bar), in points.</summary>
    public ManaUI.Thickness Insets
    {
        get => _insets;
        set
        {
            _insets = value;
            Layout();
        }
    }

    private ManaUI.Thickness _insets;

    /// <summary>False while a menu is up: the stick and buttons hide, a tap clicks and a drag scrolls.</summary>
    public Func<bool> GameControls { get; set; } = () => true;

    public Func<ManaTouchControls> Scheme { get; set; } = () => ManaTouchControls.Stick;

    /// <summary>The key a mode offers on its context button now (X), or null.</summary>
    public Func<ManaTouchAction?> Action { get; set; } = () => null;

    /// <summary>The player has a bow: X shoots, when no mode offers it another key.</summary>
    public Func<bool> ShowsShoot { get; set; } = () => false;

    /// <summary>A side-on level: the camera is fixed, so Y (which orbits it) is hidden.</summary>
    public Func<bool> SideOn { get; set; } = () => false;

    public bool ShowsBar => GameControls() && !Bare;

    /// <summary>How much of the bottom the controls take, in points: the game draws its bar there and its picture above.</summary>
    public float BarHeight
    {
        get
        {
            if (!ShowsBar)
            {
                return 0;
            }
            return BarContent + (float)Insets.Bottom;
        }
    }

    private float WidthPoints => Width / _density;
    private float HeightPoints => Height / _density;
    private float BarTop => HeightPoints - BarContent - (float)Insets.Bottom;
    private bool Swiping => Scheme() == ManaTouchControls.Swipe;
    private bool Handing => Scheme() == ManaTouchControls.Fingers;
    // Nothing of ours on screen: swipes, or the mode's own controls.
    private bool Bare => Swiping || Handing;
    private Vector2 Share(Vector2 at) => new(at.X / MathF.Max(1, WidthPoints), at.Y / MathF.Max(1, HeightPoints));

    private sealed class Finger
    {
        public required string Kind;
        public Vector2 Start;
        public long StartTime;
        public bool Moved;
        public TouchButton? Button;
        public Vector2 Last;
    }

    /// <summary>A gamepad button with a colour of its own that fills and sinks while held; its key follows the scheme.</summary>
    private sealed class TouchButton
    {
        public required string Name { get; init; }
        public required Color Color { get; init; }
        public Key? Key;
        public bool Hidden = true;
        public RectF Frame = new();
        public int Holds;
        public bool Toggle;
        public bool Latched;
        public bool Lit;
        public bool Sunk;
    }

    public TouchControlsView(Context context, AndroidInput input) : base(context)
    {
        _input = input;
        _density = context.Resources!.DisplayMetrics!.Density;
        _buttons = new[]
        {
            new TouchButton { Name = "A", Color = Color.Rgb(89, 217, 107) },
            new TouchButton { Name = "B", Color = Color.Rgb(255, 97, 84) },
            new TouchButton { Name = "X", Color = Color.Rgb(89, 153, 255) },
            new TouchButton { Name = "Y", Color = Color.Rgb(255, 209, 77) },
            new TouchButton { Name = "RT", Color = Color.Rgb(217, 217, 217) },
            new TouchButton { Name = "LT", Color = Color.Rgb(217, 217, 217) },
        };
    }

    private void Layout()
    {
        var middle = BarTop + BarContent / 2;
        // In from the edge, so a thumb has room to push left as well as right.
        _stickHome = new Vector2(StickMinimumX + 28, middle);
        var right = WidthPoints - (float)Insets.Right;
        if (Scheme() == ManaTouchControls.Drive)
        {
            // A phone held upright has no room for triggers beside a diamond: RT at the edge under the thumb, LT
            // inside it, and the handbrake (A) and reset (Y) small, stacked inside those -- all on the right half.
            var gas = right - 52;
            var brake = gas - 78;
            var stack = brake - 66;
            Place(_buttons[4], gas, middle, 68, 84);
            Place(_buttons[5], brake, middle, 68, 84);
            Place(_buttons[0], stack, middle + 26, 44, 44);
            Place(_buttons[3], stack, middle - 26, 44, 44);
            Place(_buttons[1], -100, -100, 0, 0);
            Place(_buttons[2], -100, -100, 0, 0);
            return;
        }
        // The diamond at the bar's right, as on a pad: A at the bottom under the thumb, Y at the top, X left, B right.
        const float size = 48;
        const float step = 40;
        var centre = right - 22 - size / 2 - step;
        Place(_buttons[0], centre, middle + step, size, size);
        Place(_buttons[1], centre + step, middle, size, size);
        Place(_buttons[2], centre - step, middle, size, size);
        Place(_buttons[3], centre, middle - step, size, size);
        // The triggers left of the diamond (the twin-stick modes), RT nearer the thumb.
        Place(_buttons[4], centre - step - size / 2 - 52, middle, 68, 84);
        Place(_buttons[5], centre - step - size / 2 - 132, middle, 68, 84);
    }

    // The stick's centre is never nearer the left edge than this: a thumb landing at the edge still has room to steer left.
    private float StickMinimumX => (float)Insets.Left + StickRadius + 12;

    private static void Place(TouchButton button, float x, float y, float width, float height)
    {
        button.Frame = new RectF(x - width / 2, y - height / 2, x + width / 2, y + height / 2);
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        Layout();
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null)
        {
            return false;
        }
        var action = e.ActionMasked;
        switch (action)
        {
            case MotionEventActions.Down:
            case MotionEventActions.PointerDown:
                Began(e.GetPointerId(e.ActionIndex), Point(e, e.ActionIndex), e.EventTime);
                break;
            case MotionEventActions.Move:
                for (var i = 0; i < e.PointerCount; i++)
                {
                    Moved(e.GetPointerId(i), Point(e, i));
                }
                break;
            case MotionEventActions.Up:
            case MotionEventActions.PointerUp:
                Ended(e.GetPointerId(e.ActionIndex), e.EventTime);
                break;
            case MotionEventActions.Cancel:
                for (var i = 0; i < e.PointerCount; i++)
                {
                    Ended(e.GetPointerId(i), 0);
                }
                break;
        }
        Invalidate();
        return true;
    }

    private Vector2 Point(MotionEvent e, int index) => new(e.GetX(index) / _density, e.GetY(index) / _density);

    private void Began(int id, Vector2 at, long time)
    {
        var finger = new Finger { Kind = "look", Start = at, Last = at, StartTime = time };
        if (!GameControls())
        {
            finger.Kind = "menu";
            if (_fingers.Values.Any(f => f.Kind == "menu"))
            {
                finger.Kind = "ignored";
            }
            if (finger.Kind == "menu")
            {
                _input.Mouse.Move(at);
            }
        }
        else if (Swiping)
        {
            finger.Kind = "swipe";
            _input.Mouse.Move(at);
        }
        else if (Handing)
        {
            finger.Kind = "finger";
            _input.Mouse.Move(at);
            ManaTouchInput.Shared.Begin(id, Share(at));
        }
        else if (ButtonAt(at) is { } button)
        {
            finger.Kind = "key";
            finger.Button = button;
            Press(button, true);
        }
        else if (at.Y >= BarTop - 12 && at.X < WidthPoints * 0.5f && !_fingers.Values.Any(f => f.Kind == "stick"))
        {
            finger.Kind = "stick";
            if (at.X < StickMinimumX)
            {
                // Landing at the edge already means left: the stick centres inside it, so the thumb reads as pushed.
                finger.Start = new Vector2(StickMinimumX, at.Y);
                MoveStick(finger, at);
            }
            else
            {
                ShowStick(at, at);
            }
        }
        else if (at.Y >= BarTop)
        {
            // The bar between the stick and the buttons: nothing there to touch.
            finger.Kind = "ignored";
        }
        else if (!_fingers.Values.Any(f => f.Kind == "look"))
        {
            _input.Mouse.Move(at);
        }
        else
        {
            finger.Kind = "ignored";
        }
        _fingers[id] = finger;
    }

    private void Moved(int id, Vector2 at)
    {
        if (!_fingers.TryGetValue(id, out var finger))
        {
            return;
        }
        switch (finger.Kind)
        {
            case "menu":
                if (!finger.Moved && Vector2.Distance(at, finger.Start) > TapSlop)
                {
                    finger.Moved = true;
                }
                if (finger.Moved)
                {
                    // Content follows the finger: dragging up scrolls down the list.
                    _input.Mouse.Wheel(0, (at.Y - finger.Last.Y) / PointsPerNotch);
                }
                finger.Last = at;
                break;
            case "swipe" when !finger.Moved && Vector2.Distance(at, finger.Start) > SwipeDistance:
                // One swipe a touch, as soon as it is one -- waiting for the finger to lift feels late.
                finger.Moved = true;
                var key = SwipeKey(at - finger.Start);
                _input.Keyboard.Set(key, true);
                _input.Keyboard.Set(key, false);
                ManaRumble.Play(ManaRumbleStrength.Tap);
                break;
            case "stick":
                MoveStick(finger, at);
                break;
            case "finger":
                if (!finger.Moved && Vector2.Distance(at, finger.Start) > TapSlop)
                {
                    finger.Moved = true;
                }
                ManaTouchInput.Shared.Move(id, Share(at));
                break;
            case "look":
                if (!finger.Moved && Vector2.Distance(at, finger.Start) > TapSlop)
                {
                    finger.Moved = true;
                    _input.Mouse.Down(MouseButton.Right);
                }
                _input.Mouse.Move(at);
                break;
        }
    }

    private static Key SwipeKey(Vector2 delta)
    {
        if (MathF.Abs(delta.X) > MathF.Abs(delta.Y))
        {
            if (delta.X < 0)
            {
                return Key.Left;
            }
            return Key.Right;
        }
        if (delta.Y < 0)
        {
            return Key.Up;
        }
        return Key.Down;
    }

    private void MoveStick(Finger finger, Vector2 at)
    {
        var offset = at - finger.Start;
        var length = offset.Length();
        if (length > StickRadius)
        {
            offset *= StickRadius / length;
        }
        ShowStick(finger.Start, finger.Start + offset);
        var threshold = StickRadius * 0.3f;
        _input.Keyboard.Set(Key.A, offset.X < -threshold);
        _input.Keyboard.Set(Key.D, offset.X > threshold);
        _input.Keyboard.Set(Key.W, offset.Y < -threshold);
        _input.Keyboard.Set(Key.S, offset.Y > threshold);
    }

    private void Ended(int id, long time)
    {
        if (!_fingers.Remove(id, out var finger))
        {
            return;
        }
        switch (finger.Kind)
        {
            case "menu":
            case "swipe":
                if (!finger.Moved)
                {
                    _input.Mouse.Down(MouseButton.Left);
                    _input.Mouse.Up(MouseButton.Left);
                }
                break;
            case "key" when finger.Button != null:
                Press(finger.Button, false);
                break;
            case "finger":
                ManaTouchInput.Shared.End(id);
                if (!finger.Moved && time - finger.StartTime < 400)
                {
                    // A tap is also a click, so the mode's own buttons work.
                    _input.Mouse.Down(MouseButton.Left);
                    _input.Mouse.Up(MouseButton.Left);
                }
                break;
            case "stick":
                foreach (var key in new[] { Key.W, Key.A, Key.S, Key.D })
                {
                    _input.Keyboard.Set(key, false);
                }
                _stickShown = false;
                break;
            case "look":
                if (finger.Moved)
                {
                    _input.Mouse.Up(MouseButton.Right);
                }
                else if (time - finger.StartTime < 400)
                {
                    // A tap: a click where it landed, for the HUD.
                    _input.Mouse.Down(MouseButton.Left);
                    _input.Mouse.Up(MouseButton.Left);
                }
                break;
        }
    }

    /// <summary>Holds a button's key, and shows it: filled, a little sunk, a tick under the thumb.</summary>
    private void Press(TouchButton button, bool down)
    {
        if (button.Key is not { } key)
        {
            return;
        }
        if (button.Toggle)
        {
            if (down)
            {
                button.Latched = !button.Latched;
                _input.Keyboard.Set(key, button.Latched);
                ManaRumble.Play(ManaRumbleStrength.Tap);
            }
            // Lit while on; sunk only under the thumb.
            button.Lit = button.Latched;
            button.Sunk = down;
            return;
        }
        var change = -1;
        if (down)
        {
            change = 1;
        }
        button.Holds = Math.Max(0, button.Holds + change);
        var held = button.Holds > 0;
        _input.Keyboard.Set(key, held);
        if (down)
        {
            ManaRumble.Play(ManaRumbleStrength.Tap);
        }
        button.Lit = held;
        button.Sunk = held;
    }

    /// <summary>Toggles off: leaving play (a menu, the app in the background) does not leave Run on.</summary>
    private void Unlatch()
    {
        foreach (var button in _buttons.Where(b => b.Latched))
        {
            button.Latched = false;
            if (button.Key is { } key)
            {
                _input.Keyboard.Set(key, false);
            }
            button.Lit = false;
            button.Sunk = false;
        }
    }

    /// <summary>Shows the scheme's controls, and hides them while a menu is up; the window calls it every frame.</summary>
    public void Refresh()
    {
        var game = GameControls();
        var buttons = game && !Bare;
        ManaTouchInput.Shared.Aspect = WidthPoints / MathF.Max(1, HeightPoints);
        var driving = Scheme() == ManaTouchControls.Drive;
        var shown = string.Empty;
        foreach (var button in _buttons)
        {
            var key = KeyFor(button.Name, driving);
            if (key != button.Key)
            {
                // Its key changed under a thumb (the context key came or went): let the old one go first.
                ReleaseButton(button);
                button.Key = key;
                button.Toggle = button.Name == "B" && !driving;
            }
            button.Hidden = !buttons || key == null;
            if (button.Hidden)
            {
                shown += "0";
            }
            else
            {
                shown += "1";
            }
        }
        if (!game && (_fingers.Values.Any(f => f.Kind is "stick" or "key" or "look" or "swipe" or "finger") || _buttons.Any(b => b.Latched)))
        {
            Reset();
        }
        // The scheme picks the layout too (driving moves the triggers).
        shown += Scheme().ToString();
        if (shown != _shown)
        {
            _shown = shown;
            Layout();
        }
        Invalidate();
    }

    /// <summary>What a pad button presses in this scheme, or null to hide it.</summary>
    private Key? KeyFor(string name, bool driving)
    {
        switch (name)
        {
            case "A":
                return Key.Space;
            case "B":
                // Run is a toggle: holding it down with a thumb that also wants Jump was the hard part of running.
                if (driving)
                {
                    return null;
                }
                return Key.ShiftLeft;
            case "X":
                if (Action() is { } action && ParseKey(action.KeyCode) is { } offered)
                {
                    return offered;
                }
                if (ShowsShoot() && !driving)
                {
                    return Key.F;
                }
                return null;
            case "Y":
                if (driving)
                {
                    return Key.R;
                }
                if (SideOn())
                {
                    return null;
                }
                return Key.C;
            case "RT":
                if (driving)
                {
                    return Key.W;
                }
                return null;
            case "LT":
                if (driving)
                {
                    return Key.S;
                }
                return null;
        }
        return null;
    }

    /// <summary>A browser key code ("KeyE", "Space", "Enter") as the keyboard's key.</summary>
    private static Key? ParseKey(string code)
    {
        var name = code;
        if (code.StartsWith("Key", StringComparison.Ordinal) && code.Length == 4)
        {
            name = code.Substring(3);
        }
        if (Enum.TryParse<Key>(name, out var key))
        {
            return key;
        }
        return null;
    }

    private void ReleaseButton(TouchButton button)
    {
        if (button.Key is { } key && (button.Holds > 0 || button.Latched))
        {
            _input.Keyboard.Set(key, false);
        }
        button.Holds = 0;
        button.Latched = false;
        button.Lit = false;
        button.Sunk = false;
        foreach (var finger in _fingers.Values.Where(f => f.Button == button))
        {
            finger.Button = null;
        }
    }

    /// <summary>Everything let go, when the app leaves the foreground with fingers down.</summary>
    public void Reset()
    {
        Unlatch();
        foreach (var finger in _fingers.Values.Where(f => f.Button != null))
        {
            finger.Button!.Holds = 1;
            Press(finger.Button, false);
        }
        _fingers.Clear();
        ManaTouchInput.Shared.Clear();
        _stickShown = false;
        _input.ReleaseAll();
    }

    private TouchButton? ButtonAt(Vector2 at)
    {
        foreach (var button in _buttons)
        {
            // A little larger than drawn: thumbs land near, not on.
            var frame = button.Frame;
            if (!button.Hidden && at.X >= frame.Left - 14 && at.X <= frame.Right + 14 && at.Y >= frame.Top - 14 && at.Y <= frame.Bottom + 14)
            {
                return button;
            }
        }
        return null;
    }

    private void ShowStick(Vector2 centre, Vector2 knob)
    {
        _stickCentre = centre;
        _stickKnob = knob;
        _stickShown = true;
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (!ShowsBar)
        {
            return;
        }
        canvas.Save();
        canvas.Scale(_density, _density);
        if (_stickShown)
        {
            Circle(canvas, _stickCentre, StickRadius, Color.Argb(31, 255, 255, 255), Color.Argb(115, 255, 255, 255));
            Circle(canvas, _stickKnob, 28, Color.Argb(217, 89, 191, 255), Color.White);
        }
        else
        {
            // Where the stick lives, while no thumb is on it.
            Circle(canvas, _stickHome, StickRadius * 0.75f, Color.Argb(13, 255, 255, 255), Color.Argb(64, 255, 255, 255));
        }
        foreach (var button in _buttons)
        {
            if (!button.Hidden)
            {
                DrawButton(canvas, button);
            }
        }
        canvas.Restore();
    }

    private void Circle(Canvas canvas, Vector2 centre, float radius, Color fill, Color stroke)
    {
        _fill.Color = fill;
        canvas.DrawCircle(centre.X, centre.Y, radius, _fill);
        _stroke.SetStyle(Paint.Style.Stroke);
        _stroke.StrokeWidth = 2.5f;
        _stroke.Color = stroke;
        canvas.DrawCircle(centre.X, centre.Y, radius, _stroke);
    }

    private void DrawButton(Canvas canvas, TouchButton button)
    {
        var frame = new RectF(button.Frame);
        if (button.Sunk)
        {
            var shrinkX = frame.Width() * 0.06f;
            var shrinkY = frame.Height() * 0.06f;
            frame.Inset(shrinkX, shrinkY);
        }
        var radius = 16f;
        if (Math.Abs(frame.Width() - frame.Height()) < 0.5f)
        {
            radius = frame.Width() / 2;
        }
        // Dark with a coloured ring and letter, as pad buttons are; filled with its colour while held or on.
        _fill.Color = Color.Argb(184, 26, 28, 36);
        if (button.Lit)
        {
            _fill.Color = Color.Argb(230, button.Color.R, button.Color.G, button.Color.B);
        }
        canvas.DrawRoundRect(frame, radius, radius, _fill);
        _stroke.SetStyle(Paint.Style.Stroke);
        _stroke.StrokeWidth = 2.5f;
        if (button.Lit && button.Toggle)
        {
            _stroke.StrokeWidth = 4f;
        }
        _stroke.Color = button.Color;
        if (button.Lit)
        {
            _stroke.Color = Color.White;
        }
        canvas.DrawRoundRect(frame, radius, radius, _stroke);
        _text.Color = button.Color;
        if (button.Lit)
        {
            _text.Color = Color.White;
        }
        _text.TextSize = 22;
        if (button.Name.Length > 1)
        {
            _text.TextSize = 17;
        }
        _text.SetTypeface(Typeface.Create(Typeface.Default, TypefaceStyle.Bold));
        var baseline = frame.CenterY() - (_text.Descent() + _text.Ascent()) / 2;
        canvas.DrawText(button.Name, frame.CenterX(), baseline, _text);
    }
}
