using System.Numerics;
using Mana;
using Mana.Code;
using Mana.Code.Components;
using Mana.Code.Nodes;
using Mana.Code.Vegetation;
using ManaCore.Graphics;
using ManaUI;

namespace ManaTests;

/// <summary>Grown plants (<see cref="ManaPlantMesher"/>) and strewing copies of them (<see cref="ManaCopyField"/>).</summary>
public static class PlantChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        foreach (var species in Enum.GetValues<ManaPlantSpecies>())
        {
            foreach (var season in Enum.GetValues<ManaPlantSeason>())
            {
                var settings = new ManaPlantSettings(species, season, 3);
                var near = ManaPlantMesher.Mesh(settings);
                var far = ManaPlantMesher.Mesh(settings with { Far = true });
                var (min, max) = near.Bounds;
                var tall = ManaPlantMesher.NaturalHeight(species);
                Check($"{season} {species} is a sound mesh", near.Indexes.Length > 0 && near.Indexes.Length % 3 == 0
                    && near.Indexes.All(index => index < near.Positions.Length) && near.Normals.Length == near.Positions.Length
                    && near.Positions.All(at => float.IsFinite(at.X + at.Y + at.Z)));
                Check($"{season} {species} stands on its foot, about as tall as its kind", min.Y > -0.35f && max.Y > tall * 0.7f && max.Y < tall * 1.3f, $"{min.Y:0.00} to {max.Y:0.00}, kind {tall}");
                Check($"{season} {species} is lighter from afar", far.Indexes.Length < near.Indexes.Length, $"{far.Indexes.Length / 3} and {near.Indexes.Length / 3} triangles");
                Check($"{season} {species} is light enough to strew", near.Indexes.Length / 3 < 1300, $"{near.Indexes.Length / 3} triangles");
            }
        }
        var oak = new ManaPlantSettings(ManaPlantSpecies.Oak);
        Check("alike plants share a mesh", ReferenceEquals(ManaPlantMesher.Mesh(oak), ManaPlantMesher.Mesh(oak)));
        Check("another seed grows another", ManaPlantMesher.Mesh(oak).GeometryHash != ManaPlantMesher.Mesh(oak with { Seed = 2 }).GeometryHash);
        Check("a height is kept to", MathF.Abs(ManaPlantMesher.Mesh(oak with { Height = 12.0f }).Bounds.Max.Y - 12.0f) < 2.4f);
        Copying(Check);
        Strewing(Check);
    }

    // A game's models are read once and placed as copies: the copies are plants too, each to be made its own variant.
    private static void Copying(Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        var prefab = new ManaSceneNode(context, Matrix4x4.Identity);
        var plant = new ManaPlantComponent(prefab) { Species = ManaPlantSpecies.Maple, Seed = 5, Variants = 3 };
        prefab.Components.Add(plant);
        plant.Grow(far: true);
        var model = Mana.Code.Models.ManaModel.FromNode("Maple", prefab);
        ManaSceneNode Place() => model.Instantiate(context, "Maple", Matrix4x4.Identity);
        ulong Shape(ManaSceneNode node)
        {
            var parts = new List<ManaRenderMeshInstance>();
            node.UpdateTransform();
            node.CollectRenderMeshInstances(parts);
            return parts.Single().MeshData.GeometryHash;
        }
        var maple = new ManaPlantSettings(ManaPlantSpecies.Maple, Seed: 5);
        var first = Place();
        Check("a copied tree is still a plant with its variants", ManaPlantComponent.VariantsIn(first) == 3);
        Check("and grows in full, however the first one stood", Shape(first) == ManaPlantMesher.Mesh(maple).GeometryHash);
        var second = Place();
        Check("a copy can be another variant", ManaPlantComponent.GrowTemplate(second, 1) && Shape(second) == ManaPlantMesher.Mesh(maple with { Seed = 6 }).GeometryHash);
        var far = Place();
        Check("or the coarse build", ManaPlantComponent.GrowTemplate(far, 0, far: true) && Shape(far) == ManaPlantMesher.Mesh(maple with { Far = true }).GeometryHash);
        Check("and leaves the others as they were", Shape(first) == ManaPlantMesher.Mesh(maple).GeometryHash);
    }

    private static void Strewing(Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        ManaSceneNode Grown(bool far)
        {
            var node = new ManaSceneNode(context, Matrix4x4.Identity);
            node.Components.Add(new ManaPlantComponent(node));
            ManaPlantComponent.GrowTemplate(node, far: far);
            return node;
        }
        var field = new ManaCopyField("Test");
        var template = field.AddTemplate(Grown(false), Grown(true), sway: 1.0f);
        for (var i = 0; i < 1000; i++)
        {
            field.Add((i / 500, 0), template, Matrix4x4.CreateTranslation(100.0f + i, 0.0f, 100.0f));
        }
        List<ManaRenderMeshInstance> Records()
        {
            var records = new List<ManaRenderMeshInstance>();
            field.Collect(records, true, 0);
            return records;
        }
        Check("nothing draws before it is shown", Records().Count == 0);
        field.Show((0, 0), 1.0f);
        field.Show((1, 0), 0.5f, far: true);
        var shown = Records();
        Check("a thousand trees are one record for each build", shown.Count == 2 && shown.Sum(record => record.Copies?.Count ?? 0) == 1000, $"{shown.Count} records");
        Check("in clusters small enough to leave out", shown.All(record => record.Copies?.Clusters.All(part => part.Cluster.Places.Length <= 40) == true));
        Check("the far ones coarser and fading", shown.Select(record => record.MeshData.Indexes.Length).Distinct().Count() == 2
            && shown.Count(record => record.Copies?.Clusters.All(part => part.Fade == 0.5f) == true) == 1);
        var data = shown[0].MeshData;
        Check("the wind bends the crown and not the foot", shown[0].Sway == 1.0f && data.Colors.Max(color => color.W) > 0.99f
            && data.Colors.Where((_, i) => data.Positions[i].Y <= 0.01f).All(color => color.W < 0.01f));
        var clearing = new ManaCopyField("Clearing");
        clearing.Add((0, 0), clearing.AddTemplate(Grown(false), clearsViewAbove: 1.0f), Matrix4x4.CreateScale(2.0f) * Matrix4x4.CreateTranslation(5.0f, 3.0f, 0.0f));
        clearing.Show((0, 0), 1.0f);
        var cleared = new List<ManaRenderMeshInstance>();
        clearing.Collect(cleared, true, 0);
        var stand = cleared[0].Copies!.Clusters[0].Cluster.Stands![0];
        Check("a tree that clears the view says where it stands and how far it reaches", cleared[0].ClearsViewAbove == 1.0f
            && new Vector3(stand.X, stand.Y, stand.Z) == new Vector3(5.0f, 3.0f, 0.0f) && stand.W > 0.2f && shown[0].Copies!.Clusters[0].Cluster.Stands == null, $"{stand}");
        var camera = new ManaCameraData(Matrix4x4.Identity, Matrix4x4.Identity, Vector3.Zero, 0.1f, 100.0f) { Subject = new Vector3(10.0f, 0.0f, 0.0f) };
        float Hidden(float x, float z) => ManaViewClearing.Share(camera, new Vector4(x, 0.0f, z, 1.0f));
        Check("a tree in the way is mostly dithered", Hidden(5.0f, 0.0f) == ManaViewClearing.MostHidden && Hidden(5.0f, 1.9f) == ManaViewClearing.MostHidden);
        Check("one beside the view or behind the subject is not", Hidden(5.0f, 4.1f) == 0.0f && Hidden(12.1f, 0.0f) == 0.0f, $"{Hidden(5.0f, 4.1f)} {Hidden(12.1f, 0.0f)}");
        Check("and it goes gradually", Hidden(5.0f, 3.0f) is > 0.2f and < 0.7f, $"{Hidden(5.0f, 3.0f)}");
        Check("nothing is without a subject", ManaViewClearing.Share(camera with { Subject = null }, new Vector4(5.0f, 0.0f, 0.0f, 1.0f)) == 0.0f);
        field.Show((0, 0), 0.0f);
        Check("a hidden cell is gone", Records().Count == 1);
        Rounds(Check);
    }

    // A planter of balls: drawn as one mesh, each ball cut to its size, and coarser from the distance it asks for.
    private static void Rounds(Action<string, bool, string> check)
    {
        void Check(string what, bool good, string detail = "") => check(what, good, detail);
        var context = new ManaContext(null!, null!, new ManaWorld()) { DeferGpuUploads = true };
        context.World.Context = context;
        ManaSceneNode Planter()
        {
            var scene = new ManaScene(context);
            var shapes = new Mana.Code.Shapes.ManaShapeFactory(context, scene);
            var root = new ManaSceneNode(context, Matrix4x4.Identity);
            ManaSceneNode[] parts =
            [
                shapes.AddCube(Vector3.Zero, new Vector4(0.9f, 0.8f, 0.7f, 1.0f), Vector3.One),
                shapes.AddIsoSphere(new Vector3(0.0f, 1.0f, 0.0f), new Vector4(0.2f, 0.5f, 0.4f, 1.0f), new Vector3(0.6f)),
                shapes.AddIsoSphere(new Vector3(0.0f, 1.5f, 0.0f), new Vector4(1.0f, 0.4f, 0.6f, 1.0f), new Vector3(0.2f))
            ];
            scene.Children.Clear();
            foreach (var part in parts)
            {
                root.Children.Add(part);
            }
            return root;
        }
        var near = Planter();
        var far = Planter();
        Check("a prefab says whether it has round shapes", Mana.Code.Shapes.ManaSphereDetail.Fit(near, false) && Mana.Code.Shapes.ManaSphereDetail.Fit(far, true)
            && !Mana.Code.Shapes.ManaSphereDetail.Fit(new ManaSceneNode(context, Matrix4x4.Identity), false));
        var separate = new List<ManaRenderMeshInstance>();
        near.CollectRenderMeshInstances(separate);
        var field = new ManaCopyField("Planters");
        field.Add((0, 0), field.AddTemplate(near, far, farFrom: 100.0f), Matrix4x4.CreateTranslation(3.0f, 0.0f, 0.0f));
        List<ManaRenderMeshInstance> At(float distance)
        {
            field.Show((0, 0), 1.0f, distance: distance);
            var records = new List<ManaRenderMeshInstance>();
            field.Collect(records, true, 0);
            return records;
        }
        var close = At(20.0f);
        var off = At(150.0f);
        Check("its parts are drawn as one mesh", close.Count == 1 && close[0].Copies!.Count == 1, $"{close.Count}");
        Check("with a ball of 320 triangles, a small one of 80 and the box", close[0].MeshData.Indexes.Length / 3 == 320 + 80 + 12, $"{close[0].MeshData.Indexes.Length / 3}");
        Check("and coarser ones from the distance it asked for", off[0].MeshData.Indexes.Length / 3 == 80 + 80 + 12, $"{off[0].MeshData.Indexes.Length / 3}");
        var wanted = separate[1].Albedo;
        if (separate[1].MeshData.Colors.Length > 0)
        {
            wanted *= separate[1].MeshData.Colors[0];
        }
        var joined = close[0].MeshData;
        Check("each part keeps its colour", joined.Colors.Any(color => Vector4.Distance(color, wanted) < 0.001f) && close[0].Albedo == Vector4.One);
        var (low, high) = joined.Bounds;
        var bounds = separate.Select(part => part.MeshData.WorldBounds(part.WorldTransform)).ToArray();
        Check("and its place", Vector3.Distance(low, bounds.Select(b => b.Min).Aggregate(Vector3.Min)) < 0.001f
            && Vector3.Distance(high, bounds.Select(b => b.Max).Aggregate(Vector3.Max)) < 0.001f, $"{low} {high}");
        var turned = Matrix4x4.CreateScale(2.0f, 1.0f, 0.5f) * Matrix4x4.CreateRotationX(0.7f) * Matrix4x4.CreateRotationY(1.1f) * Matrix4x4.CreateTranslation(4.0f, 5.0f, 6.0f);
        var box = separate[0].MeshData;
        var placed = Enumerable.Range(0, 8).Select(k => Vector3.Transform(new Vector3((k & 1) == 0 ? box.Bounds.Min.X : box.Bounds.Max.X,
            (k & 2) == 0 ? box.Bounds.Min.Y : box.Bounds.Max.Y, (k & 4) == 0 ? box.Bounds.Min.Z : box.Bounds.Max.Z), turned)).ToArray();
        var (from, to) = box.WorldBounds(turned);
        Check("a turned box's bounds hold its eight corners and no more", Vector3.Distance(from, placed.Aggregate(Vector3.Min)) < 0.001f
            && Vector3.Distance(to, placed.Aggregate(Vector3.Max)) < 0.001f, $"{from} {to}");
    }
}
