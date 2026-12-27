using ManaUI;

namespace ManaTests;

/// <summary>LayerStack: cards pushed over layers hide what is below them while they show.</summary>
public static class LayerStackChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        var stack = new LayerStack();
        var hud = stack.PushLayer();
        var card = stack.Push(new Border { Visibility = Visibility.Collapsed }, hidesBelow: true);
        var toast = stack.Push(new Border { Visibility = Visibility.Collapsed }, hidesBelow: false);
        var top = stack.PushLayer();
        stack.Refresh();
        check("layers show while no card is up", hud.Visibility == Visibility.Visible && !stack.Covering, $"{hud.Visibility}");

        toast.Visibility = Visibility.Visible;
        stack.Refresh();
        check("a card that does not hide what is below leaves the layers", hud.Visibility == Visibility.Visible, $"{hud.Visibility}");

        card.Visibility = Visibility.Visible;
        stack.Refresh();
        check("a card that hides what is below takes the layers under it away", hud.Visibility == Visibility.Collapsed && stack.Covering, $"{hud.Visibility}");
        check("layers pushed over the card stay", top.Visibility == Visibility.Visible && !stack.IsCovered(3), $"{top.Visibility}");

        card.Visibility = Visibility.Collapsed;
        stack.Refresh();
        check("the layers come back when the card goes", hud.Visibility == Visibility.Visible && !stack.Covering, $"{hud.Visibility}");
    }
}
