using System.Numerics;
using ManaUI;
using Silk.NET.Input;

namespace Mana.Code.UI.ManaUi;

/// <summary>Adapt the host's chosen controller to ManaUI without importing Silk into the UI assembly.</summary>
public static class ManaUiGamepad
{
    public static UiNavigationKey ReadPad(this UiGamepadInput input, IGamepad? pad)
    {
        var stick = Vector2.Zero;
        var direction = UiNavigationKey.None;
        var accept = false;
        var back = false;
        if (pad is { IsConnected: true })
        {
            if (pad.Thumbsticks.Count > 0)
            {
                var left = pad.Thumbsticks[0];
                stick = new Vector2(left.X, left.Y);
            }
            foreach (var button in pad.Buttons)
            {
                if (!button.Pressed)
                {
                    continue;
                }
                switch (button.Name)
                {
                    case ButtonName.DPadUp: direction = UiNavigationKey.Up; break;
                    case ButtonName.DPadDown: direction = UiNavigationKey.Down; break;
                    case ButtonName.DPadLeft: direction = UiNavigationKey.Left; break;
                    case ButtonName.DPadRight: direction = UiNavigationKey.Right; break;
                    case ButtonName.A: accept = true; break;
                    case ButtonName.B: back = true; break;
                }
            }
        }
        return input.Read(stick, direction, accept, back);
    }
}
