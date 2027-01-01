using ManaCore.Graphics;
using ManaUI;

namespace ManaTests;

/// <summary>Where a lens focuses: at the distance asked for, or on the camera's subject, measured along the lens as depth is.</summary>
public static class DepthOfFieldChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        var at = new Vector3(100, 5, 40);
        var camera = new ManaCameraData(Matrix4x4.CreateLookAt(at, at + Vector3.UnitX, Vector3.UnitY), Matrix4x4.Identity, at, 0.1f, 1000.0f);
        var lens = new ManaDepthOfFieldSettings();
        var subject = lens.FocusFor(camera with { Subject = at + new Vector3(8, 2, -3) });
        check("with no distance set the lens focuses on the camera's subject, along the lens", MathF.Abs(subject - 8.0f) < 1e-3f, $"{subject:0.00} m");
        check("a set distance wins", (lens with { FocusDistance = 2.5f }).FocusFor(camera with { Subject = at + Vector3.UnitX * 8 }) == 2.5f, "");
        check("with neither, it focuses somewhere ahead", lens.FocusFor(camera) > 1.0f, "");
    }
}
