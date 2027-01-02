using ManaCore.Loading;
using System.Numerics;
using Mana;
using Mana.Code;
using Mana.Code.Automation;
using Mana.Code.Nodes;
using ManaGeoTools.Code.Planet;
using ManaGeoTools.Code.Shapefile;
using ManaUI;

namespace ManaTests;

/// <summary>record's "settle": a frame is filmed only once nothing holds it, one game step a frame.</summary>
public static class FilmWaitChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string name, bool passed, string detail = "") => check(name, passed, detail);

        var folder = Path.Combine(Path.GetTempPath(), "mana-film-wait-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var script = Path.Combine(folder, "script.json");
        File.WriteAllText(script, $$"""
            [{"type":"record","path":{{System.Text.Json.JsonSerializer.Serialize(folder)}},"frames":25,"settle":true},
             {"type":"wait","frames":2},{"type":"stop_record"},{"type":"wait","frames":2}]
            """);
        var before = ManaTime.FixedFrameSeconds;
        try
        {
            var context = new ManaContext(null!, null!, new ManaWorld()) { DeferGpuUploads = true };
            var filmed = 0;
            var runner = new ManaCommandRunner(script, context, (_, _) => { filmed++; return Task.CompletedTask; });
            runner.Tick();
            Check("a settling take asks what streams to report", ManaFilmWait.Active);

            for (var i = 0; i < 10; i++)
            {
                ManaFilmWait.Hold("test");
                runner.Tick();
            }
            Check("no frame is filmed while something loads", filmed == 0, $"{filmed}");
            Check("the game stands still meanwhile", ManaTime.FixedFrameSeconds == 0.0, $"{ManaTime.FixedFrameSeconds}");

            var ticks = 0;
            while (filmed == 0 && ticks++ < 20)
            {
                runner.Tick();
            }
            Check("the frame is filmed a few quiet frames later", filmed == 1 && ticks is > 1 and < 6, $"{ticks}");
            Check("then the game moves on one step", ManaTime.FixedFrameSeconds == 1.0 / 25.0, $"{ManaTime.FixedFrameSeconds}");

            for (var i = 0; i < 40; i++)
            {
                runner.Tick();
            }
            var plain = 0;
            File.WriteAllText(script, File.ReadAllText(script).Replace(",\"settle\":true", ""));
            var plainRunner = new ManaCommandRunner(script, context, (_, _) => { plain++; return Task.CompletedTask; });
            for (var i = 0; i < 10; i++)
            {
                plainRunner.Tick();
            }
            Check("a settled take has the same frames as a plain one", filmed == plain && plain > 1, $"{filmed} {plain}");
            Check("afterwards play streams as usual", !ManaFilmWait.Active && ManaTime.FixedFrameSeconds == null);

            var shots = 0;
            File.WriteAllText(script, File.ReadAllText(script).Replace("[{\"type\":\"record\"",
                "[{\"type\":\"rehearse\",\"motion\":{\"camera\":[[0,0,5,0,0,0],[0,0,9,0,0,0]]}},{\"type\":\"record\""));
            context.World.MainCamera ??= CameraAt(context);
            var rehearsed = new ManaCommandRunner(script, context, (_, _) => { shots++; return Task.CompletedTask; });
            rehearsed.Tick();
            for (var i = 0; i < 10; i++)
            {
                ManaFilmWait.Hold("test");
                rehearsed.Tick();
            }
            Check("a rehearsal waits at a pose while it loads", context.World.MainCamera.Owner.Position.Z == 5.0f && shots == 0);
            Check("and keeps what has loaded", ManaFilmWait.Keep && ManaFilmWait.Active);
            for (var i = 0; i < 4; i++)
            {
                rehearsed.Tick();
            }
            Check("then goes to the next", context.World.MainCamera.Owner.Position.Z == 9.0f && shots == 0, $"{context.World.MainCamera.Owner.Position}");
            for (var i = 0; i < 40; i++)
            {
                rehearsed.Tick();
            }
            Check("the take follows, and ends the keeping", shots == plain && !ManaFilmWait.Keep && !ManaFilmWait.Active, $"{shots}");
        }
        finally
        {
            ManaTime.FixedFrameSeconds = before;
            Directory.Delete(folder, true);
        }

        var far = new Vector2(0.9f, 0.9f);
        Check("a picture is worn as it is away from the poles", PlanetPatchMesh.AwayFromPole(far) == far);
        var east = PlanetPatchMesh.AwayFromPole(new Vector2(0.95f, 1.0f));
        var west = PlanetPatchMesh.AwayFromPole(new Vector2(0.1f, 1.0f));
        Check("at a pole every longitude reads one point inside the picture", east == west && east.Y < 1.0f, $"{east} {west}");

        const float radius = 6_371_000.0f;
        var sees = PlanetDetailImagery.View(new Vector3(0, 0, radius + 1_000_000.0f), -Vector3.UnitZ, 55.0f, 0.5625f, radius);
        Check("the ground below the camera is in the picture", sees(new Vector3(0, 0, radius), 1000.0f));
        Check("the far side of the planet is not", !sees(new Vector3(0, 0, -radius), 1000.0f));
        Check("nor ground well to the side", !sees(Vector3.Normalize(new Vector3(0.35f, 0, 1)) * radius, 1000.0f));

        using var shapes = new MemoryStream(TwoRecords());
        var rings = ShapefilePolygonReader.ReadRecordRings(shapes).ToList();
        Check("a ring is numbered by its record, empty records counted", rings.Count == 1 && rings[0].Record == 1, $"{rings.Count}");
    }

    private static CameraComponent CameraAt(ManaContext context)
    {
        var node = new ManaSceneNode(context, Matrix4x4.Identity);
        var camera = new CameraComponent(node);
        node.Components.Add(camera);
        return camera;
    }

    // A .shp of an empty record and then a triangle.
    private static byte[] TwoRecords()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Big(int value) => writer.Write(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value));
        Big(9994);
        writer.Write(new byte[28]);
        writer.Write(5);
        writer.Write(new byte[64]);
        Big(1);
        Big(2);
        writer.Write(0);
        Big(2);
        Big((48 + 48) / 2);
        writer.Write(5);
        writer.Write(new byte[32]);
        writer.Write(1);
        writer.Write(3);
        writer.Write(0);
        foreach (var value in new[] { 0.0, 0.0, 1.0, 0.0, 0.0, 1.0 })
        {
            writer.Write(value);
        }
        return stream.ToArray();
    }
}
