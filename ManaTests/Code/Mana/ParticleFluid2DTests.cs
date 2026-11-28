using Mana;
using Mana.Code;
using Mana.Code.Components;
using Mana.Code.Nodes;
using ManaUI;

namespace ManaTests;

public static class ParticleFluid2DChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> report)
    {
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        context.Physics = new ManaPhysics(context);
        var origin = new Vector3(9f, 3f, 5f);
        var fluid = new ManaParticleFluid2DComponent(Node(context, origin))
        {
            Size = new Vector2(4f), SourceOffset = new Vector2(0.6f, 2.8f),
            SourceSize = new Vector2(0.9f, 0.65f), ParticleSpacing = 0.17f
        };
        var floor = new ManaPolygonColliderComponent(Node(context, origin))
        {
            Points = [0f, 0.22f, 4f, 0.22f, 4f, 0.38f, 0f, 0.38f], Depth = 0.4f
        };
        floor.Rebuild();
        context.Physics.AddBoxBody(Node(context, origin + new Vector3(2.05f, 2f, 0f)), new Vector3(0.03f, 4f, 0.5f), Vector3.Zero);
        context.Physics.AddBoxBody(Node(context, origin + new Vector3(2f, 2f, 0.25f)), new Vector3(4f, 0.2f, 0.4f), Vector3.Zero);
        fluid.Advance(0f);
        var initial = fluid.GetParticlePositions().ToArray();
        Step(fluid, 120);
        var landed = fluid.GetParticlePositions().ToArray();
        report("planar particles fall through an off-plane box, stay above the polygon and respect a thin wall",
            landed.Length == initial.Length && landed.All(p => p.Z == 0f && p.X < 2.05f && p.Y > 0.44f)
            && landed.Average(p => p.Y) < 0.9f, $"{landed.Length} particles, mean height {landed.Average(p => p.Y):F2}");
        fluid.BeginPlay();
        fluid.Advance(0f);
        report("play resets the planar pour", fluid.GetParticlePositions().SequenceEqual(initial), "");

        var second = origin + Vector3.UnitZ * 8f;
        var drop = new ManaParticleFluid2DComponent(Node(context, second))
        {
            Size = new Vector2(4f), SourceOffset = new Vector2(1.35f, 1.8f), SourceSize = new Vector2(0.1f),
            ParticleSpacing = 0.17f, Gravity = Vector2.Zero
        };
        var paddle = Node(context, second + new Vector3(0.3f, 2f, 0f));
        var body = context.Physics.AddBoxBody(paddle, new Vector3(0.24f, 1f, 0.8f), Vector3.Zero);
        Step(drop, 1);
        paddle.Position += Vector3.UnitX * 1.6f;
        paddle.UpdateTransform();
        body.UpdateComponent();
        Step(drop, 1);
        var swept = drop.GetParticlePositions()[0];
        report("a moving paddle pushes planar particles ahead of itself", swept.X > 2.08f && swept.Z == 0f, $"x {swept.X:F2}");

        drop.SourceOffset = new Vector2(0.5f, 0.4f);
        drop.SourceSize = new Vector2(0.5f, 0.15f);
        drop.StartFilled = false;
        drop.SourceRate = 0.4f;
        drop.Gravity = new Vector2(0f, -10f);
        drop.DrainAtEdges = true;
        Step(drop, 14);
        report("the planar source emits particles from an initially empty volume", drop.GetParticlePositions().Length > 0, "");
        drop.SourceRate = 0f;
        Step(drop, 85);
        report("particles leaving an open boundary are released", drop.GetParticlePositions().IsEmpty, "");
    }

    private static ManaSceneNode Node(ManaContext context, Vector3 position)
    {
        var node = new ManaSceneNode(context, Matrix4x4.Identity) { Position = position };
        node.UpdateTransform();
        return node;
    }

    private static void Step(ManaParticleFluid2DComponent fluid, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            fluid.Advance(1f / 90f);
        }
    }
}
