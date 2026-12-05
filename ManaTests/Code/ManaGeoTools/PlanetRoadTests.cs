using System.Numerics;
using ManaGeoTools.Code.Osm;
using ManaGeoTools.Code.Planet;
using ManaUI;

namespace ManaTests;

public static class PlanetRoadChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        // Transportation tile with a buffered ramp bridge, tunnel and ordinary motorway.
        var tile = Convert.FromHexString(
            "1A82010A0E7472616E73706F72746174696F6E12121206000001010202180222060913080A2800"
            + "12101204000002031802220609130E0A2800120E12020000180222060913140A28001A05636C617373"
            + "1A0472616D701A076272756E6E656C220A0A086D6F746F727761792202200122080A0662726964676522080A0674756E6E656C2810");
        var lines = OsmRoadTiles.Parse(tile, 14, 1234, 5678);
        var bounds = OsmRoadTiles.Bounds(14, 1234, 5678);
        check("the decoder preserves a numeric ramp and bridge tag and omits the tunnel",
            lines is [{ Ramp: true, Bridge: true }, { Ramp: false, Bridge: false }], $"{lines.Count} roads");
        check("buffered road endpoints are clipped at the tile seam",
            lines.All(line => line.Points[0].Longitude == bounds.West && line.Points[^1].Longitude < bounds.East), "");
        check("only the west or north tile edge owns a road running along a seam",
            !OsmRoadTiles.ClipRoad([(16, 0), (16, 15)], 16).Any()
            && OsmRoadTiles.ClipRoad([(0, 0), (0, 15)], 16).Count() == 1, "");

        var west = new RoadLine(RoadClass.Trunk, [(0, 0), (1, 0)]);
        var east = new RoadLine(RoadClass.Trunk, [(2, 0), (1, 0)]);
        var duplicate = west with { Points = [(1, 0), (0, 0)] };
        var straight = OsmRoadCleanup.Join([west, east, duplicate]);
        check("reversed duplicates are dropped and unbranched pieces are joined",
            straight.Count == 1 && straight[0].Points.SequenceEqual(new (double, double)[] { (0, 0), (1, 0), (2, 0) }), "");

        var ramp = new RoadLine(RoadClass.Trunk, [(1, 0), (2, 1)], Ramp: true);
        var parallel = new RoadLine(RoadClass.Trunk, [(0, 0.01), (2, 0.01)]);
        check("a junction, changed structure or parallel carriageway stays independent",
            OsmRoadCleanup.Join([west, east, ramp, parallel]).Count == 4
            && OsmRoadCleanup.Join([west, east with { Bridge = true }]).Count == 2, "");

        Junctions(check);
    }

    // Classes here: 0 motorway, 2 primary, 8 a bridge; roads 7.5 m wide, laid flat in metres.
    private static void Junctions(Action<string, bool, string> check)
    {
        PlanetRoadJunctions Find(params (int Class, Vector3[] Points)[] lines)
        {
            var points = new Vector3[12][][];
            for (var c = 0; c < points.Length; c++)
            {
                points[c] = lines.Where(line => line.Class == c).Select(line => line.Points).ToArray();
            }
            return PlanetRoadJunctions.Find(points, c => c < 6, _ => 3.75f, c => c == 0 ? -1 : c % 3, 1.0f, Vector3.UnitY);
        }
        Vector3 At(float x, float z) => new(x, 0, z);

        var across = (2, new[] { At(-50, 0), At(0, 0), At(50, 0) });
        var crossroads = Find(across, (2, new[] { At(0, -50), At(0, 0), At(0, 50) }));
        var crossing = crossroads.For(2);
        // Roads 3.75 m to the edge, curbs of 6 m: each corner's circle is centred 9.75 m out along both roads.
        check("two roads crossing at a shared node: one clear stretch each, with stop lines, out to where the curbs start",
            crossing.Count == 2 && crossing.All(m => m.Flags == (PlanetRoadJunctions.ClearAll | PlanetRoadJunctions.Bars) && MathF.Abs(m.Reach - 9.75f) < 1e-3f),
            string.Join(", ", crossing));
        var corners = crossroads.CornersFor(2);
        var curbsMeetEdges = corners.All(corner =>
            MathF.Abs(MathF.Min(MathF.Abs(corner.Arc[0].X), MathF.Abs(corner.Arc[0].Y)) - 3.75f) < 1e-3f
            && MathF.Abs(MathF.Min(MathF.Abs(corner.Arc[^1].X), MathF.Abs(corner.Arc[^1].Y)) - 3.75f) < 1e-3f);
        var bulges = corners.All(corner => MathF.Abs(corner.Arc[corner.Arc.Length / 2].Length() - (9.75f * MathF.Sqrt(2.0f) - 6.0f)) < 0.05f
            && MathF.Abs(MathF.Abs(corner.Point.X) - 3.75f) < 1e-3f && MathF.Abs(MathF.Abs(corner.Point.Y) - 3.75f) < 1e-3f);
        check("and four rounded corners, each curb leaving a road's edge and bowing in toward the middle",
            corners.Count == 4 && curbsMeetEdges && bulges, string.Join(" | ", corners.Select(c => $"{c.Point} {c.Arc[0]} {c.Arc[^1]}")));
        check("a corner's fill runs from its curb toward the corner, a curb band's width",
            corners.All(corner => corner.Inner.Zip(corner.Arc).All(pair => MathF.Abs(Vector2.Distance(pair.First, pair.Second) - PlanetRoadJunctions.CurbBand) < 1e-3f)
                && corner.Inner[5].Length() < corner.Arc[5].Length()), "");
        var unshared = Find((2, new[] { At(-50, 0), At(50, 0) }), (2, new[] { At(0, -50), At(0, 50) })).For(2);
        check("and found where segments cross without a shared node", unshared.Count == 2, $"{unshared.Count}");

        var teeJunction = Find(across, (2, new[] { At(0, 0), At(0, 40) }));
        var tee = teeJunction.For(2);
        check("a T rounds its two corners and leaves the far side straight", teeJunction.CornersFor(2).Count == 2, $"{teeJunction.CornersFor(2).Count}");
        check("a road ending on another clears its end and opens only the edge it joins on",
            tee.Count == 2 && tee.Any(m => m.Flags == (PlanetRoadJunctions.ClearAll | PlanetRoadJunctions.Bars))
            && tee.Any(m => m.Flags == PlanetRoadJunctions.GapPlus), string.Join(", ", tee));
        check("a ramp merging at a shallow angle is no junction", Find(across, (2, new[] { At(0, 0), At(40, 3) })).Count == 0, "");
        check("a bridge over a road meets nothing", Find(across, (8, new[] { At(0, -50), At(0, 50) })).Count == 0, "");
        var motorway = Find(across, (0, new[] { At(0, -50), At(0, 50) }));
        check("where a motorway crosses, only the lesser road gets stop lines",
            motorway.For(0) is [{ Flags: PlanetRoadJunctions.ClearAll }] && motorway.For(2) is [{ Flags: PlanetRoadJunctions.ClearAll | PlanetRoadJunctions.Bars }], "");
        var packed = PlanetRoadJunctions.Unpack(PlanetRoadJunctions.Pack(4.25f, 9, -3.5f));
        check("a vertex's junction packs and unpacks: reach to the whole metre, flags, and distance",
            packed.Reach == 5 && packed.Flags == 9 && MathF.Abs(packed.Distance + 3.5f) < 0.01f, $"{packed}");
    }
}
