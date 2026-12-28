using System.Numerics;
using Mana;
using Mana.Code;
using Mana.Code.Models;
using Mana.Code.Nodes;
using Mana.Code.Shapes;
using ManaCore.Graphics;
using ManaUI;

namespace ManaTests;

/// <summary>Many moving copies of a few models, drawn as instances (<see cref="ManaCrowd"/>).</summary>
public static class CrowdChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        ManaMeshSceneNode Box(string name, Vector3 at, Vector4 color)
        {
            var node = new ManaMeshSceneNode(context, new ManaShapeMesh(context, builder => builder.Box(Vector3.Zero, Vector3.One, Vector4.One))) { Name = name, Position = at };
            node.MeshRenderer.Material = (Mana.Code.Materials.ManaMaterial)node.MeshRenderer.Material.Clone();
            node.MeshRenderer.Material.Albedo.Value = color;
            return node;
        }
        (ManaSceneNode Root, ManaSceneNode Wheel) Cart(Vector4 paint)
        {
            var root = new ManaSceneNode(context, Matrix4x4.Identity) { Name = "Cart" };
            root.Children.Add(Box("Body", new Vector3(0.0f, 1.0f, 0.0f), paint));
            root.Children.Add(Box("Roof", new Vector3(0.0f, 2.0f, 0.0f), new Vector4(0.0f, 0.0f, 1.0f, 1.0f)));
            var wheel = Box("Wheel", new Vector3(1.0f, 0.0f, 0.0f), new Vector4(0.1f, 0.1f, 0.1f, 1.0f));
            root.Children.Add(wheel);
            return (root, wheel);
        }
        var crowd = new ManaCrowd(new ManaSceneNode(context, Matrix4x4.Identity), "Test");
        var red = Cart(new Vector4(1.0f, 0.0f, 0.0f, 1.0f));
        var green = Cart(new Vector4(0.0f, 1.0f, 0.0f, 1.0f));
        var first = crowd.AddModel(red.Root, [red.Wheel, null]);
        var second = crowd.AddModel(green.Root, [green.Wheel]);
        check("two paints are two bodies and share a wheel", first == 0 && second == 1 && crowd.Meshes == 3, $"{crowd.Meshes} meshes");
        check("the model it was baked from is left as it was", red.Wheel.Components.OfType<MeshRendererComponent>().All(part => part.IsVisible), "");
        List<ManaRenderMeshInstance> Records()
        {
            var records = new List<ManaRenderMeshInstance>();
            crowd.CollectRenderMeshInstances(records, true, 0);
            return records;
        }
        check("an empty crowd draws nothing", Records().Count == 0, "");
        for (var i = 0; i < 300; i++)
        {
            var place = Matrix4x4.CreateTranslation(i * 2.0f, 0.0f, 0.0f);
            crowd.Add(i % 2, place, [Matrix4x4.CreateTranslation(1.0f, 0.0f, 0.0f) * place]);
        }
        var shown = Records();
        check("three hundred are three records", crowd.Count == 300 && shown.Count == 3 && shown.Sum(record => record.Copies!.Count) == 600, $"{shown.Count} records");
        var body = shown.First(record => record.MeshData.Colors.Any(color => color.X > 0.9f && color.Y < 0.1f));
        check("a body has its parts' colours and not its wheel", body.MeshData.Colors.Any(color => color.Z > 0.9f) && body.MeshData.Positions.All(at => at.Y > 0.4f), "");
        var wheels = shown.First(record => record.Copies!.Count == 300);
        check("a wheel is baked about its own middle", wheels.MeshData.Positions.All(at => at.Length() < 1.0f), "");
        check("in patches small enough to leave out", body.Copies!.Clusters.Count > 5, $"{body.Copies.Clusters.Count}");
        crowd.Clear();
        crowd.Add(0, Matrix4x4.Identity, [Matrix4x4.Identity], 0.5f);
        crowd.Add(0, Matrix4x4.Identity, [Matrix4x4.Identity], 0.0f);
        shown = Records();
        check("they are placed anew each time, dithered when faint and left out when unseen",
            shown.Count == 2 && shown.All(record => record.Copies!.Count == 1 && record.Copies.Clusters[0].Fade == 0.5f), $"{shown.Count}");
    }
}
