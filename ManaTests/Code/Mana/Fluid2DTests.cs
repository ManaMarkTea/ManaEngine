using Mana;
using Mana.Code;
using Mana.Code.Components;
using Mana.Code.Nodes;
using ManaUI;

namespace ManaTests;

public static class Fluid2DChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> report)
    {
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        context.Physics = new ManaPhysics(context);
        var origin = new Vector3(8f, 2f, 4f);
        var fluid = new ManaFluid2DComponent(Node(context, origin))
        {
            Size = new Vector2(5f, 5f), CellSize = 0.125f,
            SourceOffset = new Vector2(1.25f, 3.75f), SourceSize = new Vector2(2.25f, 0.75f)
        };
        var bowl = new ManaPolygonColliderComponent(Node(context, origin))
        {
            Points = [0.65f, 1f, 4.15f, 1f, 4.15f, 3.2f, 3.7f, 3.2f, 3.7f, 1.65f,
                1.1f, 1.65f, 1.1f, 3.2f, 0.65f, 3.2f]
        };
        bowl.Rebuild();
        context.Physics.AddBoxBody(Node(context, origin + new Vector3(2.5f, 3.4f, 1.4f)),
            new Vector3(6f, 0.25f, 0.3f), Vector3.Zero);

        Step(fluid, 100);
        report("liquid pools in the concave polygon and falls through an off-plane box",
            fluid.FillAt(new Vector2(2.5f, 1.8f)) > 0.7f && fluid.FillAt(new Vector2(2.5f, 3.6f)) < 0.01f, "");
        report("the polygon's solid interior and the space below its floor stay dry",
            fluid.FillAt(new Vector2(2.5f, 1.3f)) == 0f && fluid.FillAt(new Vector2(2.5f, 0.8f)) == 0f, "");
        if (bowl.Body is { } bowlBody)
        {
            context.Physics.RemoveBody(bowlBody.Body);
        }
        Step(fluid, 100);
        report("removing a collider releases the retained pool",
            fluid.FillAt(new Vector2(2.5f, 0.08f)) > 0.1f, "");

        fluid.SourceOffset = new Vector2(0.25f, 0f);
        fluid.SourceSize = new Vector2(1.5f, 1f);
        var gate = context.Physics.AddBoxBody(Node(context, origin + new Vector3(2.02f, 2.5f, 0f)),
            new Vector3(0.025f, 5.1f, 0.5f), Vector3.Zero);
        Step(fluid, 100);
        report("a wall thinner than one cell holds back water",
            fluid.FillAt(new Vector2(1.15f, 0.08f)) > 0.5f && fluid.FillAt(new Vector2(2.2f, 0.08f)) == 0f, "");

        gate.Owner.Position += new Vector3(0f, 4.5f, 0f);
        gate.Owner.UpdateTransform();
        gate.UpdateComponent();
        Step(fluid, 240);
        report("moving the collider opens its old cells to flow",
            fluid.FillAt(new Vector2(2.2f, 0.08f)) > 0.15f, "");

        fluid.DrainAtEdges = true;
        Step(fluid, 90);
        report("open simulation edges drain the pool", fluid.FillAt(new Vector2(2.2f, 0.08f)) < 0.001f, "");

        fluid.SourceSize = new Vector2(1f, 0.5f);
        fluid.SourceOffset = new Vector2(0.5f, 2f);
        fluid.StartFilled = false;
        fluid.SourceRate = 0.7f;
        Step(fluid, 45);
        report("a continuous source emits without an initial fill", fluid.FillAt(new Vector2(1f, 1.75f)) > 0.01f, "");
        fluid.BeginPlay();
        fluid.Advance(0f);
        report("entering play restarts the editor preview from its authored source", fluid.FillAt(new Vector2(1f, 1.75f)) == 0f, "");

        fluid.DrainAtEdges = false;
        fluid.SourceRate = 0f;
        fluid.InitialFillHeight = 0.1f;
        var piston = context.Physics.AddBoxBody(Node(context, origin + new Vector3(2.56f, 1f, 0f)),
            new Vector3(0.08f, 0.08f, 0.5f), Vector3.Zero);
        fluid.Advance(0f);
        piston.Owner.Position += new Vector3(0f, -0.94f, 0f);
        piston.Owner.UpdateTransform();
        piston.UpdateComponent();
        Step(fluid, 1);
        report("a piston displaces the water it covers into neighbouring cells",
            fluid.FillAt(new Vector2(2.56f, 0.06f)) == 0f && fluid.FillAt(new Vector2(2.56f, 0.18f)) > 0.2f, "");

        Vector3[] hullPoints = [new(-0.3f, -0.3f, -0.3f), new(0.3f, -0.3f, -0.3f), new(0f, 0.3f, -0.3f),
            new(-0.3f, -0.3f, 0.3f), new(0.3f, -0.3f, 0.3f), new(0f, 0.3f, 0.3f)];
        context.Physics.AddConvexHullBody(Node(context, origin + new Vector3(1.5f, 0.6f, 0f)), hullPoints, Vector3.Zero);
        context.Physics.AddDynamicSphereBody(Node(context, origin + new Vector3(3.5f, 0.6f, 0.1f)), 0.3f, 1f, Vector3.Zero);
        fluid.InitialFillHeight = 1f;
        fluid.Advance(0f);
        report("convex hulls and spheres exclude water only within their section",
            fluid.FillAt(new Vector2(1.5f, 0.6f)) == 0f && fluid.FillAt(new Vector2(3.5f, 0.6f)) == 0f
            && fluid.FillAt(new Vector2(2.1f, 0.6f)) == 1f, "");
    }

    private static ManaSceneNode Node(ManaContext context, Vector3 position)
    {
        var node = new ManaSceneNode(context, Matrix4x4.Identity) { Position = position };
        node.UpdateTransform();
        return node;
    }

    private static void Step(ManaFluid2DComponent fluid, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            fluid.Advance(1f / 120f);
        }
    }
}
