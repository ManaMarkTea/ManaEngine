using Mana;
using Mana.Code;
using Mana.Code.Components;
using Mana.Code.Nodes;
using ManaEditor.Code.Automation;
using ManaUI;

namespace ManaTests;

/// <summary>The story commands' turning maths: a Kenney model faces +Z, and yaw turns it round +Y.</summary>
public static class StoryCommandChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-4f;
        var origin = new Vector3(48, 0, 48);

        Check("facing +Z is yaw 0", Near(StoryCommands.YawToward(origin, origin + Vector3.UnitZ, 1.0f), 0.0f));
        var east = StoryCommands.YawToward(origin, origin + Vector3.UnitX * 3, 0.0f);
        Check("facing +X is a quarter turn", Near(east, MathF.PI / 2), $"{east}");
        // The yaw must turn the model's own +Z onto the way it faces.
        var turned = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromYawPitchRoll(east, 0, 0));
        Check("that yaw points the model's front at the target", Vector3.Distance(turned, Vector3.UnitX) < 1e-4f, $"{turned}");
        Check("a target straight above keeps the old heading", Near(StoryCommands.YawToward(origin, origin + Vector3.UnitY, 0.7f), 0.7f));

        var context = new ManaContext(null!, null!, new ManaWorld()) { DeferGpuUploads = true };
        var actor = new ManaSceneNode(context, Matrix4x4.Identity);
        var mouth = new ManaSceneNode(context, Matrix4x4.Identity) { Name = "Mouth", Scale = new Vector3(2) };
        var eye = new ManaSceneNode(context, Matrix4x4.Identity) { Name = "Left Eye" };
        actor.Children.Add(mouth);
        actor.Children.Add(eye);
        var rig = new ManaFaceRig(actor);
        var pose = new ManaFacePose(Open: 1, Round: 0.5f, Blink: 2);
        rig.Apply(pose);
        rig.Apply(pose);
        Check("repeating a pose uses the authored mouth scale", Near(mouth.Scale.Y, 12) && Near(mouth.Scale.X, 1.45f));
        Check("blink clamps without inverting the eye", Near(eye.Scale.Y, 0.04f));
        rig.Apply(default);
        Check("rest restores the face", mouth.Scale == new Vector3(2) && eye.Scale == Vector3.One);
    }
}
