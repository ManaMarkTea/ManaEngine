using CoreGraphics;
using Silk.NET.Input;

namespace ManaEditor.iOS;

/// <summary>
/// The iPhone's own keyboard for the game's text boxes. Nothing is seen of it: iOS shows its keyboard for a view that
/// takes keys, and this one hands what is typed to <see cref="IosKeyboard"/>, as a real keyboard would.
/// It comes up only for a box the player touched, as a menu may open with one already chosen.
/// </summary>
public sealed class IosTextEntry : UIView, IUIKeyInput
{
    /// <summary>The room left between the box and the keyboard, points.</summary>
    private const float Gap = 24;

    private readonly IosInput _input;
    private readonly NSObject[] _observers;
    private nfloat _keyboardHeight;

    public IosTextEntry(IosInput input)
    {
        _input = input;
        UserInteractionEnabled = false;
        _observers =
        [
            UIKeyboard.Notifications.ObserveWillChangeFrame((_, e) => _keyboardHeight = (nfloat)Math.Max(0, (double)(UIScreen.MainScreen.Bounds.Height - e.FrameEnd.Top))),
            UIKeyboard.Notifications.ObserveWillHide((_, _) => _keyboardHeight = 0),
        ];
        input.Mouse.Click += (_, button, position) =>
        {
            if (button == MouseButton.Left && Box() is { } box && box.Contains(position.X, position.Y))
            {
                BecomeFirstResponder();
            }
        };
    }

    /// <summary>Where the text box being typed in is, in points; null while none is.</summary>
    public Func<CGRect?> Box { get; set; } = () => null;

    /// <summary>The player pressed the keyboard's Done.</summary>
    public Action Finished { get; set; } = () => { };

    /// <summary>How far up the game must move for the box to stay in sight, points.</summary>
    public nfloat Lift { get; private set; }

    /// <summary>Once a frame: puts the keyboard away when its box is left. True when <see cref="Lift"/> changed.</summary>
    public bool Refresh()
    {
        var box = Box();
        if (IsFirstResponder && box == null)
        {
            ResignFirstResponder();
        }
        nfloat lift = 0;
        if (IsFirstResponder && _keyboardHeight > 0 && box is { } shown && Superview is { } screen)
        {
            var clear = screen.Bounds.Height - _keyboardHeight - Gap;
            lift = (nfloat)Math.Max(0, (double)(shown.Bottom - clear));
        }
        if (lift == Lift)
        {
            return false;
        }
        Lift = lift;
        return true;
    }

    public override bool CanBecomeFirstResponder => true;

    // The box may be empty or not: Delete is always passed on.
    public bool HasText => true;

    public void InsertText(string text)
    {
        if (text == "\n")
        {
            Press(Key.Enter);
            ResignFirstResponder();
            Finished();
            return;
        }
        foreach (var character in text)
        {
            // The game's fonts have no emoji, which come as pairs.
            if (!char.IsSurrogate(character))
            {
                _input.Keyboard.Type(character);
            }
        }
    }

    public void DeleteBackward() => Press(Key.Backspace);

    private void Press(Key key)
    {
        _input.Keyboard.Set(key, true);
        _input.Keyboard.Set(key, false);
    }

    // Names and codes: no corrections, and a Done key.
    [Export("autocorrectionType")]
    public UITextAutocorrectionType AutocorrectionType { get; set; } = UITextAutocorrectionType.No;

    [Export("spellCheckingType")]
    public UITextSpellCheckingType SpellCheckingType { get; set; } = UITextSpellCheckingType.No;

    [Export("autocapitalizationType")]
    public UITextAutocapitalizationType AutocapitalizationType { get; set; } = UITextAutocapitalizationType.Words;

    [Export("returnKeyType")]
    public UIReturnKeyType ReturnKeyType { get; set; } = UIReturnKeyType.Done;

    [Export("keyboardAppearance")]
    public UIKeyboardAppearance KeyboardAppearance { get; set; } = UIKeyboardAppearance.Dark;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var observer in _observers)
            {
                observer.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
