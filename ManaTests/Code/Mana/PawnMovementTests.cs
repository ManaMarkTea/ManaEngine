using Mana;
using Mana.Code;
using Mana.Code.Nodes;
using ManaUI;

namespace ManaTests;

/// <summary>
/// The pure parts of ground movement: how far a step toward a target speed may go. The rest of the
/// feel -- how long the run-up takes on a real capsule -- needs the physics world and is judged by playing.
/// </summary>
public static class PawnMovementChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);

        var stepped = ManaPawnNode.MoveTowards(Vector3.Zero, new Vector3(10.0f, 0.0f, 0.0f), 3.0f);
        Check("a step toward a target goes no further than allowed", MathF.Abs(stepped.X - 3.0f) < 0.001f, $"{stepped}");

        var arrived = ManaPawnNode.MoveTowards(new Vector3(9.0f, 0.0f, 0.0f), new Vector3(10.0f, 0.0f, 0.0f), 3.0f);
        Check("and lands on it rather than overshooting", arrived == new Vector3(10.0f, 0.0f, 0.0f));

        var braking = ManaPawnNode.MoveTowards(new Vector3(10.0f, 0.0f, 0.0f), Vector3.Zero, 4.0f);
        Check("slowing to a stop is the same step the other way", MathF.Abs(braking.X - 6.0f) < 0.001f);

        // Running one way and asking for the opposite: the vector shrinks through zero before it grows,
        // so a hard reversal brakes first instead of flipping at full speed.
        var reversing = ManaPawnNode.MoveTowards(new Vector3(10.0f, 0.0f, 0.0f), new Vector3(-10.0f, 0.0f, 0.0f), 4.0f);
        Check("a reversal brakes before it accelerates the other way", reversing.X > 0.0f && reversing.X < 10.0f, $"{reversing.X}");

        var pawn = new ManaPawnNode(new ManaContext(null!, null!, new ManaWorld()), Matrix4x4.Identity);
        Check("the run-up is quick but not instant", pawn.AccelerationSeconds is > 0.05f and < 0.5f, $"{pawn.AccelerationSeconds}s");
        Check("and stopping is crisper than starting", pawn.DecelerationSeconds < pawn.AccelerationSeconds);
        Turning(check);
        Readout(check);
        Check("the everyday pace is faster than it was", ManaPawnNode.DefaultWalkSpeed >= 6.5f && ManaPawnNode.DefaultRunSpeed > ManaPawnNode.DefaultWalkSpeed,
            $"{ManaPawnNode.DefaultWalkSpeed} / {ManaPawnNode.DefaultRunSpeed}");
    }

    // On a real floor: a corner is taken at speed, about-turn brakes, and letting go stops soon.
    private static void Turning(Action<string, bool, string> check)
    {
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        var physics = new ManaPhysics(context);
        context.Physics = physics;
        var floor = new ManaSceneNode(context, Matrix4x4.Identity);
        floor.UpdateTransform();
        physics.AddBoxBody(floor, new Vector3(1000.0f, 1.0f, 1000.0f), new Vector3(0.0f, -0.5f, 0.0f));
        var pawn = new ManaPawnNode(context, Matrix4x4.Identity) { SkinningEnabled = false, Position = new Vector3(0.0f, 0.1f, 0.0f) };
        pawn.EnablePhysics(radius: 0.36f, height: 2.0f);

        var slowest = float.MaxValue;
        void Go(Vector3 way, int frames)
        {
            slowest = float.MaxValue;
            pawn.DriveDirection = way;
            for (var frame = 0; frame < frames; frame++)
            {
                ManaTime.GlobalTime.DeltaTime = TimeSpan.FromSeconds(1.0 / 60.0);
                pawn.UpdateTransform();
                physics.Update();
                slowest = MathF.Min(slowest, pawn.CurrentSpeed);
            }
        }

        Go(Vector3.UnitX, 60);
        check("a walk reaches its speed", MathF.Abs(pawn.CurrentSpeed - pawn.WalkSpeed) < pawn.WalkSpeed * 0.05f, $"{pawn.CurrentSpeed:0.00} of {pawn.WalkSpeed:0.00}");
        var before = pawn.Position;
        Go(Vector3.UnitZ, 30);
        check("a corner keeps its speed", slowest > pawn.WalkSpeed * 0.8f, $"down to {slowest:0.00} of {pawn.WalkSpeed:0.00}");
        var gone = pawn.Position - before;
        check("and goes the new way at once", gone.Z > MathF.Abs(gone.X) * 2.0f, $"{gone}");
        Go(-Vector3.UnitZ, 30);
        check("turning right round brakes first", slowest < pawn.WalkSpeed * 0.5f, $"{slowest:0.00}");
        Go(Vector3.Zero, 20);
        check("letting go stops in a third of a second", pawn.CurrentSpeed < 0.1f, $"{pawn.CurrentSpeed:0.00}");
    }

    private static void Readout(Action<string, bool, string> check)
    {
        var running = Mana.Code.UI.ManaUi.ManaScriptBanner.Describe("driving off", 74.2, false);
        var ending = Mana.Code.UI.ManaUi.ManaScriptBanner.Describe("", 0.0, false);
        var over = Mana.Code.UI.ManaUi.ManaScriptBanner.Describe("driving off", 0.0, true);
        var bare = Mana.Code.UI.ManaUi.ManaScriptBanner.Describe("driving off", 5.0, false, 3);
        check("and what did not load", bare == "Test: driving off - 3 did not load - about 0:05 left", bare);
        check("a script's label says what it does, how long is left and when it is over",
            running == "Test: driving off - about 1:15 left" && ending == "Test - running" && over.EndsWith("done, reopen to play", StringComparison.Ordinal), $"{running}, {ending}, {over}");

        var frames = new Mana.Code.UI.ManaUi.ManaFrameReadout(2.0, 0.25);
        for (var i = 0; i < 60; i++)
        {
            frames.Add(1.0 / 60.0);
        }
        check("the status bar reads the frame rate", Math.Abs(frames.FramesPerSecond - 60.0) < 0.5 && Math.Abs(frames.Milliseconds - 16.67) < 0.1, $"{frames.FramesPerSecond:0.0} {frames.Milliseconds:0.00}");
        frames.Add(0.08);
        for (var i = 0; i < 60; i++)
        {
            frames.Add(1.0 / 60.0);
        }
        check("and a stutter the average hides", Math.Abs(frames.SlowestMilliseconds - 80.0) < 0.1, $"{frames.SlowestMilliseconds:0.0}");
        for (var i = 0; i < 90; i++)
        {
            frames.Add(1.0 / 60.0);
        }
        check("which goes again after two seconds", frames.SlowestMilliseconds < 17.0, $"{frames.SlowestMilliseconds:0.0}");
    }
}
