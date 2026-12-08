using ManaCore.Graphics;
using ManaUI;

namespace ManaTests;

/// <summary>
/// PC VR's eye cameras (ManaXrEyes): the headset's space sits on the game camera turned by its heading only, each eye
/// is offset from it and sees through an off-centre frustum whose edges are the runtime's angles.
/// </summary>
public static class XrEyeChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        // A camera at (10, 2, 5) looking toward +X and a little down: a heading of -90 degrees from -Z.
        var at = new Vector3(10, 2, 5);
        var view = Matrix4x4.CreateLookAt(at, at + new Vector3(1, -0.3f, 0), Vector3.UnitY);
        var camera = new ManaCameraData(view, Matrix4x4.Identity, at, 0.1f, 1000.0f) { PrecisePosition = new ManaPosition(at) };
        var yaw = ManaXrEyes.Yaw(camera);
        check("heading ignores pitch", MathF.Abs(yaw + MathF.PI / 2) < 1e-4f, $"yaw {yaw}");

        // The right eye 3 cm right of the head, looking straight ahead, 45 degrees each way but 30 up.
        var eye = new ManaXrEyeView(Quaternion.Identity, new Vector3(0.03f, 0, 0), -MathF.PI / 4, MathF.PI / 4, MathF.PI / 6, -MathF.PI / 4);
        var eyeCamera = ManaXrEyes.EyeCamera(camera, yaw, eye);
        // Facing +X, the head's right is +Z.
        var expected = at + new Vector3(0, 0, 0.03f);
        check("eye offset turns with the heading", Vector3.Distance(eyeCamera.Position, expected) < 1e-4f, $"{eyeCamera.Position}");
        var precise = eyeCamera.PrecisePosition!.Value;
        check("precise position follows", Math.Abs(precise.Z - expected.Z) < 1e-4, $"{precise}");

        // A point straight ahead of the eye lands mid-screen horizontally, level with it below centre (30 up, 45 down).
        var ahead = expected + new Vector3(5, 0, 0);
        var clip = Vector4.Transform(new Vector4(ahead, 1), eyeCamera.View * eyeCamera.Projection);
        var ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        check("ahead projects to the middle column", MathF.Abs(ndc.X) < 1e-4f, $"{ndc}");
        var expectedY = (0 - (MathF.Tan(MathF.PI / 6) + MathF.Tan(-MathF.PI / 4))) / (MathF.Tan(MathF.PI / 6) - MathF.Tan(-MathF.PI / 4));
        check("asymmetric frustum shifts the horizon", MathF.Abs(ndc.Y - expectedY) < 1e-4f, $"{ndc.Y} vs {expectedY}");
        check("depth in 0..1", ndc.Z > 0 && ndc.Z < 1, $"{ndc.Z}");

        // The frustum's left edge: a point 45 degrees to the eye's left sits on x = -1.
        var leftEdge = expected + new Vector3(5, 0, -5);
        clip = Vector4.Transform(new Vector4(leftEdge, 1), eyeCamera.View * eyeCamera.Projection);
        check("left edge on the runtime's angle", MathF.Abs(clip.X / clip.W + 1) < 1e-4f, $"{clip.X / clip.W}");

        // Infinite far planes stay finite and keep depth in range.
        var infinite = ManaXrEyes.Projection(eye, 0.1f, float.PositiveInfinity);
        clip = Vector4.Transform(new Vector4(0, 0, -1e6f, 1), infinite);
        check("infinite far plane", float.IsFinite(clip.Z) && clip.Z / clip.W is > 0 and <= 1, $"{clip.Z / clip.W}");

        RunControllerKeys(check);
    }

    // The controllers as key presses: the left stick walks the way the head faces, the right stick snap turns once a push.
    private static void RunControllerKeys(Action<string, bool, string> check)
    {
        var keys = new ManaXrControllerKeys();
        var left = new ManaXrController { Thumbstick = new Vector2(0, 0.6f) };
        var right = new ManaXrController();
        var press = keys.Update(left, right, 0.0f, out var turn);
        check("stick forward walks forward", press == ManaXrPress.Forward && turn == 0, $"{press}");

        // Head turned 90 degrees left of the camera: pushing forward walks the camera's left (A).
        press = keys.Update(left, right, MathF.PI / 2, out _);
        check("forward follows the head", press == ManaXrPress.Left, $"{press}");

        left.Thumbstick = new Vector2(0.75f, 0.75f);
        press = keys.Update(left, right, 0.0f, out _);
        check("diagonal presses two keys and runs", press == (ManaXrPress.Forward | ManaXrPress.Right | ManaXrPress.Run), $"{press}");

        left.Thumbstick = new Vector2(0.1f, 0.1f);
        right.Thumbstick = new Vector2(0.9f, 0);
        press = keys.Update(left, right, 0.0f, out turn);
        check("dead zone, and a snap turn right", press == ManaXrPress.None && MathF.Abs(turn + MathF.PI / 6) < 1e-5f, $"{press} {turn}");
        keys.Update(left, right, 0.0f, out turn);
        check("held, it turns once", turn == 0, $"{turn}");
        right.Thumbstick = Vector2.Zero;
        keys.Update(left, right, 0.0f, out _);
        right.Thumbstick = new Vector2(-0.9f, 0);
        keys.Update(left, right, 0.0f, out turn);
        check("let go and pushed left, it turns left", MathF.Abs(turn - MathF.PI / 6) < 1e-5f, $"{turn}");

        right.Thumbstick = Vector2.Zero;
        right.Primary = true;
        right.Trigger = 0.8f;
        right.Squeeze = 0.8f;
        left.Menu = true;
        press = keys.Update(left, right, 0.0f, out _);
        check("buttons", press == (ManaXrPress.Jump | ManaXrPress.Fire | ManaXrPress.Draw | ManaXrPress.Menu), $"{press}");

        var yaw = ManaXrControllerKeys.YawOf(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.6f));
        check("head yaw ignores pitch", MathF.Abs(yaw - 0.4f) < 1e-4f, $"{yaw}");
    }
}
