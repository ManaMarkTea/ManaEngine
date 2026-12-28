using System.Text.Json;
using System.Numerics;
using Mana;
using Mana.Code;
using Mana.Code.Components;
using Mana.Code.Nodes;
using ManaCore.Graphics;
using ManaUI;

namespace ManaTests;

/// <summary><see cref="ManaScatterComponent"/>'s placements on a terrain: by paint layer, off steep ground, from the seed.</summary>
public static class ScatterChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;

        // 32 m square, all grass, with a rock patch of radius 4 m painted at its centre.
        var terrain = new ManaTerrainNode(context, 65, 65, 0.5f);
        terrain.Apply(new ManaTerrainDab(ManaTerrainBrush.Paint, 0.0f, 0.0f, 4.0f, 1.0f, 0.0f, Layer: 2));
        var scatter = new ManaScatterComponent(terrain) { Models = ["a", "b"], Layer = ManaTerrainLayer.Rock, Density = 1.0f, MinimumPaint = 0.5f };

        var rocks = scatter.Plan().ToList();
        var area = MathF.PI * 4.0f * 4.0f;
        Check("copies grow where their layer is painted, about as dense as asked",
            rocks.Count > area * 0.6f && rocks.Count < area * 1.4f, $"{rocks.Count} in {area:0} m2");
        Check("and nowhere else",
            rocks.All(rock => new Vector2(rock.Transform.Translation.X, rock.Transform.Translation.Z).Length() < 4.6f));
        Check("each copy stands on the ground",
            rocks.All(rock => MathF.Abs(rock.Transform.Translation.Y - terrain.HeightAt(rock.Transform.Translation.X, rock.Transform.Translation.Z)) < 1e-4f));
        Check("both models are used", rocks.Any(rock => rock.Model == 0) && rocks.Any(rock => rock.Model == 1));
        Check("the same seed grows the same copies",
            scatter.Plan().Select(rock => rock.Transform).SequenceEqual(rocks.Select(rock => rock.Transform)));
        scatter.Seed = 2;
        Check("another seed grows others", !scatter.Plan().Select(rock => rock.Transform).SequenceEqual(rocks.Select(rock => rock.Transform)));

        scatter.MaximumCount = 5;
        Check("the cap holds", scatter.Plan().Count() == 5);
        scatter.MaximumCount = 5000;

        // A slope steeper than the limit (about 63 degrees) is left bare.
        terrain.SetHeights((x, z) => x * 2.0f);
        scatter.MaximumSlope = 45.0f;
        Check("steep ground stays bare", !scatter.Plan().Any());
        scatter.MaximumSlope = 70.0f;
        Check("and is grown on when the limit allows it", scatter.Plan().Any());

        scatter.FollowSlope = 0.0f;
        Check("upright copies stay upright on a slope",
            scatter.Plan().All(rock => Vector3.TransformNormal(Vector3.UnitY, rock.Transform) is var up && MathF.Abs(up.X) < 1e-3f && MathF.Abs(up.Z) < 1e-3f));
        scatter.FollowSlope = 1.0f;
        Check("leaning copies lean with it",
            scatter.Plan().All(rock => MathF.Abs(Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, rock.Transform)).X) > 0.5f));

        Drawing(Check);
    }

    // Copies are instances, not nodes: a record for each part of a model, moved with the terrain, thinned by distance.
    private static void Drawing(Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        var terrain = new ManaTerrainNode(context, 65, 65, 0.5f);
        terrain.Apply(new ManaTerrainDab(ManaTerrainBrush.Paint, 0.0f, 0.0f, 6.0f, 1.0f, 0.0f, Layer: 2));
        var scatter = new ManaScatterComponent(terrain) { Models = ["Prefabs/Target Practice/Pea.manaprefab"], Layer = ManaTerrainLayer.Rock, Density = 1.0f };
        terrain.Components.Add(scatter);
        Check("a level that saved its layer as a number still reads it",
            JsonSerializer.Deserialize<ManaTerrainLayer>("2", ManaEditor.Code.Levels.ManaLevel.SerializerOptions) == ManaTerrainLayer.Rock
                && JsonSerializer.Deserialize<ManaTerrainLayer>("\"Rock\"", ManaEditor.Code.Levels.ManaLevel.SerializerOptions) == ManaTerrainLayer.Rock);
        var childrenBefore = terrain.Children.Count;
        scatter.Rebuild();

        var records = new List<ManaRenderMeshInstance>();
        List<ManaRenderMeshInstance> Copies()
        {
            var meshes = new List<ManaRenderMeshInstance>();
            terrain.CollectRenderMeshInstances(meshes);
            records = meshes.Where(mesh => mesh.Copies != null).ToList();
            return records.SelectMany(mesh => mesh.Separate()).OrderBy(mesh => mesh.WorldTransform.Translation.X).ToList();
        }

        var copies = Copies();
        var count = scatter.Count;
        Check("every copy is drawn", count > 50 && copies.Count >= count && copies.Count % count == 0, $"{copies.Count} parts for {count} copies");
        Check("without a node for each", terrain.Children.Count == childrenBefore, $"{terrain.Children.Count} children, {childrenBefore} before");
        Check("in one record for each part, not each copy", records.Count == copies.Count / count, $"{records.Count} records");
        var bounds = records[0].WorldBounds();
        Check("whose box holds every copy", records[0].Separate().All(copy => copy.WorldTransform.Translation is var at
            && at.X >= bounds.Min.X - 0.5f && at.X <= bounds.Max.X + 0.5f && at.Z >= bounds.Min.Z - 0.5f && at.Z <= bounds.Max.Z + 0.5f));
        var clusters = records[0].Copies?.Clusters.Select(shown => shown.Cluster).ToList() ?? [];
        Copies();
        Check("the same clusters while nothing moves", clusters.SequenceEqual(records[0].Copies?.Clusters.Select(shown => shown.Cluster) ?? []));

        terrain.Position = new Vector3(100.0f, 0.0f, 0.0f);
        terrain.UpdateTransform();
        var moved = Copies();
        Check("they move with the terrain", moved.Zip(copies).All(pair => MathF.Abs(pair.First.WorldTransform.Translation.X - pair.Second.WorldTransform.Translation.X - 100.0f) < 1e-3f));

        var camera = new CameraComponent(new ManaSceneNode(context, Matrix4x4.CreateTranslation(100.0f, 1.0f, 0.0f)));
        camera.Owner.UpdateTransform();
        world.MainCamera = camera;
        scatter.FadeDistance = 4.0f;
        scatter.Rebuild();
        var near = Copies();
        Check("a fade distance draws only the near ones", near.Count > 0 && near.Count < moved.Count / 2, $"{near.Count} of {moved.Count}");
        Check("thinning those at its edge", records.Any(record => record.Copies?.Clusters.Any(shown => shown.Fade is > 0.0f and < 1.0f) == true));

        // Trunks: a box body per copy, standing where it stands, gone again when turned off.
        context.Physics = new ManaPhysics(context);
        scatter.Colliders = true;
        scatter.ColliderWidth = 0.4f;
        scatter.Rebuild();
        var bodies = context.Physics.PhysicsMap.Values.Where(body => body.Owner.Name == "Scatter Collider").ToList();
        Check("colliders give each copy a trunk", scatter.ColliderCount == scatter.Count && bodies.Count == scatter.Count, $"{bodies.Count} for {scatter.Count}");
        var feet = scatter.Plan().Select(placement => Vector3.Transform(placement.Transform.Translation, terrain.WorldTransform)).ToList();
        Check("each at the foot of its copy", bodies.All(body => feet.Any(foot => Vector3.Distance(foot, body.Owner.WorldTransform.Translation) < 1e-3f)));
        Check("as wide as asked", bodies.All(body => body.Shape is BepuPhysics.Collidables.Box { Width: 0.4f }));
        scatter.Colliders = false;
        scatter.Rebuild();
        Check("and taken away with them", scatter.ColliderCount == 0
            && !context.Physics.PhysicsMap.Values.Any(body => body.Owner.Name == "Scatter Collider"));
    }
}
