using System.Numerics;
using ManaCore.Graphics;
using ManaUI;

namespace ManaTests;

/// <summary>
/// <see cref="ManaVoxelVolume"/>: a filled ball meshes into a closed surface facing out, near the true radius; chunks
/// meet without seams; a carved tunnel opens a hole through a block; brushes dirty only the chunks round them.
/// </summary>
public static class VoxelVolumeChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        BallChecks(check);
        TunnelChecks(check);
        DirtyChecks(check);
        ColumnChecks(check);
    }

    private static void ColumnChecks(Action<string, bool, string> check)
    {
        // Stacked chunks either side of zero, and one on its own.
        (int X, int Y, int Z)[] chunks = [(0, -1, 0), (0, 0, 0), (0, 1, 0), (-1, 0, 2)];
        static float Shape(Vector3 p) => MathF.Sin(p.X * 0.3f) * 4.0f + MathF.Cos(p.Z * 0.2f) * 3.0f - p.Y * 0.5f;
        var points = new ManaVoxelVolume(0.75f);
        points.FillChunks(chunks, Shape);
        var columns = new ManaVoxelVolume(0.75f);
        var asked = 0;
        columns.FillColumns(chunks, (x, z) =>
        {
            Interlocked.Increment(ref asked);
            return y => Shape(new Vector3(x, y, z));
        });
        var same = chunks.All(chunk =>
        {
            var a = points.Mesh(chunk);
            var b = columns.Mesh(chunk);
            return a.Positions.SequenceEqual(b.Positions) && a.Indices.SequenceEqual(b.Indices);
        });
        check("voxel columns: the same rock as point by point", same && points.Mesh((0, 0, 0)).TriangleCount > 0, "");
        check("voxel columns: each column is asked for once", asked == 2 * ManaVoxelVolume.ChunkCells * ManaVoxelVolume.ChunkCells, $"{asked}");
    }

    private static void BallChecks(Action<string, bool, string> check)
    {
        // A ball across chunk borders (centre on a corner), so seams would show as open edges.
        var volume = new ManaVoxelVolume(0.5f);
        volume.AddSphere(new Vector3(0.1f, 0.2f, 0.3f), 5.0f);
        var meshes = volume.Dirty.Select(volume.Mesh).Where(m => !m.IsEmpty).ToList();
        check("voxel ball: meshed in several chunks", meshes.Count >= 8, $"{meshes.Count} chunk meshes");

        var outward = 0;
        var total = 0;
        var worstRadius = 0.0f;
        var center = new Vector3(0.1f, 0.2f, 0.3f);
        foreach (var mesh in meshes)
        {
            for (var t = 0; t < mesh.Indices.Length; t += 3)
            {
                var a = mesh.Positions[mesh.Indices[t]];
                var b = mesh.Positions[mesh.Indices[t + 1]];
                var c = mesh.Positions[mesh.Indices[t + 2]];
                var face = Vector3.Cross(b - a, c - a);
                if (Vector3.Dot(face, (a + b + c) / 3.0f - center) > 0.0f)
                {
                    outward++;
                }
                total++;
            }
            foreach (var p in mesh.Positions)
            {
                worstRadius = MathF.Max(worstRadius, MathF.Abs(Vector3.Distance(p, center) - 5.0f));
            }
            for (var i = 0; i < mesh.Normals.Length; i++)
            {
                if (Vector3.Dot(mesh.Normals[i], mesh.Positions[i] - center) <= 0.0f)
                {
                    check("voxel ball: normals face out", false, $"vertex {i}");
                    return;
                }
            }
        }
        check("voxel ball: every triangle wound facing out", outward == total && total > 500, $"{outward}/{total}");
        check("voxel ball: surface within half a voxel of the radius", worstRadius < 0.25f, $"worst {worstRadius:0.000} m");

        // Closed: every edge is shared by exactly two triangles, once each way, across all chunks.
        var edges = new Dictionary<(Vector3, Vector3), int>();
        foreach (var mesh in meshes)
        {
            for (var t = 0; t < mesh.Indices.Length; t += 3)
            {
                for (var k = 0; k < 3; k++)
                {
                    var p = Round(mesh.Positions[mesh.Indices[t + k]]);
                    var q = Round(mesh.Positions[mesh.Indices[t + (k + 1) % 3]]);
                    edges[(p, q)] = edges.GetValueOrDefault((p, q)) + 1;
                }
            }
        }
        var open = edges.Count(pair => !edges.ContainsKey((pair.Key.Item2, pair.Key.Item1)));
        check("voxel ball: closed across chunk borders", open == 0, $"{open} open edges of {edges.Count}");
        check("voxel ball: inside is solid, outside air", volume.IsSolid(center) && !volume.IsSolid(center + new Vector3(6, 0, 0)), "");
    }

    private static void TunnelChecks(Action<string, bool, string> check)
    {
        // A 20 m block with a tunnel bored along x: its middle is air, the rock beside it solid.
        var volume = new ManaVoxelVolume(1.0f);
        volume.Fill(new Vector3(-10), new Vector3(10), p =>
        {
            var inside = 10.0f - MathF.Max(MathF.Abs(p.X), MathF.Max(MathF.Abs(p.Y), MathF.Abs(p.Z)));
            return inside;
        });
        check("voxel tunnel: block solid before carving", volume.IsSolid(Vector3.Zero), "");
        volume.CarveCapsule(new Vector3(-14, 0, 0), new Vector3(14, 0, 0), 3.0f);
        check("voxel tunnel: bore is air", !volume.IsSolid(Vector3.Zero) && !volume.IsSolid(new Vector3(9.5f, 0, 0)), "");
        check("voxel tunnel: rock beside it", volume.IsSolid(new Vector3(0, 5, 0)) && volume.IsSolid(new Vector3(0, 0, -5)), "");
        var triangles = volume.Chunks.Sum(chunk => volume.Mesh(chunk).TriangleCount);
        var inner = volume.Chunks.SelectMany(chunk =>
        {
            var mesh = volume.Mesh(chunk);
            return mesh.Positions.Where(p => MathF.Abs(p.X) < 8.0f && MathF.Sqrt(p.Y * p.Y + p.Z * p.Z) < 3.6f);
        }).Count();
        check("voxel tunnel: the bore has walls", inner > 50, $"{inner} vertices on the bore, {triangles} triangles");
    }

    private static void DirtyChecks(Action<string, bool, string> check)
    {
        var volume = new ManaVoxelVolume(1.0f);
        volume.Fill(new Vector3(-40, -8, -40), new Vector3(40, 8, 40), p => -p.Y);
        volume.ClearDirty();
        volume.CarveSphere(new Vector3(20, 0, 20), 2.0f);
        var dirty = volume.Dirty.Count;
        check("voxel brush: dirties only the chunks round it", dirty > 0 && dirty <= 54 && !volume.Dirty.Contains((-2, -1, -2)), $"{dirty} of {volume.Chunks.Count} chunks");
        check("voxel brush: the carve is air", !volume.IsSolid(new Vector3(20, -1, 20)) && volume.IsSolid(new Vector3(0, -1, 0)), "");
    }

    private static Vector3 Round(Vector3 p) => new(MathF.Round(p.X, 3), MathF.Round(p.Y, 3), MathF.Round(p.Z, 3));
}
