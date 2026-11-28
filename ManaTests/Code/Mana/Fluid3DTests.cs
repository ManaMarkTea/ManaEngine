using Mana;
using Mana.Code;
using Mana.Code.Components;
using Mana.Code.Nodes;
using ManaUI;

namespace ManaTests;

public static class Fluid3DChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> report)
    {
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        context.Physics = new ManaPhysics(context);

        var origin = new Vector3(9f, 3f, 5f);
        var fluid = new ManaFluid3DComponent(Node(context, origin))
        {
            Size = new Vector3(4f), FillOffset = new Vector3(1.1f, 2.2f, 1.1f),
            FillSize = new Vector3(1.3f, 0.9f, 1.3f), ParticleSpacing = 0.24f
        };
        context.Physics.AddBoxBody(Node(context, origin + new Vector3(2f, 0.7f, 2f)), new Vector3(5f, 0.3f, 5f), Vector3.Zero);
        fluid.Advance(0f);
        var initial = fluid.GetParticlePositions().ToArray();
        Step(fluid, 115);
        var settled = fluid.GetParticlePositions().ToArray();
        var front = settled.Min(p => p.Z);
        var back = settled.Max(p => p.Z);
        report("a 3D pour spreads in depth and stays on the level floor",
            initial.Length == settled.Length && settled.All(p => p.Y >= 0.94f) && settled.Average(p => p.Y) < 1.45f
            && back - front > 1.5f, $"{settled.Length} particles, mean y {settled.Average(p => p.Y):F2}, depth {back - front:F2}");
        fluid.BeginPlay();
        fluid.Advance(0f);
        report("play restores the authored particle fill", fluid.GetParticlePositions().SequenceEqual(initial), "");

        var second = origin + new Vector3(0f, 0f, 12f);
        var drop = new ManaFluid3DComponent(Node(context, second))
        {
            Size = new Vector3(4f), FillOffset = new Vector3(1.35f, 0.8f, 1.7f),
            FillSize = new Vector3(0.16f), ParticleSpacing = 0.24f, Gravity = Vector3.Zero
        };
        var paddle = Node(context, second + new Vector3(0.3f, 1f, 2f));
        var body = context.Physics.AddBoxBody(paddle, new Vector3(0.24f, 1f, 1.8f), Vector3.Zero);
        Step(drop, 1);
        paddle.Position += Vector3.UnitX * 1.6f;
        paddle.UpdateTransform();
        body.UpdateComponent();
        Step(drop, 1);
        var x = drop.GetParticlePositions()[0].X;
        report("a moving thin paddle sweeps particles ahead of it", x > 2.11f, $"x {x:F2}");

        var third = second + Vector3.UnitZ * 12f;
        var meshDrop = new ManaFluid3DComponent(Node(context, third))
        {
            Size = new Vector3(4f), FillOffset = new Vector3(1.6f, 2.2f, 1.6f),
            FillSize = new Vector3(0.3f), ParticleSpacing = 0.24f
        };
        context.Physics.AddTriangleMeshBody(Node(context, third + Vector3.UnitY),
            [new(0f, 0f, 0f), new(0f, 0f, 4f), new(4f, 0f, 0f), new(4f, 0f, 0f), new(0f, 0f, 4f), new(4f, 0f, 4f)]);
        Step(meshDrop, 84);
        var y = meshDrop.GetParticlePositions()[0].Y;
        report("a thin triangle-mesh floor catches falling droplets", y is > 1.08f and < 1.16f, $"y {y:F2}");
    }

    private static ManaSceneNode Node(ManaContext context, Vector3 position)
    {
        var node = new ManaSceneNode(context, Matrix4x4.Identity) { Position = position };
        node.UpdateTransform();
        return node;
    }

    private static void Step(ManaFluid3DComponent fluid, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            fluid.Advance(1f / 90f);
        }
    }
}
