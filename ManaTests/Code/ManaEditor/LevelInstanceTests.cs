using System.Numerics;
using Mana;
using Mana.Code;
using Mana.Code.Levels;
using Mana.Code.Nodes;
using ManaEditor.Code.Levels;
using ManaUI;

namespace ManaTests;

/// <summary>
/// A level placed in another (a Level node: a town made of its locations): its nodes load beneath the instance with
/// its origin on the instance's position and turning with it, saving keeps only the reference, a level that would
/// place itself is refused, and a missing level keeps its reference.
/// </summary>
public static class LevelInstanceChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> report)
    {
        void check(string what, bool ok, string detail = "") => report(what, ok, detail);

        var folder = Path.Combine(Path.GetTempPath(), "mana-level-instances-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            // A "location": one group at the story stage's centre, a marker 2 m to its +X.
            var location = Path.Combine(folder, "Location.manalevel");
            File.WriteAllText(location, new ManaLevel
            {
                Name = "Location",
                Nodes =
                [
                    new ManaLevelNode
                    {
                        Name = "Set", Kind = ManaLevelSourceKind.Group, Position = [48, 0, 48],
                        Children = [new ManaLevelNode { Name = "Marker", Kind = ManaLevelSourceKind.Group, Position = [2, 0, 0] }],
                    },
                    new ManaLevelNode { Name = "Location start", Kind = ManaLevelSourceKind.PlayerStart, Position = [48, 0, 50] },
                ],
            }.ToJson());

            // The town places it twice: as it is, and turned a quarter round, each with its stage centre on its spot.
            var town = new ManaLevel
            {
                Name = "Town",
                Nodes =
                [
                    new ManaLevelNode { Name = "Here", Kind = ManaLevelSourceKind.Level, Level = location, LevelOrigin = [48, 0, 48], Position = [100, 0, 100] },
                    new ManaLevelNode
                    {
                        Name = "Turned", Kind = ManaLevelSourceKind.Level, Level = location, LevelOrigin = [48, 0, 48], Position = [120, 0, 100],
                        Rotation = [0, MathF.PI / 2, 0],
                    },
                ],
            };
            var context = CreateContext();
            var scene = context.World.DefaultScene;
            var result = ManaLevelLoader.Load(town, context, scene);
            UpdateAll(scene);
            var markers = Find(scene, "Marker");
            check("a placed level's nodes load beneath it", markers.Count == 2, $"{markers.Count} markers; warnings: {string.Join(" | ", result.Warnings)}");
            if (markers.Count == 2)
            {
                var straight = markers[0].WorldTransform.Translation;
                var turned = markers[1].WorldTransform.Translation;
                check("its origin lands on the instance's position", Near(straight, new Vector3(102, 0, 100)), $"{straight}");
                check("and it turns about that origin with the instance", Near(turned, new Vector3(120, 0, 98)), $"{turned}");
            }
            check("the placed level's player start stays its own", result.PlayerStart == null && Find(scene, "Location start").Count == 0);

            var saved = ManaLevelCapture.CaptureScene(context.World, scene, "Town", includeCamera: false);
            check("saving keeps only the references", saved.Nodes.Count == 2 && saved.Nodes.All(n => n.Kind == ManaLevelSourceKind.Level && n.Children == null)
                && saved.Nodes[0].Level == location && saved.Nodes[0].LevelOrigin is [48, 0, 48],
                string.Join(", ", saved.Nodes.Select(n => $"{n.Name}:{n.Kind}:{n.Level}")));

            // A level that places itself is refused, not loaded for ever.
            var loop = Path.Combine(folder, "Loop.manalevel");
            File.WriteAllText(loop, new ManaLevel
            {
                Name = "Loop",
                Nodes = [new ManaLevelNode { Name = "Me again", Kind = ManaLevelSourceKind.Level, Level = loop }],
            }.ToJson());
            var loopContext = CreateContext();
            var loopResult = ManaLevelLoader.Load(ManaLevel.Load(loop), loopContext, loopContext.World.DefaultScene);
            check("a level that would place itself is refused with a warning", loopResult.Warnings.Any(w => w.Contains("inside itself")),
                string.Join(" | ", loopResult.Warnings));

            // A missing level keeps its reference for when it comes back.
            var missingContext = CreateContext();
            var missing = new ManaLevel { Name = "Gap", Nodes = [new ManaLevelNode { Name = "Gone", Kind = ManaLevelSourceKind.Level, Level = Path.Combine(folder, "Nowhere.manalevel") }] };
            var missingResult = ManaLevelLoader.Load(missing, missingContext, missingContext.World.DefaultScene);
            var kept = ManaLevelCapture.CaptureScene(missingContext.World, missingContext.World.DefaultScene, "Gap", includeCamera: false);
            check("a missing level warns and keeps its reference", missingResult.Warnings.Any(w => w.Contains("no level")) && kept.Nodes.Single().Level == missing.Nodes[0].Level);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static ManaContext CreateContext()
    {
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        world.DefaultScene = new ManaScene(context) { Name = "Default Scene" };
        world.Scenes.Add(world.DefaultScene);
        return context;
    }

    private static void UpdateAll(ManaScene scene)
    {
        foreach (var node in scene.Children)
        {
            node.UpdateTransform();
        }
    }

    private static List<ManaSceneNode> Find(ManaScene scene, string name)
    {
        var found = new List<ManaSceneNode>();
        void Walk(ManaSceneNode node)
        {
            if (node.Name == name)
            {
                found.Add(node);
            }
            foreach (var child in node.Children)
            {
                Walk(child);
            }
        }
        foreach (var node in scene.Children)
        {
            Walk(node);
        }
        return found;
    }

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-3f;
}
