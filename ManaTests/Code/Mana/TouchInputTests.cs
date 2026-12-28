using Mana.Code.GameModes;
using Mana.Code.Input;
using ManaUI;

namespace ManaTests;

public static class TouchInputChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string name, bool passed) => check(name, passed, "");
        bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;

        // A fresh instance, never Shared: suites run in parallel.
        var touch = new ManaTouchInput();
        touch.Begin(7, new Vector2(0.2f, 0.8f));
        touch.Move(7, new Vector2(0.3f, 0.7f));
        touch.Begin(9, new Vector2(0.9f, 0.9f));
        var fingers = touch.Fingers();
        Check("fingers keep where they landed and where they are", fingers.Count == 2 && fingers[0].Start == new Vector2(0.2f, 0.8f)
            && fingers[0].Position == new Vector2(0.3f, 0.7f));
        touch.End(7);
        Check("a lifted finger is gone", touch.Fingers().Count == 1 && touch.Fingers()[0].Id == 9);
        touch.Clear();
        Check("clear lets every finger go", touch.Fingers().Count == 0);

        Check("a desktop is not a touch screen until its host says so", !new ManaTouchInput().IsTouchScreen);
        Check("browser angles: upright is gravity down the screen", Near(ManaTouchInput.GravityFromOrientation(90, 0), new Vector3(0, -1, 0)));
        Check("browser angles: lying face up is gravity into the screen", Near(ManaTouchInput.GravityFromOrientation(0, 0), new Vector3(0, 0, -1)));
        var tipped = ManaTouchInput.GravityFromOrientation(0, 30);
        Check("browser angles: right side down pulls toward the right", tipped.X > 0.49f && tipped.X < 0.51f);

        Check("a mode drawing its own touch controls wins over the stick", ManaGameModeRunner.TouchControlsFor([new FingersMode(), new ManaCharacterLikeMode()]) == ManaTouchControls.Fingers);
    }

    private sealed class FingersMode : ManaLevelGameMode
    {
        public override ManaTouchControls TouchControls => ManaTouchControls.Fingers;
    }

    private sealed class ManaCharacterLikeMode : ManaLevelGameMode
    {
        public override ManaTouchControls TouchControls => ManaTouchControls.Stick;
    }
}
