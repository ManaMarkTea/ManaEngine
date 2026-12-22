# Gamepad navigation

Use one `UiGamepadNavigation` for a HUD and one `UiGamepadInput` per controlling player.
Register panels in paint order after building their children. Add the focus ring last
to the grid containing the panels. The last visible registered panel receives input.

```cs
var navigation = new UiGamepadNavigation();
var input = new UiGamepadInput();
navigation.Add(dialog, CloseDialog);
hud.Children.Add(navigation.FocusRing(accent));
```

The two-argument overload discovers focusable controls once. Horizontal stack panels
form rows. Other controls get their own rows in tree order. Visibility and enabled
state are checked on each move. For a custom layout, specify rows explicitly.

```cs
navigation.Add(picker, ClosePicker, [choices, [confirm, cancel]],
    () => choices[selection], item =>
    {
        var index = Array.IndexOf(choices, item);
        if (index >= 0)
        {
            selection = index;
        }
    });
```

Poll every frame, including while menus are closed. The Silk adapter lives in
`Mana.Code.UI.ManaUi`. Hosts without Silk can call `input.Read` directly with
a left stick (positive Y down), D-pad direction, accept and back states.

```cs
var key = input.ReadPad(controller);
if (usingGamepad)
{
    var consumed = navigation.Handle(key);
    // Suppress gameplay for consumed presses and while a blocking menu is open.
}
else
{
    navigation.Release();
}
```

Calling `Handle` with `None` gives new panels focus and repairs focus when a control
is hidden or disabled. Accept activates the focused control through ManaUI's Enter
handling. Back calls the panel's close action. A nested panel restores focus to the
previous control when it closes and the underlying panel has stayed visible.

For text entry, place `UiGamepadKeyboard.Content` in a panel above the other dialogs.
Bind the panel's visibility to `keyboard.IsOpen`, then call
`keyboard.Attach(navigation, panel)` before adding the focus ring. Accept on a
text box opens a draft. Done commits the value and Back discards it.
