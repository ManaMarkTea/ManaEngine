using Mana;
using ManaCore.Graphics;
using ManaUI;

namespace ManaTests;

public static class ExtraViewChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);

        var view = new ManaView { Rect = new Vector4(0.5f, 0.0f, 0.5f, 0.25f), FieldOfViewDegrees = 50.0f };
        view.LookAt(new Vector3(10, 4, 10), new Vector3(2, 0, 3));
        var camera = view.CameraData(1920, 1080, 0.1f, 500.0f);
        var centre = Project(camera, new Vector3(2, 0, 3));
        Check("a view looks at what it was pointed at", MathF.Abs(centre.X) < 1e-3f && MathF.Abs(centre.Y) < 1e-3f, $"{centre}");
        Check("the target is in front of it", centre.Z > 0.0f && centre.Z < 1.0f, $"{centre}");
        var up = Project(camera, new Vector3(2, 1, 3));
        Check("a view stays level: up is up on screen", up.Y > centre.Y && MathF.Abs(up.X) < 1e-3f, $"{up}");

        // 960 x 270 pixels: a point at the vertical edge of the field of view lands at the right edge of the rectangle.
        Check("its projection fits the rectangle's shape", MathF.Abs(camera.Projection.M22 / camera.Projection.M11 - 960.0f / 270.0f) < 1e-3f,
            $"{camera.Projection.M22 / camera.Projection.M11}");
        Check("zero clip planes take the main camera's", camera.NearClipPlane == 0.1f && camera.FarClipPlane == 500.0f);

        var pixels = new ManaRenderView(camera, view.Rect).Pixels(1920, 1080);
        Check("its pixels are its share of the window", pixels == (960, 0, 960, 270), $"{pixels}");
        var outside = new ManaRenderView(camera, new Vector4(0.9f, 0.9f, 0.5f, 0.5f)).Pixels(100, 100);
        Check("a rectangle past the window's edge is cut to it", outside == (90, 90, 10, 10), $"{outside}");

        var rig = new ManaComputedCameraRig(() => (new Vector3(1, 2, 3), new Vector3(0.1f, 0.2f, 0.0f)), 30.0f);
        var ridden = new ManaView { Rig = rig };
        ridden.Evaluate(0.016f);
        Check("a view on a rig takes its pose and field of view",
            ridden.Position == new Vector3(1, 2, 3) && ridden.Rotation == new Vector3(0.1f, 0.2f, 0.0f) && ridden.FieldOfViewDegrees == 30.0f,
            $"{ridden.Position} {ridden.Rotation} {ridden.FieldOfViewDegrees}");
    }

    private static Vector3 Project(ManaCameraData camera, Vector3 point)
    {
        var clip = Vector4.Transform(new Vector4(point, 1.0f), camera.View * camera.Projection);
        return new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
    }
}
