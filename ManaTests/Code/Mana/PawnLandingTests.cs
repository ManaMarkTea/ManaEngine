using Mana;
using Mana.Code;
using Mana.Code.Nodes;
using ManaUI;

namespace ManaTests;

/// <summary>
/// A physics pawn landing: it has to reach the floor in the fall, not hang above it. The ground probe
/// reaches a quarter of a unit below the feet, and a character counted as standing the moment the floor was
/// in reach used to have its fall stopped there -- then crept the rest of the way down a frame of gravity
/// at a time, which on a one-metre character reads as sinking into place.
/// </summary>
public static class PawnLandingChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        foreach (var (label, height, drop, walking) in new[]
        {
            ("a one-metre character", 1.0f, 3.0f, false),
            ("a one-metre character walking", 1.0f, 3.0f, true),
            ("a two-metre character", 2.0f, 6.0f, false)
        })
        {
            var world = new ManaWorld();
            var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
            world.Context = context;
            var physics = new ManaPhysics(context);
            context.Physics = physics;
            var floor = new ManaSceneNode(context, Matrix4x4.Identity);
            floor.UpdateTransform();
            physics.AddBoxBody(floor, new Vector3(1000.0f, 1.0f, 1000.0f), new Vector3(0.0f, -0.5f, 0.0f));

            var pawn = new ManaPawnNode(context, Matrix4x4.Identity) { SkinningEnabled = false };
            pawn.Position = new Vector3(0.0f, drop, 0.0f);
            pawn.EnablePhysics(radius: height * 0.18f, height: height);
            if (walking)
            {
                pawn.DriveDirection = Vector3.UnitX;
            }

            int? inReach = null;
            int? settled = null;
            var lowest = float.MaxValue;
            for (var frame = 0; frame < 240 && settled == null; frame++)
            {
                ManaTime.GlobalTime.DeltaTime = TimeSpan.FromSeconds(1.0 / 60.0);
                pawn.UpdateTransform();
                physics.Update();
                var feet = pawn.Body!.FootPosition.Y;
                lowest = MathF.Min(lowest, feet);
                if (inReach == null && feet < 0.25f)
                {
                    inReach = frame;
                }

                if (inReach != null && feet < 0.035f)
                {
                    settled = frame;
                }
            }

            var frames = settled - inReach;
            check($"{label} lands on its feet in the fall, rather than sinking the last stretch",
                frames is <= 2, $"{frames?.ToString() ?? "never"} frames from a quarter unit up to the floor");
            check($"{label} does not sink into the floor landing", lowest > -0.05f, $"lowest {lowest:0.###}");
        }
        LongFrame(check);
        Steps(check);
    }

    /// <summary>
    /// Walking up: the round end of the body meets a step, or the foot of a slope, before its middle is over it. At a
    /// walk it stopped there for good; only a run was thrown up onto it.
    /// </summary>
    private static void Steps(Action<string, bool, string> check)
    {
        foreach (var speed in new[] { 1.4f, 3.0f, 7.0f })
        {
            var (stairs, stairsHighest) = WalkOver(speed, 0.25f, 4, null);
            check($"a character at {speed} m/s walks up a flight of steps, keeping its feet", MathF.Abs(stairs - 1.0f) < 0.06f && stairsHighest < 1.15f,
                $"feet at {stairs:0.00}, highest {stairsHighest:0.00}");
            var (wall, _) = WalkOver(speed, 0.6f, 1, null);
            check($"and at {speed} m/s is stopped by a ledge too high to step up", MathF.Abs(wall) < 0.06f, $"feet at {wall:0.00}");
        }
        var (none, _) = WalkOver(1.4f, 0.25f, 1, 0.0f);
        var (high, _) = WalkOver(1.4f, 0.6f, 1, 0.7f);
        check("the step height can be changed, down to none", none < 0.06f && MathF.Abs(high - 0.6f) < 0.06f, $"with none at {none:0.00}, with 0.7 at {high:0.00}");
    }

    private static (float Feet, float Highest) WalkOver(float speed, float riser, int steps, float? stepHeight)
    {
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        var physics = new ManaPhysics(context);
        context.Physics = physics;
        void Box(Vector3 size, Vector3 middle)
        {
            var node = new ManaSceneNode(context, Matrix4x4.Identity);
            node.UpdateTransform();
            physics.AddBoxBody(node, size, middle);
        }
        Box(new Vector3(100.0f, 1.0f, 100.0f), new Vector3(0.0f, -0.5f, 0.0f));
        for (var i = 0; i < steps; i++)
        {
            // Each runs on to the end, so the last is a floor to stop on.
            var from = 1.0f + i * 0.5f;
            Box(new Vector3(40.0f, riser, 4.0f), new Vector3(from + 20.0f, riser * (i + 0.5f), 0.0f));
        }
        var pawn = new ManaPawnNode(context, Matrix4x4.Identity) { SkinningEnabled = false, WalkSpeed = speed };
        if (stepHeight != null)
        {
            pawn.StepHeight = stepHeight;
        }
        pawn.Position = new Vector3(0.0f, 0.02f, 0.0f);
        pawn.EnablePhysics(radius: 0.36f, height: 2.0f);
        var highest = 0.0f;
        for (var frame = 0; frame < 60 * 6 && pawn.Position.X < 5.0f; frame++)
        {
            pawn.DriveDirection = Vector3.UnitX;
            ManaTime.GlobalTime.DeltaTime = TimeSpan.FromSeconds(1.0 / 60.0);
            pawn.UpdateTransform();
            physics.Update();
            highest = MathF.Max(highest, pawn.Body!.FootPosition.Y);
        }
        return (pawn.Body!.FootPosition.Y, highest);
    }

    /// <summary>
    /// Loading a level holds one frame for seconds. A character that falls slower than the world, still in the air above
    /// the floor, was thrown hundreds of metres up by it.
    /// </summary>
    private static void LongFrame(Action<string, bool, string> check)
    {
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        var physics = new ManaPhysics(context);
        context.Physics = physics;
        var floor = new ManaSceneNode(context, Matrix4x4.Identity);
        floor.UpdateTransform();
        physics.AddBoxBody(floor, new Vector3(1000.0f, 1.0f, 1000.0f), new Vector3(0.0f, -0.5f, 0.0f));
        var pawn = new ManaPawnNode(context, Matrix4x4.Identity) { SkinningEnabled = false };
        pawn.Position = new Vector3(0.0f, 0.4f, 0.0f);
        pawn.EnablePhysics(radius: 0.36f, height: 2.0f);

        var highest = 0.0f;
        for (var frame = 0; frame < 120; frame++)
        {
            ManaTime.GlobalTime.DeltaTime = TimeSpan.FromSeconds(frame == 0 ? 5.0 : 1.0 / 60.0);
            pawn.UpdateTransform();
            physics.Update();
            highest = MathF.Max(highest, pawn.Body!.FootPosition.Y);
        }
        var feet = pawn.Body!.FootPosition.Y;
        check("a frame that took seconds does not throw a character into the air", highest < 1.0f, $"highest {highest:0.##} m");
        check("and it is standing afterwards", MathF.Abs(feet) < 0.05f, $"feet at {feet:0.###}");
    }
}
