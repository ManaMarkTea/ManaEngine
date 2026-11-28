using BepuPhysics;
using BepuPhysics.Collidables;
using Mana.Code.Components;

namespace Mana.Code;

/// <summary>Rasterizes the intersection of a liquid plane and the level's physics shapes.</summary>
internal sealed class ManaFluidObstacles(ManaFluidGrid grid, int samplesPerCell = ManaFluidObstacles.SamplesPerCell)
{
    private const float Slice = 0.00001f;
    public const int SamplesPerCell = 4;
    private static readonly int[] BoxFaces =
    [
        0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6,
        0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7,
        0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5
    ];

    private sealed record Obstacle(ManaCollisionComponent? Owner, TypedIndex Shape, RigidPose Pose, int[] Cells, int[] Pixels)
    {
        public int Frame;
    }

    private readonly Dictionary<BodyHandle, Obstacle> _obstacles = new();
    private readonly List<BodyHandle> _removed = new();
    private readonly List<(Vector2 A, Vector2 B)> _edges = new();
    private readonly List<(float X, int Direction)> _crossings = new();
    private readonly HashSet<int> _cells = new();
    private readonly List<(int[] Previous, int[] Current, Vector2 Travel)> _moving = new();
    public int[] RenderMask { get; } = new int[grid.Columns * grid.Rows * samplesPerCell * samplesPerCell];
    private Matrix4x4 _worldToGrid;
    private int _frame;

    public bool Refresh(ManaPhysics physics, Matrix4x4 worldToGrid)
    {
        _moving.Clear();
        var changed = worldToGrid != _worldToGrid;
        if (changed)
        {
            Array.Clear(grid.Obstacles);
            Array.Clear(RenderMask);
            _obstacles.Clear();
            _worldToGrid = worldToGrid;
        }

        _frame++;
        foreach (var (handle, collider) in physics.PhysicsMap)
        {
            changed |= RefreshBody(physics, handle, collider);
        }
        foreach (var handle in physics.DirectBodies)
        {
            changed |= RefreshBody(physics, handle, null);
        }

        foreach (var (handle, obstacle) in _obstacles)
        {
            if (obstacle.Frame != _frame)
            {
                _removed.Add(handle);
                changed |= Remove(obstacle);
            }
        }
        foreach (var handle in _removed)
        {
            _obstacles.Remove(handle);
        }
        _removed.Clear();
        return changed;
    }

    public void DisplaceLiquid()
    {
        foreach (var (previous, current, travel) in _moving)
        {
            grid.DisplaceMovingObstacle(previous, current, travel);
        }
        _moving.Clear();
    }

    private bool RefreshBody(ManaPhysics physics, BodyHandle handle, ManaCollisionComponent? collider)
    {
        var body = physics.Simulation.Bodies[handle];
        var pose = body.Pose;
        var shape = body.Collidable.Shape;
        if (!shape.Exists)
        {
            return false;
        }
        _obstacles.TryGetValue(handle, out var previous);
        if (previous != null && previous.Owner == collider && previous.Shape.Packed == shape.Packed
            && previous.Pose.Position == pose.Position && previous.Pose.Orientation == pose.Orientation)
        {
            previous.Frame = _frame;
            return false;
        }

        var changed = previous != null && Remove(previous);
        var (cells, pixels) = Rasterize(physics.Simulation.Shapes, shape, pose);
        foreach (var cell in cells)
        {
            grid.Obstacles[cell]++;
        }
        foreach (var pixel in pixels)
        {
            RenderMask[pixel]++;
        }
        if (previous != null && previous.Owner == collider && previous.Shape.Packed == shape.Packed && cells.Length > 0)
        {
            var travel = Vector3.TransformNormal(pose.Position - previous.Pose.Position, _worldToGrid);
            _moving.Add((previous.Cells, cells, new Vector2(travel.X, travel.Y)));
        }
        _obstacles[handle] = new Obstacle(collider, shape, pose, cells, pixels) { Frame = _frame };
        return changed || cells.Length > 0;
    }

    private bool Remove(Obstacle obstacle)
    {
        foreach (var cell in obstacle.Cells)
        {
            grid.Obstacles[cell]--;
        }
        foreach (var pixel in obstacle.Pixels)
        {
            RenderMask[pixel]--;
        }
        return obstacle.Cells.Length > 0;
    }

    private (int[] Cells, int[] Pixels) Rasterize(BepuPhysics.Collidables.Shapes shapes, TypedIndex shape, RigidPose pose)
    {
        shapes.UpdateBounds(pose, shape, out var bounds);
        var center = Vector3.Transform((bounds.Min + bounds.Max) * 0.5f, _worldToGrid);
        var extent = (bounds.Max - bounds.Min) * 0.5f;
        var radii = Vector3.Abs(Vector3.TransformNormal(Vector3.UnitX, _worldToGrid)) * extent.X
            + Vector3.Abs(Vector3.TransformNormal(Vector3.UnitY, _worldToGrid)) * extent.Y
            + Vector3.Abs(Vector3.TransformNormal(Vector3.UnitZ, _worldToGrid)) * extent.Z;
        var min = center - radii;
        var max = center + radii;
        if (min.Z > Slice || max.Z < Slice || max.X < 0f || max.Y < 0f || min.X >= grid.Columns || min.Y >= grid.Rows)
        {
            return ([], []);
        }

        var toGrid = Matrix4x4.CreateFromQuaternion(pose.Orientation) * Matrix4x4.CreateTranslation(pose.Position) * _worldToGrid;
        _edges.Clear();
        switch (shape.Type)
        {
            case Box.Id:
                SliceBox(shapes.GetShape<Box>(shape.Index), toGrid);
                break;
            case Mesh.Id:
                var mesh = shapes.GetShape<Mesh>(shape.Index);
                var scaled = Matrix4x4.CreateScale(mesh.Scale) * toGrid;
                for (var i = 0; i < mesh.Triangles.Length; i++)
                {
                    var triangle = mesh.Triangles[i];
                    SliceTriangle(triangle.A, triangle.B, triangle.C, scaled);
                }
                break;
            case ConvexHull.Id:
                SliceHull(shapes.GetShape<ConvexHull>(shape.Index), toGrid);
                break;
            case Sphere.Id:
                SliceSphere(pose.Position, shapes.GetShape<Sphere>(shape.Index).Radius);
                break;
        }
        return (RasterizeEdges(min.Y, max.Y, 1), RasterizeEdges(min.Y, max.Y, samplesPerCell));
    }

    private void SliceBox(Box box, Matrix4x4 toGrid)
    {
        Span<Vector3> corners = stackalloc Vector3[8];
        var half = new Vector3(box.HalfWidth, box.HalfHeight, box.HalfLength);
        for (var i = 0; i < corners.Length; i++)
        {
            var signs = new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1);
            corners[i] = Vector3.Transform(signs * half, toGrid);
        }
        for (var i = 0; i < BoxFaces.Length; i += 3)
        {
            SliceTriangle(corners[BoxFaces[i]], corners[BoxFaces[i + 1]], corners[BoxFaces[i + 2]]);
        }
    }

    private void SliceHull(ConvexHull hull, Matrix4x4 toGrid)
    {
        for (var face = 0; face < hull.FaceToVertexIndicesStart.Length; face++)
        {
            hull.GetVertexIndicesForFace(face, out var indices);
            hull.GetPoint(indices[0], out var a);
            hull.GetPoint(indices[1], out var b);
            for (var i = 2; i < indices.Length; i++)
            {
                hull.GetPoint(indices[i], out var c);
                SliceTriangle(a, b, c, toGrid);
                b = c;
            }
        }
    }

    private void SliceSphere(Vector3 center, float radius)
    {
        // Intersect the sphere in world space first, so non-uniformly scaled domains also get the right section.
        var normal = new Vector3(_worldToGrid.M13, _worldToGrid.M23, _worldToGrid.M33);
        var distance = (Vector3.Transform(center, _worldToGrid).Z - Slice) / normal.Length();
        if (Math.Abs(distance) >= radius)
        {
            return;
        }
        normal = Vector3.Normalize(normal);
        center -= normal * distance;
        var axis = Vector3.UnitX;
        if (Math.Abs(normal.X) > 0.9f)
        {
            axis = Vector3.UnitY;
        }
        var tangent = Vector3.Normalize(Vector3.Cross(axis, normal)) * MathF.Sqrt(radius * radius - distance * distance);
        var bitangent = Vector3.Cross(normal, tangent);
        var first = Vector3.Transform(center + tangent, _worldToGrid);
        var previous = first;
        for (var i = 1; i < 24; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / 24);
            var point = Vector3.Transform(center + tangent * cos + bitangent * sin, _worldToGrid);
            AddEdge(previous, point);
            previous = point;
        }
        AddEdge(previous, first);
    }

    private void SliceTriangle(Vector3 a, Vector3 b, Vector3 c, Matrix4x4 toGrid) =>
        SliceTriangle(Vector3.Transform(a, toGrid), Vector3.Transform(b, toGrid), Vector3.Transform(c, toGrid));

    private void SliceTriangle(Vector3 a, Vector3 b, Vector3 c)
    {
        // Walk from the lone vertex on one side to those on the other in winding order.
        // Cyclic permutation preserves winding, so shared triangle borders join consistently.
        var sideA = a.Z > Slice;
        var sideB = b.Z > Slice;
        var sideC = c.Z > Slice;
        if (sideA == sideB && sideB == sideC)
        {
            return;
        }
        if (sideA == sideB)
        {
            (a, b, c) = (c, a, b);
        }
        else if (sideA == sideC)
        {
            (a, b, c) = (b, c, a);
        }
        var p = Vector3.Lerp(a, b, (Slice - a.Z) / (b.Z - a.Z));
        var q = Vector3.Lerp(a, c, (Slice - a.Z) / (c.Z - a.Z));
        if (a.Z > Slice)
        {
            (p, q) = (q, p);
        }
        AddEdge(p, q);
    }

    private void AddEdge(Vector3 a, Vector3 b) => _edges.Add((new Vector2(a.X, a.Y), new Vector2(b.X, b.Y)));

    private int[] RasterizeEdges(float minY, float maxY, int samples)
    {
        if (_edges.Count == 0)
        {
            return [];
        }

        _cells.Clear();
        var conservative = samples == 1;
        var firstRow = (int)MathF.Floor(Math.Max(0f, minY * samples));
        var lastRow = (int)MathF.Floor(Math.Min(grid.Rows * samples - 1, maxY * samples));
        for (var y = firstRow; y <= lastRow; y++)
        {
            _crossings.Clear();
            var winding = 0;
            var low = y / (float)samples;
            var high = (y + 1f) / samples;
            var mid = (y + 0.5f) / samples;
            foreach (var (a, b) in _edges)
            {
                var bottom = Math.Min(a.Y, b.Y);
                var top = Math.Max(a.Y, b.Y);
                if (top < low || bottom >= high)
                {
                    continue;
                }

                // Cover every cell touched by the boundary, even on a very thin or steep wall.
                if (bottom == top)
                {
                    if (conservative)
                    {
                        Cover(y, a.X, b.X, samples);
                    }
                    continue;
                }
                var slope = (b.X - a.X) / (b.Y - a.Y);
                if (conservative)
                {
                    var start = a.X + (Math.Max(low, bottom) - a.Y) * slope;
                    var end = a.X + (Math.Min(high, top) - a.Y) * slope;
                    Cover(y, start, end, samples);
                }

                if (mid >= bottom && mid < top)
                {
                    var direction = Math.Sign(b.Y - a.Y);
                    _crossings.Add((a.X + (mid - a.Y) * slope, direction));
                    winding += direction;
                }
            }

            if (winding != 0 || _crossings.Count < 2)
            {
                // Open mesh surfaces still block crossings, but an unmatched edge cannot enclose a region.
                continue;
            }
            _crossings.Sort();
            for (var i = 0; i + 1 < _crossings.Count; i++)
            {
                winding += _crossings[i].Direction;
                if (winding != 0)
                {
                    Cover(y, _crossings[i].X, _crossings[i + 1].X, samples);
                }
            }
        }
        return _cells.ToArray();
    }

    private void Cover(int row, float a, float b, int samples)
    {
        var min = Math.Min(a, b) * samples;
        var max = Math.Max(a, b) * samples;
        var width = grid.Columns * samples;
        if (max < 0f || min >= width)
        {
            return;
        }
        var first = (int)Math.Max(0f, MathF.Floor(min));
        var last = (int)Math.Min(width - 1, MathF.Floor(max));
        if (samples > 1)
        {
            first = (int)Math.Max(0f, MathF.Ceiling(min - 0.5f));
            last = (int)Math.Min(width - 1, MathF.Floor(max - 0.5f));
        }
        for (var x = first; x <= last; x++)
        {
            _cells.Add(row * width + x);
        }
    }
}
