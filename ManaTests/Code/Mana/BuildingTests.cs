using System.Numerics;
using Mana;
using Mana.Code;
using Mana.Code.Buildings;
using Mana.Code.Components;
using Mana.Code.Nodes;
using Mana.Code.Shapes;
using ManaCore.Graphics;
using ManaUI;

namespace ManaTests;

/// <summary>Buildings put up from settings (<see cref="ManaBuildingMesher"/>), and the shape meshes they are made with.</summary>
public static class BuildingChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        foreach (var style in Enum.GetValues<ManaBuildingStyle>())
        {
            for (var seed = 1; seed <= 8; seed++)
            {
                var made = ManaBuildingMesher.Mesh(new ManaBuildingSettings(style, seed));
                var sound = new[] { made.Solid, made.Glow }.All(mesh => mesh.Indexes.Length % 3 == 0 && mesh.Indexes.All(index => index < mesh.Positions.Length)
                    && mesh.Positions.All(at => float.IsFinite(at.X + at.Y + at.Z)) && mesh.Normals.All(normal => MathF.Abs(normal.Length() - 1.0f) < 0.01f));
                Check($"{style} {seed} is a sound mesh", sound && made.Solid.Indexes.Length > 0);
                var (min, max) = made.Solid.Bounds;
                Check($"{style} {seed} covers its size and stands in the ground", min.Y < 0.0f && max.Y >= made.Size.Y && max.X - min.X >= made.Size.X && max.Z - min.Z >= made.Size.Z, $"{min} to {max}, size {made.Size}");
                Check($"{style} {seed} is light enough for a street of them", (made.Solid.Indexes.Length + made.Glow.Indexes.Length) / 3 < 9000, $"{(made.Solid.Indexes.Length + made.Glow.Indexes.Length) / 3} triangles");
            }
        }
        var hotel = new ManaBuildingSettings(ManaBuildingStyle.Hotel);
        var plain = ManaBuildingMesher.Mesh(hotel);
        Check("alike buildings share their meshes", ReferenceEquals(plain, ManaBuildingMesher.Mesh(hotel)));
        Check("another seed puts up another", plain.Solid.GeometryHash != ManaBuildingMesher.Mesh(hotel with { Seed = 2 }).Solid.GeometryHash);
        var asked = ManaBuildingMesher.Mesh(hotel with { Width = 20.0f, Depth = 9.0f, Floors = 5 });
        Check("a size asked for is kept to", asked.Size.X == 20.0f && asked.Size.Z == 9.0f && asked.Size.Y > plain.Size.Y * 0.5f, $"{asked.Size}");
        Check("more floors are taller", ManaBuildingMesher.Mesh(hotel with { Floors = 9 }).Size.Y > asked.Size.Y);
        var red = ManaBuildingMesher.Mesh(hotel with { Colors = "ff0000" });
        Check("its walls take the colour asked for", red.Solid.Colors.Any(color => color is { X: 1.0f, Y: 0.0f, Z: 0.0f }));
        Check("no windows are lit when none should be", ManaBuildingMesher.Mesh(new ManaBuildingSettings(ManaBuildingStyle.House) { Lit = 0.0f }).Glow.Indexes.Length == 0);
        Placing(Check);
        Shapes(Check);
    }

    private static ManaContext Context()
    {
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        return context;
    }

    private static void Placing(Action<string, bool, string> check)
    {
        var context = Context();
        var node = new ManaSceneNode(context, Matrix4x4.Identity);
        var building = new ManaBuildingComponent(node) { Style = ManaBuildingStyle.Tower, Seed = 4 };
        node.Components.Add(building);
        building.Build();
        check("a building is two draws", node.Children.Count == 2 && node.Children.All(child => child.IsEditorTransient), $"{node.Children.Count}");
        var copy = Mana.Code.Models.ManaModel.FromNode("Tower", node).Instantiate(context, "Tower", Matrix4x4.Identity);
        check("a game's copy of a prefab is a building too, once", copy.GetComponent<ManaBuildingComponent>() is { Seed: 4 } && copy.Children.Count == 2, $"{copy.Children.Count}");
        building.OnRemoved();
        check("taken away, it leaves nothing behind", node.Children.Count == 0, "");
    }

    // The builder keeps alike corners once; what is drawn must not change by it.
    private static void Shapes(Action<string, bool, string> check)
    {
        var context = Context();
        var color = new Vector4(0.2f, 0.4f, 0.6f, 1.0f);
        Vector3[] corners = [new(0.1f, 0.0f, 0.3f), new(7.3f, 0.0f, 0.2f), new(7.1f, 0.0f, 5.7f), new(0.3f, 0.0f, 5.9f)];
        ManaMeshCpuData Data(Action<ManaShapeMeshBuilder> build) => new ManaShapeMesh(context, build).GetOrCreateCpuData();
        var up = Data(b => b.Quad(corners[0], corners[1], corners[2], corners[3], color, Vector3.UnitY));
        var down = Data(b => b.Quad(corners[0], corners[1], corners[2], corners[3], color, -Vector3.UnitY));
        check("a flat quad is four corners and two triangles", up.Positions.Length == 4 && up.Indexes.Length == 6, $"{up.Positions.Length}, {up.Indexes.Length}");
        bool Faces(ManaMeshCpuData mesh, float way)
        {
            for (var i = 0; i < mesh.Indexes.Length; i += 3)
            {
                var a = mesh.Positions[mesh.Indexes[i]];
                var normal = Vector3.Cross(mesh.Positions[mesh.Indexes[i + 1]] - a, mesh.Positions[mesh.Indexes[i + 2]] - a);
                if (normal.Y * way <= 0.0f || mesh.Normals[mesh.Indexes[i]].Y * way < 0.99f)
                {
                    return false;
                }
            }
            return true;
        }
        check("it faces the way it is asked to, up or down", Faces(up, 1.0f) && Faces(down, -1.0f), "");
        var bent = Data(b => b.Quad(corners[0], corners[1], corners[2] + Vector3.UnitY, corners[3], color, Vector3.UnitY));
        check("a bent quad keeps a crease", bent.Positions.Length == 6, $"{bent.Positions.Length}");
        var two = Data(b =>
        {
            b.Triangle(corners[0], corners[1], corners[2], color, Vector3.UnitY);
            b.Triangle(corners[0], corners[2], corners[3], Vector4.One, Vector3.UnitY);
        });
        check("colours do not run together", two.Positions.Length == 6, $"{two.Positions.Length}");
        const int across = 60;
        var ground = Data(b =>
        {
            for (var x = 0; x < across; x++)
            {
                for (var z = 0; z < across; z++)
                {
                    b.Quad(new Vector3(x, 0, z), new Vector3(x + 1, 0, z), new Vector3(x + 1, 0, z + 1), new Vector3(x, 0, z + 1), color, Vector3.UnitY);
                }
            }
        });
        check("smooth ground has one corner per crossing", ground.Positions.Length == (across + 1) * (across + 1) && ground.Indexes.Length == across * across * 6, $"{ground.Positions.Length}");
        check("shapes carry no picture coordinates", ground.TextureCoordinates0.Length == 0 && ground.TextureCoordinates1.Length == 0, "");
        check("alike spheres share their geometry", ReferenceEquals(new ManaSphere(context, color, 0.5f).CpuData, new ManaSphere(context, Vector4.One, 0.5f).CpuData)
            && !ReferenceEquals(new ManaSphere(context, color, 0.5f).CpuData, new ManaSphere(context, color, 0.6f).CpuData), "");
        check("alike balls share theirs by colour too", ReferenceEquals(new ManaIsoSphere(context, color, 0.5f).CpuData, new ManaIsoSphere(context, color, 0.5f).CpuData)
            && !ReferenceEquals(new ManaIsoSphere(context, color, 0.5f).CpuData, new ManaIsoSphere(context, Vector4.One, 0.5f).CpuData), "");
    }
}
