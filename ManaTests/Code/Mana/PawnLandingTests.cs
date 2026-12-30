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
        Standing(check);
        Edges(check);
        HeldStill(check);
    }

    private static (ManaPawnNode Pawn, Action Step) OnStep(Vector3 from, float ledge)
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
        Box(new Vector3(10.0f, ledge, 10.0f), new Vector3(5.0f, ledge * 0.5f, 0.0f));
        var pawn = new ManaPawnNode(context, Matrix4x4.Identity) { SkinningEnabled = false };
        pawn.Position = from;
        pawn.EnablePhysics(radius: 0.18f, height: 1.0f);
        return (pawn, () =>
        {
            ManaTime.GlobalTime.DeltaTime = TimeSpan.FromSeconds(1.0 / 60.0);
            pawn.UpdateTransform();
            physics.Update();
        });
    }

    /// <summary>
    /// Come down on the edge of a step, its round end resting there with its middle past it, a character stands: it was
    /// left in its jump for as long as it stayed.
    /// </summary>
    private static void Edges(Action<string, bool, string> check)
    {
        foreach (var ledge in new[] { 0.12f, 0.22f, 1.0f })
        {
            var stuck = new List<string>();
            for (var past = 0.0f; past < 0.2f; past += 0.02f)
            {
                var (pawn, step) = OnStep(new Vector3(-past, ledge + 0.5f, 0.0f), ledge);
                var landed = 0;
                for (var frame = 0; frame < 180; frame++)
                {
                    step();
                    if (frame >= 120 && pawn.IsGrounded)
                    {
                        landed++;
                    }
                }
                if (landed < 60)
                {
                    stuck.Add($"{past:0.00} m past: standing {landed} of 60 frames, feet at {pawn.Body!.FootPosition.Y:0.000}");
                }
            }
            check($"a character that lands on the edge of a {ledge} m step stands there", stuck.Count == 0, string.Join("; ", stuck));
        }
    }

    /// <summary>Held still by a menu or a cutscene in the middle of a hop, it comes down and stands; one in the air is still in it.</summary>
    private static void HeldStill(Action<string, bool, string> check)
    {
        var (pawn, step) = OnStep(new Vector3(-3.0f, 0.02f, 0.0f), 0.2f);
        for (var frame = 0; frame < 20; frame++)
        {
            step();
        }
        pawn.PressJump();
        for (var frame = 0; frame < 12; frame++)
        {
            step();
        }
        pawn.LocomotionEnabled = false;
        step();
        var up = pawn.Body!.FootPosition.Y;
        var inAir = !pawn.IsGrounded;
        for (var frame = 0; frame < 180; frame++)
        {
            step();
        }
        check("a character held still in the middle of a jump is in the air until it comes down, and then stands", up > 0.3f && inAir && pawn.IsGrounded,
            $"held at {up:0.00} m, in the air {inAir}, afterwards feet at {pawn.Body!.FootPosition.Y:0.00} and standing {pawn.IsGrounded}");
        pawn.LocomotionEnabled = true;
        step();
        check("and carries on standing when let go", pawn.IsGrounded, "");
    }

    /// <summary>
    /// Left alone on a hill, at any frame rate, a character stays where it stands. The ground is a mesh of triangles,
    /// as a terrain's is.
    /// </summary>
    private static void Standing(Action<string, bool, string> check)
    {
        foreach (var degrees in new[] { 5.0f, 12.0f, 20.0f, 30.0f })
        {
            var moved = new List<string>();
            var worst = 0.0f;
            foreach (var rate in new[] { 240.0f, 120.0f, 60.0f, 50.0f, 33.0f, 29.0f, 20.0f, 15.0f, 10.0f, 0.0f })
            {
                var uphill = StandOn(degrees, rate);
                moved.Add($"{rate:0} fps {uphill * 100.0f:0.0}");
                worst = MathF.Max(worst, MathF.Abs(uphill));
            }
            check($"a character left standing on a slope of {degrees} degrees stays there", worst < 0.02f, $"uphill in ten seconds, cm: {string.Join(", ", moved)}");
        }
    }

    // How far up the slope it went in ten seconds, once it had settled. A rate of nothing is an uneven one.
    private static float StandOn(float degrees, float rate)
    {
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        var physics = new ManaPhysics(context);
        context.Physics = physics;
        var rise = MathF.Tan(degrees * MathF.PI / 180.0f);
        var ground = new List<Vector3>();
        Vector3 Point(int x, int z) => new(x * 2.0f, x * 2.0f * rise, z * 2.0f);
        for (var x = -10; x < 10; x++)
        {
            for (var z = -10; z < 10; z++)
            {
                ground.AddRange([Point(x, z), Point(x, z + 1), Point(x + 1, z), Point(x + 1, z), Point(x, z + 1), Point(x + 1, z + 1)]);
            }
        }
        var node = new ManaSceneNode(context, Matrix4x4.Identity);
        node.UpdateTransform();
        physics.AddTriangleMeshBody(node, ground.ToArray());
        var pawn = new ManaPawnNode(context, Matrix4x4.Identity) { SkinningEnabled = false };
        pawn.Position = new Vector3(0.3f, 0.3f * rise + 0.05f, 0.3f);
        pawn.EnablePhysics(radius: 0.18f, height: 1.0f);
        var random = new Random(1);
        var seconds = 0.0;
        float? from = null;
        while (seconds < 11.0)
        {
            var frame = 1.0 / rate;
            if (rate <= 0.0f)
            {
                frame = 0.008 + random.NextDouble() * 0.04;
            }
            ManaTime.GlobalTime.DeltaTime = TimeSpan.FromSeconds(frame);
            pawn.UpdateTransform();
            physics.Update();
            seconds += frame;
            if (seconds > 1.0)
            {
                from ??= pawn.Body!.FootPosition.X;
            }
        }
        return pawn.Body!.FootPosition.X - from!.Value;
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
