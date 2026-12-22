using ManaUI;
using System.Numerics;
using static ManaUI.UiNavigationKey;

namespace ManaTests;

public static class GamepadChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        var input = new UiGamepadInput();
        UiNavigationKey Read(float x, float y, bool a = false, bool b = false) =>
            input.Read(new Vector2(x, y), None, a, b);
        check("gamepad drift and stick hysteresis", Read(.24f, 0) == None && Read(.1f, -.9f) == Up
            && Read(.1f, -.45f) == None && Read(0, -.7f) == None && Read(0, 0) == None && !input.Held, "");
        check("gamepad confirm fires once even with a held stick", Read(.9f, .1f) == Right
            && Read(.9f, 0, true) == Accept && Read(0, 0, true) == None && Read(0, 0, false, true) == Back, "");
        check("D-pad takes priority over the stick", input.Read(Vector2.UnitX, Down, false, false) == Down, "");

        var root = new UiRoot(fonts);
        var nav = new UiGamepadNavigation();
        var clicks = 0;
        var one = new Button("One").OnClick(() => clicks++);
        var two = new Button("Two") { IsEnabled = false };
        var three = new Button("Three");
        var field = new TextBox { MaxLength = 2, Text = "x" };
        var hidden = new StackPanel { Visibility = Visibility.Collapsed }.Children(three);
        var panel = new StackPanel().Children(one, two, hidden, field);
        var keyboard = new UiGamepadKeyboard();
        var dialog = new Border { Child = keyboard.Content };
        dialog.BindPolled(el => el.Visibility, () => keyboard.IsOpen ? Visibility.Visible : Visibility.Collapsed);
        root.Content = new Grid().Children(panel, dialog, nav.FocusRing(Vector4.One));
        nav.Add(panel, () => panel.Visibility = Visibility.Collapsed, [[one, two], [three], [field]]);
        keyboard.Attach(nav, dialog);
        void Tick(UiNavigationKey key)
        {
            root.UpdateLayout(new Vector2(800, 600));
            nav.Handle(key);
        }
        Tick(None);
        Tick(Right);
        Tick(Accept);
        check("gamepad skips disabled items and invokes the focused button", one.IsFocused && clicks == 1, "");
        Tick(Down);
        check("gamepad skips hidden ancestors", field.IsFocused, "");
        Tick(Accept);
        Tick(None);
        Tick(Accept);
        Tick(Back);
        Tick(None);
        check("cancel text entry restores focus and the previous value", !keyboard.IsOpen && field.Text == "x" && field.IsFocused, "");
        Tick(Accept);
        Tick(Right);
        Tick(Accept);
        Tick(Accept);
        Tick(Up);
        Tick(Right);
        Tick(Right);
        Tick(Accept);
        Tick(None);
        check("on-screen keyboard commits up to MaxLength", field.Text == "x2" && field.IsFocused, field.Text);
        Tick(Back);
        Tick(None);
        check("closing the last modal releases focus", root.FocusManager.Focused == null && !nav.Handle(Accept), "");
    }
}
