namespace ManaUI;

public enum UiNavigationKey { None, Up, Down, Left, Right, Accept, Back }

/// <summary>One navigation event per press. Poll even outside menus so a held button
/// cannot confirm the next dialog. Stick Y is positive down. No device dependency.</summary>
public sealed class UiGamepadInput
{
    private UiNavigationKey _direction;
    private bool _accept;
    private bool _back;

    public bool Held => _direction != UiNavigationKey.None || _accept || _back;

    public UiNavigationKey Read(Vector2 stick, UiNavigationKey dpad, bool accept, bool back)
    {
        var direction = dpad;
        if (direction == UiNavigationKey.None)
        {
            var threshold = 0.58f;
            if (_direction != UiNavigationKey.None)
            {
                threshold = 0.36f;
            }
            if (MathF.Max(MathF.Abs(stick.X), MathF.Abs(stick.Y)) >= threshold)
            {
                if (MathF.Abs(stick.X) > MathF.Abs(stick.Y))
                {
                    direction = stick.X < 0 ? UiNavigationKey.Left : UiNavigationKey.Right;
                }
                else
                {
                    direction = stick.Y < 0 ? UiNavigationKey.Up : UiNavigationKey.Down;
                }
            }
        }
        var key = UiNavigationKey.None;
        if (back && !_back)
        {
            key = UiNavigationKey.Back;
        }
        else if (accept && !_accept)
        {
            key = UiNavigationKey.Accept;
        }
        else if (direction != _direction && !accept && !back)
        {
            key = direction;
        }
        _direction = direction;
        _accept = accept;
        _back = back;
        return key;
    }
}
