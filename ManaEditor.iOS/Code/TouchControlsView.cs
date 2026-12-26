using System.Numerics;
using CoreAnimation;
using CoreGraphics;
using Mana.Code.GameModes;
using Mana.Code.Input;
using Silk.NET.Input;

namespace ManaEditor.iOS;

/// <summary>
/// On-screen controls over the game, drawn as a gamepad (letters, never words), in the scheme the level's modes choose
/// (<see cref="ManaTouchControls"/>):
/// <list type="bullet">
/// <item>Stick: along the bottom, on the bar the game's UI draws for them (<see cref="BarHeight"/>), a thumbstick
/// wherever a thumb lands on its left that holds W/A/S/D and an A/B/X/Y diamond on its right (A jump, B run, Y camera,
/// X the mode's context key or the bow); over the game, a drag holds the right mouse button to look round.</item>
/// <item>Drive: the same, with RT gas and LT brake beside the diamond, A the handbrake and Y reset.</item>
/// <item>Swipe (the runner): nothing on screen; a swipe left, right, up or down taps that arrow key.</item>
/// <item>Fingers: nothing on screen; every finger goes to <see cref="ManaTouchInput.Shared"/> for the mode's own controls.</item>
/// </list>
/// In both, a finger that barely moves is a tap that clicks (the HUD's buttons), and while a menu is up a drag scrolls.
/// </summary>
public sealed class TouchControlsView : UIView
{
    private const float StickRadius = 60;
    private const float TapSlop = 10;
    private const float SwipeDistance = 26;

    private readonly IosInput _input;
    private readonly Dictionary<IntPtr, Finger> _fingers = new();
    private readonly CAShapeLayer _stickBase = Circle(StickRadius, UIColor.FromWhiteAlpha(1, 0.12f), UIColor.FromWhiteAlpha(1, 0.45f));
    private readonly CAShapeLayer _stickKnob = Circle(28, UIColor.FromRGBA(0.35f, 0.75f, 1.0f, 0.85f), UIColor.White);
    private readonly TouchButton[] _buttons;
    // Where the stick lives, while no thumb is on it.
    private readonly CAShapeLayer _stickHome = Circle(StickRadius * 0.75f, UIColor.FromWhiteAlpha(1, 0.05f), UIColor.FromWhiteAlpha(1, 0.25f));
    private string _shown = string.Empty;

    // The bar's own height, above the home indicator's strip.
    private const float BarContent = 124;

    /// <summary>
    /// False while a menu is up (the start screen, the pause panel): the stick and buttons hide, a tap clicks and a
    /// drag scrolls, as a finger does on any list.
    /// </summary>
    public Func<bool> GameControls { get; set; } = () => true;

    /// <summary>Which controls the level's modes want: the stick and buttons, or swipes.</summary>
    public Func<ManaTouchControls> Scheme { get; set; } = () => ManaTouchControls.Stick;

    /// <summary>The key a mode offers on its context button now (X), or null.</summary>
    public Func<ManaTouchAction?> Action { get; set; } = () => null;

    /// <summary>The player has a bow: X shoots, when no mode offers it another key.</summary>
    public Func<bool> ShowsShoot { get; set; } = () => false;

    /// <summary>A side-on level: the camera is fixed, so the Cam button (which orbits it) is hidden.</summary>
    public Func<bool> SideOn { get; set; } = () => false;

    /// <summary>The bar is up: in play, with the stick and buttons (swipes and menus have the whole screen).</summary>
    public bool ShowsBar => GameControls() && !Bare;

    /// <summary>How much of the bottom the controls take, in points: the game draws its bar there and its picture above.</summary>
    public nfloat BarHeight => ShowsBar ? BarContent + SafeAreaInsets.Bottom : 0;

    private nfloat BarTop => Bounds.Height - BarContent - SafeAreaInsets.Bottom;

    // ManaUI scrolls 48 points a wheel notch (ScrollViewer.WheelStep).
    private const float PointsPerNotch = 48.0f;

    private sealed class Finger
    {
        public required string Kind;
        public CGPoint Start;
        public double StartTime;
        public bool Moved;
        public TouchButton? Button;
        public CGPoint Last;
    }

    /// <summary>A gamepad button with a colour of its own that fills and sinks while held; its key follows the scheme.</summary>
    private sealed class TouchButton
    {
        public required string Name { get; init; }
        public Key? Key;
        public required UIView View { get; init; }
        public required UIColor Color { get; init; }
        public int Holds;
        /// <summary>A tap turns it on and the next off (Run), rather than holding it only while pressed.</summary>
        public bool Toggle;
        public bool Latched;
    }

    public TouchControlsView(IosInput input)
    {
        _input = input;
        MultipleTouchEnabled = true;
        BackgroundColor = UIColor.Clear;
        Layer.AddSublayer(_stickHome);
        _stickBase.Hidden = true;
        _stickKnob.Hidden = true;
        Layer.AddSublayer(_stickBase);
        Layer.AddSublayer(_stickKnob);
        _buttons = new[]
        {
            MakeButton("A", UIColor.FromRGB(0.35f, 0.85f, 0.42f)),
            MakeButton("B", UIColor.FromRGB(1.0f, 0.38f, 0.33f)),
            MakeButton("X", UIColor.FromRGB(0.35f, 0.6f, 1.0f)),
            MakeButton("Y", UIColor.FromRGB(1.0f, 0.82f, 0.3f)),
            MakeButton("RT", UIColor.FromWhiteAlpha(0.85f, 1)),
            MakeButton("LT", UIColor.FromWhiteAlpha(0.85f, 1)),
        };
        foreach (var button in _buttons)
        {
            AddSubview(button.View);
        }
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        var insets = SafeAreaInsets;
        var middle = BarTop + BarContent / 2;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        // In from the edge, so a thumb has room to push left as well as right.
        _stickHome.Position = new CGPoint(StickMinimumX + 28, middle);
        CATransaction.Commit();
        var right = Bounds.Width - insets.Right;
        if (Scheme() == ManaTouchControls.Drive)
        {
            // A phone held upright has no room for triggers beside a diamond: RT at the edge under the thumb, LT
            // inside it, and the handbrake (A) and reset (Y) small, stacked inside those -- all on the right half.
            var gas = right - 52;
            var brake = gas - 78;
            var stack = brake - 66;
            Place(_buttons[4].View, gas, middle, 68, 84);
            Place(_buttons[5].View, brake, middle, 68, 84);
            Place(_buttons[0].View, stack, middle + 26, 44, 44);
            Place(_buttons[3].View, stack, middle - 26, 44, 44);
            return;
        }
        // The diamond at the bar's right, as on a pad: A at the bottom under the thumb, Y at the top, X left, B right.
        const float size = 48;
        const float step = 40;
        var centre = right - 22 - size / 2 - step;
        Place(_buttons[0].View, centre, middle + step, size, size);
        Place(_buttons[1].View, centre + step, middle, size, size);
        Place(_buttons[2].View, centre - step, middle, size, size);
        Place(_buttons[3].View, centre, middle - step, size, size);
        // The triggers left of the diamond (the twin-stick modes), RT nearer the thumb.
        Place(_buttons[4].View, centre - step - size / 2 - 52, middle, 68, 84);
        Place(_buttons[5].View, centre - step - size / 2 - 132, middle, 68, 84);
    }

    // The stick's centre is never nearer the left edge than this: a thumb landing at the edge still has room to steer left.
    private nfloat StickMinimumX => SafeAreaInsets.Left + StickRadius + 12;

    private static void Place(UIView view, nfloat x, nfloat y, nfloat width, nfloat height)
    {
        view.Transform = CGAffineTransform.MakeIdentity();
        view.Frame = new CGRect(x - width / 2, y - height / 2, width, height);
        if (width == height)
        {
            view.Layer.CornerRadius = width / 2;
        }
        else
        {
            view.Layer.CornerRadius = 16;
        }
    }

    private bool Swiping => Scheme() == ManaTouchControls.Swipe;

    private bool Handing => Scheme() == ManaTouchControls.Fingers;

    // Nothing of ours on screen: swipes, or the mode's own controls.
    private bool Bare => Swiping || Handing;

    private CGPoint Share(CGPoint at) => new((double)at.X / Math.Max(1.0, (double)Bounds.Width), (double)at.Y / Math.Max(1.0, (double)Bounds.Height));

    public override void TouchesBegan(NSSet touches, UIEvent? evt)
    {
        foreach (UITouch touch in touches)
        {
            var at = touch.LocationInView(this);
            var finger = new Finger { Kind = "look", Start = at, Last = at, StartTime = touch.Timestamp };
            if (!GameControls())
            {
                finger.Kind = _fingers.Values.Any(f => f.Kind == "menu") ? "ignored" : "menu";
                if (finger.Kind == "menu")
                {
                    _input.Mouse.Move(ToVector(at));
                }
            }
            else if (Swiping)
            {
                finger.Kind = "swipe";
                _input.Mouse.Move(ToVector(at));
            }
            else if (Handing)
            {
                finger.Kind = "finger";
                _input.Mouse.Move(ToVector(at));
                ManaTouchInput.Shared.Begin(FingerId(touch), ToVector(Share(at)));
            }
            else if (ButtonAt(at) is { } button)
            {
                finger.Kind = "key";
                finger.Button = button;
                Press(button, true);
            }
            else if (at.Y >= BarTop - 12 && at.X < Bounds.Width * 0.5 && !_fingers.Values.Any(f => f.Kind == "stick"))
            {
                finger.Kind = "stick";
                if (at.X < StickMinimumX)
                {
                    // Landing at the edge already means left: the stick centres inside it, so the thumb reads as pushed.
                    finger.Start = new CGPoint(StickMinimumX, at.Y);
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
                _input.Mouse.Move(ToVector(at));
            }
            else
            {
                finger.Kind = "ignored";
            }
            _fingers[touch.Handle] = finger;
        }
    }

    public override void TouchesMoved(NSSet touches, UIEvent? evt)
    {
        foreach (UITouch touch in touches)
        {
            if (!_fingers.TryGetValue(touch.Handle, out var finger))
            {
                continue;
            }
            var at = touch.LocationInView(this);
            switch (finger.Kind)
            {
                case "menu":
                    if (!finger.Moved && Distance(at, finger.Start) > TapSlop)
                    {
                        finger.Moved = true;
                    }
                    if (finger.Moved)
                    {
                        // Content follows the finger: dragging up scrolls down the list.
                        _input.Mouse.Wheel(0, (float)(at.Y - finger.Last.Y) / PointsPerNotch);
                    }
                    finger.Last = at;
                    break;
                case "swipe" when !finger.Moved && Distance(at, finger.Start) > SwipeDistance:
                    // One swipe a touch, as soon as it is one -- waiting for the finger to lift feels late.
                    finger.Moved = true;
                    var dx = at.X - finger.Start.X;
                    var dy = at.Y - finger.Start.Y;
                    var key = Math.Abs(dx) > Math.Abs(dy) ? (dx < 0 ? Key.Left : Key.Right) : (dy < 0 ? Key.Up : Key.Down);
                    _input.Keyboard.Set(key, true);
                    _input.Keyboard.Set(key, false);
                    ManaRumble.Play(ManaRumbleStrength.Tap);
                    break;
                case "stick":
                    MoveStick(finger, at);
                    break;
                case "finger":
                    if (!finger.Moved && Distance(at, finger.Start) > TapSlop)
                    {
                        finger.Moved = true;
                    }
                    ManaTouchInput.Shared.Move(FingerId(touch), ToVector(Share(at)));
                    break;
                case "look":
                    if (!finger.Moved && Distance(at, finger.Start) > TapSlop)
                    {
                        finger.Moved = true;
                        _input.Mouse.Down(MouseButton.Right);
                    }
                    _input.Mouse.Move(ToVector(at));
                    break;
            }
        }
    }

    private void MoveStick(Finger finger, CGPoint at)
    {
        var dx = (float)(at.X - finger.Start.X);
        var dy = (float)(at.Y - finger.Start.Y);
        var length = MathF.Sqrt(dx * dx + dy * dy);
        if (length > StickRadius)
        {
            dx *= StickRadius / length;
            dy *= StickRadius / length;
        }
        ShowStick(finger.Start, new CGPoint(finger.Start.X + dx, finger.Start.Y + dy));
        var threshold = StickRadius * 0.3f;
        _input.Keyboard.Set(Key.A, dx < -threshold);
        _input.Keyboard.Set(Key.D, dx > threshold);
        _input.Keyboard.Set(Key.W, dy < -threshold);
        _input.Keyboard.Set(Key.S, dy > threshold);
    }

    public override void TouchesEnded(NSSet touches, UIEvent? evt) => End(touches);

    public override void TouchesCancelled(NSSet touches, UIEvent? evt) => End(touches);

    private void End(NSSet touches)
    {
        foreach (UITouch touch in touches)
        {
            if (!_fingers.Remove(touch.Handle, out var finger))
            {
                continue;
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
                    ManaTouchInput.Shared.End(FingerId(touch));
                    if (!finger.Moved && touch.Timestamp - finger.StartTime < 0.4)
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
                    _stickBase.Hidden = true;
                    _stickKnob.Hidden = true;
                    break;
                case "look":
                    if (finger.Moved)
                    {
                        _input.Mouse.Up(MouseButton.Right);
                    }
                    else if (touch.Timestamp - finger.StartTime < 0.4)
                    {
                        // A tap: a click where it landed, for the HUD.
                        _input.Mouse.Down(MouseButton.Left);
                        _input.Mouse.Up(MouseButton.Left);
                    }
                    break;
            }
        }
    }

    /// <summary>Holds a button's key, and shows it: brighter, a little sunk, a tick under the thumb.</summary>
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
            Show(button, button.Latched, down);
            return;
        }
        button.Holds = Math.Max(0, button.Holds + (down ? 1 : -1));
        var held = button.Holds > 0;
        _input.Keyboard.Set(key, held);
        if (down)
        {
            ManaRumble.Play(ManaRumbleStrength.Tap);
        }
        Show(button, held, held);
    }

    private static void Show(TouchButton button, bool lit, bool sunk)
    {
        UIView.Animate(sunk ? 0.06 : 0.14, () =>
        {
            button.View.Transform = sunk ? CGAffineTransform.MakeScale(0.88f, 0.88f) : CGAffineTransform.MakeIdentity();
            // Dark with a coloured ring and letter, as pad buttons are; filled with its colour while held or on.
            button.View.BackgroundColor = lit ? button.Color.ColorWithAlpha(0.9f) : UIColor.FromRGBA(0.1f, 0.11f, 0.14f, 0.72f);
            button.View.Layer.BorderColor = (lit ? UIColor.White : button.Color).CGColor;
            button.View.Layer.BorderWidth = lit && button.Toggle ? 4.0f : 2.5f;
        });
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
            Show(button, false, false);
        }
    }

    /// <summary>Shows the scheme's controls, and hides them while a menu is up; the window calls it every frame.</summary>
    public void Refresh()
    {
        var game = GameControls();
        var buttons = game && !Bare;
        ManaTouchInput.Shared.Aspect = (float)((double)Bounds.Width / Math.Max(1.0, (double)Bounds.Height));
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
            button.View.Hidden = !buttons || key == null;
            shown += button.View.Hidden ? "0" : "1";
        }
        // The scheme picks the layout too (driving moves the triggers).
        shown += Scheme().ToString();
        if (shown != _shown)
        {
            // A button came or went: the row closes up.
            _shown = shown;
            SetNeedsLayout();
        }
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _stickHome.Hidden = !buttons || _fingers.Values.Any(f => f.Kind == "stick");
        CATransaction.Commit();
        if (!game && (_fingers.Values.Any(f => f.Kind is "stick" or "key" or "look" or "swipe" or "finger") || _buttons.Any(b => b.Latched)))
        {
            Reset();
        }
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
                // The Bow's fire key: hold to draw, let go to loose (stick up aims high, as W does).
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
                // A side-on level's camera is fixed, so the camera button (which orbits it) is not there.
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
        foreach (var finger in _fingers.Values.Where(f => f.Button == button))
        {
            finger.Button = null;
        }
        Show(button, false, false);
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
        _stickBase.Hidden = true;
        _stickKnob.Hidden = true;
        _input.ReleaseAll();
    }

    private TouchButton? ButtonAt(CGPoint at)
    {
        foreach (var button in _buttons)
        {
            // A little larger than drawn: thumbs land near, not on. The frame is the unsunk one.
            if (!button.View.Hidden && button.View.Frame.Inset(-14, -14).Contains(at))
            {
                return button;
            }
        }
        return null;
    }

    private void ShowStick(CGPoint centre, CGPoint knob)
    {
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _stickBase.Position = centre;
        _stickKnob.Position = knob;
        _stickBase.Hidden = false;
        _stickKnob.Hidden = false;
        CATransaction.Commit();
    }

    // NativeHandle or IntPtr alike, as a number the shared touch state can key on.
    private static long FingerId(UITouch touch) => ((IntPtr)touch.Handle).ToInt64();

    private static Vector2 ToVector(CGPoint point) => new((float)point.X, (float)point.Y);

    private static double Distance(CGPoint a, CGPoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));


    private static CAShapeLayer Circle(float radius, UIColor fill, UIColor stroke) => new()
    {
        Path = UIBezierPath.FromOval(new CGRect(-radius, -radius, radius * 2, radius * 2)).CGPath,
        FillColor = fill.CGColor,
        StrokeColor = stroke.CGColor,
        LineWidth = 2.5f,
        ShadowColor = UIColor.Black.CGColor,
        ShadowOpacity = 0.3f,
        ShadowRadius = 6,
        ShadowOffset = new CGSize(0, 2),
    };

    private static TouchButton MakeButton(string label, UIColor color)
    {
        var view = new UIView
        {
            BackgroundColor = UIColor.FromRGBA(0.1f, 0.11f, 0.14f, 0.72f),
            UserInteractionEnabled = false,
        };
        view.Layer.BorderColor = color.CGColor;
        view.Layer.BorderWidth = 2.5f;
        view.Layer.ShadowColor = UIColor.Black.CGColor;
        view.Layer.ShadowOpacity = 0.35f;
        view.Layer.ShadowRadius = 6;
        view.Layer.ShadowOffset = new CGSize(0, 3);
        var text = new UILabel
        {
            Text = label,
            TextColor = color,
            TextAlignment = UITextAlignment.Center,
            Lines = 1,
            AutoresizingMask = UIViewAutoresizing.FlexibleDimensions,
        };
        if (UIFont.SystemFontOfSize(label.Length == 1 ? 22 : 17, UIFontWeight.Heavy) is { } bold)
        {
            text.Font = bold;
        }
        view.AddSubview(text);
        text.Frame = view.Bounds;
        return new TouchButton { Name = label, View = view, Color = color };
    }
}
