using Mana;
using Mana.Code;
using Mana.Code.Levels;
using ManaUI;
using ManaEditor.Code.Assets;
using ManaEditor.Code.Levels;

namespace ManaTests;

/// <summary>
/// Every prefab in Content/ loads, validates and places into a level without a warning -- so a prefab written
/// by hand (or by an agent) as JSON is checked the same way as one the editor saved.
/// </summary>
public static class ContentAssetChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        var prefabs = ManaContentLibrary.List().Where(entry => entry.Kind == "Prefab").ToList();
        var picked = ManaEditor.Code.UI.ManaUi.Inspectors.ModelPicker.Find("lamp.manaprefab", ManaEditor.Code.UI.ManaUi.Inspectors.ModelPicker.Prefabs());
        check("the model picker offers the project's prefabs by the path a level stores", picked.Any(found => found.Reference == "Prefabs/Lamp.manaprefab"),
            string.Join(", ", picked.Select(found => found.Reference)));

        var settings = System.Text.Json.JsonSerializer.SerializeToElement(new object[] { "@Rally/Prefabs/Fox.manaprefab", new[] { "Textures/moss_albedo.jpg" }, "a.b", 3, "" });
        var files = string.Join(", ", ManaLevelAssetPreloader.NamedFiles(settings));
        check("the browser fetches prefabs and pictures a script's settings name", files == "@Rally/Prefabs/Fox.manaprefab, Textures/moss_albedo.jpg, Textures/moss_normal.jpg", files);

        var broken = new List<string>();
        foreach (var entry in prefabs)
        {
            try
            {
                var prefab = ManaPrefab.Load(entry.Path);
                var world = new ManaWorld();
                var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
                world.Context = context;
                // Authored prefabs can contain colliders (tables, tents, platforms).
                context.Physics = new ManaPhysics(context);
                world.DefaultScene = new ManaScene(context) { Name = "Default Scene" };
                world.Scenes.Add(world.DefaultScene);

                var level = new ManaLevel
                {
                    Nodes =
                    [
                        new ManaLevelNode
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            Name = prefab.Name,
                            Kind = ManaLevelSourceKind.Prefab,
                            Prefab = new ManaPrefabReference { AssetId = prefab.Id, AssetPath = ManaContentLibrary.Reference(entry.Path) }
                        }
                    ]
                };
                var result = ManaLevelLoader.Load(level, context, world.DefaultScene, replaceAuthoredNodes: false);
                var instance = result.Nodes.FirstOrDefault(node => node.PrefabLink != null);
                if (instance == null || instance.Children.Count != 1 || result.Warnings.Count > 0)
                {
                    broken.Add($"{entry.RelativePath}: {(instance == null ? "no instance" : $"{instance.Children.Count} roots")} {string.Join("; ", result.Warnings)}");
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or System.Text.Json.JsonException)
            {
                broken.Add($"{entry.RelativePath}: {exception.Message}");
            }
        }

        check("every prefab in Content loads and places into a level without a warning", broken.Count == 0,
            broken.Count == 0 ? $"{prefabs.Count} prefabs" : string.Join(" | ", broken));

        // Assets/Catalog.md is how anyone laying out content finds what there is; a pack missing from it is invisible.
        var assets = Path.Combine(Path.GetDirectoryName(ManaContentLibrary.Root) ?? ".", "Assets");
        var catalog = Path.Combine(assets, "Catalog.md");
        var headings = File.Exists(catalog) ? File.ReadLines(catalog).Select(line => line.TrimEnd()).ToHashSet() : [];
        var missing = Directory.Exists(assets)
            ? Directory.EnumerateFiles(assets, "*.zip").Select(Path.GetFileNameWithoutExtension).Where(pack => !headings.Contains($"## {pack}")).ToList()
            : [];
        check("every pack in Assets/ is in Assets/Catalog.md (python Tools/Assets/catalog_assets.py)", File.Exists(catalog) && missing.Count == 0,
            missing.Count == 0 ? "" : "missing: " + string.Join(", ", missing));
    }
}
