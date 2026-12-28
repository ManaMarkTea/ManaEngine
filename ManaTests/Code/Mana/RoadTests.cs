using System.Numerics;
using Mana;
using Mana.Code;
using Mana.Code.Components;
using Mana.Code.Nodes;
using Mana.Code.Roads;
using ManaUI;

namespace ManaTests;

/// <summary>Roads: the path through the points, its lanes and height over the ground, and the meshes laid from it.</summary>
public static class RoadChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);

        // ---- The path ----
        ManaRoadKnot[] knots = [new(new Vector3(0, 0, 0), 2), new(new Vector3(60, 0, 10), 4), new(new Vector3(120, 0, 0), 3)];
        var path = ManaRoadPath.Build(knots, new ManaRoadPathSettings())!;
        Check("a road reaches its first and last points",
            Vector3.Distance(path.Centers[0], knots[0].Position) < 0.01f && Vector3.Distance(path.Centers[^1], knots[2].Position) < 0.01f);
        Check("and passes through the one between", path.Centers.Min(at => Vector3.Distance(at, knots[1].Position)) < 0.6f);
        var steps = path.Centers.Zip(path.Centers.Skip(1), Vector3.Distance).ToList();
        Check("its samples are evenly spaced", steps.Min() > 0.9f && steps.Max() < 1.1f, $"{steps.Min():0.00} to {steps.Max():0.00}");
        Check("it is as wide as its lanes", MathF.Abs(path.Widths[0] - 7.0f) < 0.01f && MathF.Abs(path.Widths[^1] - 10.5f) < 0.01f);
        Check("and widens gradually", path.Widths.Zip(path.Widths.Skip(1), (a, b) => MathF.Abs(a - b)).Max() < 0.6f);
        Check("one point is no road", ManaRoadPath.Build([knots[0]], new ManaRoadPathSettings()) == null);
        Check("nor are two in one place", ManaRoadPath.Build([knots[0], knots[0]], new ManaRoadPathSettings()) == null);

        Check("two lanes part in the middle", new ManaRoadLanes(2, 2, 0.0f).Dividers().SequenceEqual([0.0f]));
        Check("four have three lines", new ManaRoadLanes(4, 4, 1.0f).Dividers().SequenceEqual([-1.0f, 0.0f, 1.0f]));
        Check("two becoming four keep the middle one", new ManaRoadLanes(2, 4, 0.5f).Dividers().SequenceEqual([0.0f]));
        Check("two becoming three share none", !new ManaRoadLanes(2, 3, 0.5f).Dividers().Any());

        ManaRoadKnot[] ring = [new(new Vector3(0, 0, 0)), new(new Vector3(40, 0, 0)), new(new Vector3(40, 0, 40)), new(new Vector3(0, 0, 40))];
        var loop = ManaRoadPath.Build(ring, new ManaRoadPathSettings { Loop = true })!;
        Check("a loop closes", Vector3.Distance(loop.Centers[0], loop.Centers[^1]) < 0.01f
            && Vector2.Distance(loop.Tangents[0], loop.Tangents[^1]) < 0.01f && MathF.Abs(loop.Slopes[0] - loop.Slopes[^1]) < 1e-4f);
        Check("a bend leans inward", loop.Slopes.All(slope => MathF.Sign(slope) == MathF.Sign(loop.Slopes[0])) && MathF.Abs(loop.Slopes[0]) > 0.01f);

        // ---- Over rough ground ----
        float? Hills(float x, float z) => 1.5f * MathF.Sin(x * 0.13f) + 0.8f * MathF.Sin(z * 0.4f + x * 0.31f);
        var laid = ManaRoadPath.Build(knots, new ManaRoadPathSettings { Ground = Hills })!;
        var buried = float.MaxValue;
        for (var i = 0; i < laid.Count; i++)
        {
            for (var across = -1.0f; across <= 1.0f; across += 0.1f)
            {
                var at = laid.At(i, across * laid.Widths[i] * 0.5f);
                buried = MathF.Min(buried, at.Y - Hills(at.X, at.Z)!.Value);
            }
        }
        Check("the ground never comes through the road", buried > 0.0f, $"clears it by {buried:0.000}");

        // ---- The meshes ----
        foreach (var style in Enum.GetValues<ManaRoadStyle>())
        {
            var look = ManaRoadLook.Of(style);
            var chunks = new ManaRoadMesher(laid, look, Hills).Build();
            var sheets = chunks.SelectMany(chunk => new[] { chunk.Surface, chunk.Fade, chunk.Paint }).ToList();
            Check($"{style}: every point is a number", sheets.All(sheet => sheet.Points.All(at => float.IsFinite(at.X + at.Y + at.Z))));
            Check($"{style}: the surface is solid colour", chunks.All(chunk => !chunk.Surface.IsEmpty && chunk.Surface.Tints.All(tint => tint.W >= 1.0f)));
            var fades = chunks.Any(chunk => !chunk.Fade.IsEmpty);
            Check($"{style}: only a fading edge fades", fades == (look.Edge == ManaRoadEdge.Fade));
            if (!fades)
            {
                continue;
            }
            var under = 0.0f;
            foreach (var chunk in chunks)
            {
                foreach (var point in chunk.Fade.Points)
                {
                    var at = point + chunk.Center;
                    under = MathF.Min(under, at.Y - Hills(at.X, at.Z)!.Value);
                }
            }
            Check($"{style}: it lies on the ground, not under it", under > -1e-3f, $"{under:0.000}");
        }

        // ---- Beside a cliff ----
        float? Cliff(float x, float z)
        {
            if (z > 5.0f + MathF.Sin(x * 0.7f))
            {
                return 40.0f;
            }
            return 0.0f;
        }
        var climbed = Straight(new Vector3(0, 0.1f, 0), new Vector3(80, 0.1f, 0), ManaRoadStyle.Sand, ground: Cliff).Build()
            .SelectMany(chunk => chunk.Fade.Points.Select(at => at.Y + chunk.Center.Y)).Max();
        Check("a road's soft edge ends at the foot of a cliff instead of climbing it", climbed < 1.0f, $"reaches {climbed:0.0} m up");
        float? Lip(float x, float z) => Cliff(x, z) - 40.0f;
        var ledge = Straight(new Vector3(0, 0.1f, 9), new Vector3(80, 0.1f, 9), ManaRoadStyle.Sand, ground: Lip).Build();
        var sides = ledge.SelectMany(chunk => chunk.Fade.Points.Select(at => at + chunk.Center)).Where(at => at.X > 0.0f && at.X < 80.0f).ToList();
        Check("nor does it reach out over the drop from a cliff's top", sides.Count > 0 && sides.All(at => at.Y > -3.0f) && sides.Min(at => at.Z) > 0.0f,
            $"lowest {sides.Min(at => at.Y):0.0} m, out to z {sides.Min(at => at.Z):0.0}");

        Script(Check);
        Junctions(Check);
        JunctionScript(Check);
    }

    private static ManaRoadMesher Straight(Vector3 from, Vector3 to, ManaRoadStyle style, int lanes = 2, Func<float, float, float?>? ground = null)
    {
        var path = ManaRoadPath.Build([new(from, lanes), new(Vector3.Lerp(from, to, 0.5f), lanes), new(to, lanes)], new ManaRoadPathSettings { Ground = ground })!;
        return new ManaRoadMesher(path, ManaRoadLook.Of(style), ground);
    }

    private static void Junctions(Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        var settings = new ManaRoadJunctionSettings();
        float? Hills(float x, float z) => 1.2f * MathF.Sin(x * 0.11f) + 0.6f * MathF.Sin(z * 0.23f + x * 0.17f);
        foreach (var style in Enum.GetValues<ManaRoadStyle>())
        {
            ManaRoadMesher[] roads =
            [
                Straight(new(-60, 0, 0), new(60, 0, 4), style, 4, Hills), Straight(new(5, 0, -60), new(-5, 0, 60), style, 2, Hills)
            ];
            var cross = ManaRoadJunction.Build(new Vector3(0, 0.5f, 1), roads.Select(road => new ManaRoadApproach(road, Matrix4x4.Identity)).ToList(), settings, Hills);
            Check($"{style}: two roads crossing make four arms", cross is { Arms: 4 } && cross.Cuts.All(cuts => cuts.Count == 1), $"{cross?.Arms}");
            if (cross?.Chunk is not { } chunk)
            {
                continue;
            }
            var sheets = new[] { chunk.Surface, chunk.Fade, chunk.Paint };
            Check($"{style}: every point is a number", sheets.All(sheet => sheet.Points.All(at => float.IsFinite(at.X + at.Y + at.Z))));
            var points = chunk.Surface.Points.Select(at => at + chunk.Center).ToList();
            var open = 0.0f;
            for (var r = 0; r < roads.Length; r++)
            {
                foreach (var sample in new[] { cross.Cuts[r][0].First, cross.Cuts[r][0].Last })
                {
                    for (var across = -1; across <= 1; across += 2)
                    {
                        var edge = roads[r].Path.At(sample, across * roads[r].Path.Widths[sample] * 0.5f);
                        open = MathF.Max(open, points.Min(at => Vector3.Distance(at, edge)));
                    }
                }
            }
            Check($"{style}: its surface meets each road's exactly", open < 0.01f, $"{open:0.000} m apart");
            var fade = chunk.Fade.Points.Select(at => at + chunk.Center);
            var under = points.Where(at => Vector2.Distance(new(at.X, at.Z), new(0, 1)) < cross.Radius * 0.5f).Concat(fade).Min(at => at.Y - Hills(at.X, at.Z)!.Value);
            Check($"{style}: the ground does not come through it", under > -0.01f, $"{under:0.000}");
            Check($"{style}: it is painted only as its roads are", chunk.Paint.IsEmpty == (ManaRoadLook.Of(style).Lines != ManaRoadLines.Full));

            var cut = new ManaRoadMesher(roads[0].Path, roads[0].Look, Hills) { Cuts = cross.Cuts[0] };
            var whole = roads[0].Build().Sum(part => part.Surface.Triangles().Length);
            var left = cut.Build();
            var inside = left.SelectMany(part => part.Surface.Triangles().Select(at => at + part.Center)).Min(at => Vector2.Distance(new(at.X, at.Z), new(0, 1)));
            Check($"{style}: the road leaves room for it", left.Sum(part => part.Surface.Triangles().Length) < whole && inside > cross.Radius - 0.1f, $"{inside:0.0} from the middle, cut at {cross.Radius:0.0}");
        }

        var main = Straight(new(-60, 0, 0), new(60, 0, 0), ManaRoadStyle.CountryAsphalt);
        var side = Straight(new(0, 0, 2), new(8, 0, 60), ManaRoadStyle.Dirt);
        var tee = ManaRoadJunction.Build(Vector3.Zero, [new(main, Matrix4x4.Identity), new(side, Matrix4x4.Identity)], settings);
        Check("a road ending on another makes a T", tee is { Arms: 3 }, $"{tee?.Arms}");
        Check("in the wider road's style, or the first's", tee?.Look.Style == ManaRoadStyle.CountryAsphalt);
        Check("the ending road is cut from its end", tee?.Cuts[1][0].First == 0);

        var on = Straight(new(3, 0, 0), new(60, 0, 20), ManaRoadStyle.Dirt);
        var up = Straight(new(-60, 0, 0), new(-3, 0, 0), ManaRoadStyle.CityAsphalt);
        Check("two roads end to end are joined", ManaRoadJunction.Build(Vector3.Zero, [new(up, Matrix4x4.Identity), new(on, Matrix4x4.Identity)], settings) is { Arms: 2 });
        Check("one road alone is no junction", ManaRoadJunction.Build(Vector3.Zero, [new(main, Matrix4x4.Identity)], settings) == null);
        var bridge = Straight(new(0, 9, -60), new(0, 9, 60), ManaRoadStyle.Dirt);
        Check("nor is a bridge over another", ManaRoadJunction.Build(Vector3.Zero, [new(main, Matrix4x4.Identity), new(bridge, Matrix4x4.Identity)], settings) == null);
        var turned = Matrix4x4.CreateRotationY(MathF.PI * 0.5f) * Matrix4x4.CreateTranslation(0.0f, 0.0f, 3.0f);
        Check("a road in a frame of its own joins where it lies", ManaRoadJunction.Build(Vector3.Zero, [new(main, Matrix4x4.Identity), new(main, turned)], settings) is { Arms: 4 });
        var sharp = Straight(new(-55, 0, -14), new(55, 0, 14), ManaRoadStyle.CityAsphalt);
        var narrow = ManaRoadJunction.Build(Vector3.Zero, [new(main, Matrix4x4.Identity), new(sharp, Matrix4x4.Identity)], settings);
        var tight = ManaRoadJunction.Build(Vector3.Zero, [new(main, Matrix4x4.Identity), new(sharp, Matrix4x4.Identity)], settings with { Room = 12.0f });
        Check("cut back no further than there is room", tight is { Arms: 4, Radius: <= 12.0f }, $"{tight?.Radius:0.0} m");
        Check("roads crossing at a sharp angle still join", narrow is { Arms: 4 } && narrow.Radius < 45.0f, $"{narrow?.Radius:0.0} m");
    }

    private static void JunctionScript(Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        var scene = new ManaScene(context);
        world.Scenes.Add(scene);
        ManaRoadComponent Road(Vector3 from, Vector3 to)
        {
            var node = new ManaSceneNode(context, Matrix4x4.Identity);
            var road = new ManaRoadComponent(node) { Style = ManaRoadStyle.CityAsphalt };
            node.Components.Add(road);
            foreach (var at in new[] { from, to })
            {
                var point = new ManaSceneNode(context, Matrix4x4.CreateTranslation(at));
                point.Components.Add(new ManaRoadPointComponent(point));
                node.AddChild(point);
            }
            scene.Children.Add(node);
            node.UpdateTransform();
            road.Rebuild();
            return road;
        }
        var main = Road(new(-50, 0, 0), new(50, 0, 0));
        var side = Road(new(0, 0, 0), new(0, 0, 50));
        var node = new ManaSceneNode(context, Matrix4x4.CreateScale(2.0f) * Matrix4x4.CreateRotationY(0.7f) * Matrix4x4.CreateTranslation(1.0f, 0.0f, 0.0f));
        var junction = new ManaRoadJunctionComponent(node);
        node.Components.Add(junction);
        scene.Children.Add(node);
        node.UpdateTransform();
        junction.Rebuild();
        Check("the script joins the roads near it", junction.Junction is { Arms: 3 });
        var before = main.Revision;
        main.Rebuild();
        side.Rebuild();
        Check("which make room without counting as changed", main.Mesher?.Cuts.Count == 1 && side.Mesher?.Cuts.Count == 1 && main.Revision == before);
        var group = node.Children.Single(child => child.Name == "Road Junction Meshes");
        var center = group.Children[0].WorldTransform.Translation;
        Check("its meshes lie in the world however it is turned", group.IsEditorTransient && Vector3.Distance(center, node.WorldTransform.Translation) < 0.01f
            && MathF.Abs(Vector3.TransformNormal(Vector3.UnitX, group.Children[0].WorldTransform).Length() - 1.0f) < 1e-3f, $"{center}");
        var saved = ManaEditor.Code.Levels.ManaLevelComponentScripts.Capture(node)!.Single();
        Check("a level saves its settings alone", saved.Properties.ContainsKey("corner") && !saved.Properties.ContainsKey("junction"), string.Join(", ", saved.Properties.Keys));
        OffTheRoads(Check, context, scene, main, junction);
        junction.OnRemoved();
        main.Rebuild();
        Check("and gives the roads back when removed", main.Mesher?.Cuts.Count == 0 && node.Children.All(child => child.Name != "Road Junction Meshes"));
    }

    // The street above runs along X with its side street along +Z; the wood is planted right across them.
    private static void OffTheRoads(Action<string, bool, string> check, ManaContext context, ManaScene scene, ManaRoadComponent main,
        ManaRoadJunctionComponent junction)
    {
        var terrain = new ManaTerrainNode(context, 65, 65, 1.0f);
        scene.Children.Add(terrain);
        terrain.UpdateTransform();
        var scatter = new ManaScatterComponent(terrain) { Models = ["a"], Density = 1.0f, AvoidRoads = false };
        List<Vector3> Wood() => scatter.Plan().Select(tree => tree.Transform.Translation).ToList();
        var half = main.Path!.Widths[0] * 0.5f;
        var all = Wood();
        scatter.AvoidRoads = true;
        scatter.RoadMargin = 0.0f;
        var off = Wood();
        check("scattered things keep off roads", all.Any(at => MathF.Abs(at.Z) < half) && off.All(at => MathF.Abs(at.Z) >= half - 0.05f), $"{all.Count} then {off.Count}");
        check("and only off roads", all.Where(at => at.Z < -half - 8.0f).SequenceEqual(off.Where(at => at.Z < -half - 8.0f)), "");
        scatter.RoadMargin = 5.0f;
        var wide = Wood();
        check("with room to spare when asked", wide.All(at => MathF.Abs(at.Z) >= half + 4.9f) && wide.Count < off.Count, $"{wide.Count}");
        var surface = new Mana.Code.Roads.ManaRoadFootprint(0.0f);
        surface.Add(junction.Junction!.Chunk!);
        check("a junction's rounded corners are bare too", all.Any(surface.Covers) && !off.Any(surface.Covers), $"{all.Count(surface.Covers)} on it");
        terrain.Position = new Vector3(0.0f, -10.0f, 0.0f);
        terrain.UpdateTransform();
        check("and a bridge leaves the ground below it alone", Wood().Count == all.Count, "");
        scene.Children.Remove(terrain);
    }

    private static void Script(Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        var scene = new ManaScene(context);
        world.Scenes.Add(scene);
        var terrain = new ManaTerrainNode(context, 129, 129, 0.5f) { Position = new Vector3(5.0f, 3.0f, 0.0f) };
        terrain.UpdateTransform();
        scene.Children.Add(terrain);
        var node = new ManaSceneNode(context, Matrix4x4.Identity);
        var road = new ManaRoadComponent(node) { Style = ManaRoadStyle.Dirt };
        node.Components.Add(road);
        foreach (var x in new[] { -20.0f, 0.0f, 20.0f })
        {
            var point = new ManaSceneNode(context, Matrix4x4.CreateTranslation(x, 50.0f, 0.0f));
            point.Components.Add(new ManaRoadPointComponent(point));
            node.AddChild(point);
        }
        scene.Children.Add(node);
        node.UpdateTransform();

        Check("the script lays its road on the terrain", road.Path != null && road.Path.Centers.All(at => at.Y > 3.0f && at.Y < 3.3f),
            $"{road.Path?.Centers[0].Y:0.00}");
        var group = node.Children.Single(child => child.Name == "Road Meshes");
        Check("its meshes are never saved", group.IsEditorTransient && group.Children.Count > 0 && group.Children.All(child => child.IsEditorTransient));
        var saved = ManaEditor.Code.Levels.ManaLevelComponentScripts.Capture(node)!.Single();
        Check("a level saves its settings and nothing worked out from them", saved.Properties.ContainsKey("style") && !saved.Properties.ContainsKey("path"),
            string.Join(", ", saved.Properties.Keys));
        var parts = group.Children.Count;
        terrain.SetHeights((_, _) => 2.0f);
        road.Rebuild();
        Check("it follows the ground when that is sculpted", road.Path!.Centers.All(at => at.Y > 5.0f && at.Y < 5.3f));
        Check("reusing its meshes", group.Children.Count == parts, $"{group.Children.Count}, {parts} before");
        road.FollowGround = false;
        road.Rebuild();
        Check("or keeps to its points' heights when told to", road.Path!.Centers.All(at => MathF.Abs(at.Y - 50.0f) < 0.01f));
        road.OnRemoved();
        Check("and takes everything with it when removed", node.Children.All(child => child.Name != "Road Meshes"));
    }
}
