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
                Check($"{season} {species} is light enough to strew", near.Indexes.Length / 3 < 700, $"{near.Indexes.Length / 3} triangles");
            }
        }
        var oak = new ManaPlantSettings(ManaPlantSpecies.Oak);
        Check("alike plants share a mesh", ReferenceEquals(ManaPlantMesher.Mesh(oak), ManaPlantMesher.Mesh(oak)));
        Check("another seed grows another", ManaPlantMesher.Mesh(oak).GeometryHash != ManaPlantMesher.Mesh(oak with { Seed = 2 }).GeometryHash);
        Check("a height is kept to", MathF.Abs(ManaPlantMesher.Mesh(oak with { Height = 12.0f }).Bounds.Max.Y - 12.0f) < 2.4f);
        Strewing(Check);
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
        field.Show((0, 0), 0.0f);
        Check("a hidden cell is gone", Records().Count == 1);
    }
}
