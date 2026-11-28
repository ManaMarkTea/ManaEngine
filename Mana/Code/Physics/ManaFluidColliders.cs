using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Trees;
using BepuUtilities.Memory;
using System.Runtime.InteropServices;

namespace Mana.Code;

/// <summary>Level collider shapes expressed in the fluid domain. Sweeps also account for a collider's own travel.</summary>
internal sealed class ManaFluidColliders
{
    private readonly record struct Obstacle(
        TypedIndex Shape, object? Owner, Matrix4x4 ToShape, Matrix4x4 Previous, Matrix4x4 ToFluid,
        Vector3 Min, Vector3 Max, Vector4[]? Planes, Vector4[]? DomainPlanes, Vector4[]? PreviousPlanes,
        float SphereRadius, Mesh Mesh);

    private readonly List<Obstacle> _obstacles = new();
    private Dictionary<BodyHandle, Obstacle> _last = new();
    private Dictionary<BodyHandle, Obstacle> _current = new();
    private BufferPool? _pool;
    private float _radiusScale = 1f;
    private bool _planar;

    // Triangle raycasts share Bepu's BufferPool. Analytic contacts read only the captured obstacle poses.
    public bool CanProjectInParallel { get; private set; } = true;

    public void Refresh(ManaPhysics? physics, Matrix4x4 domain, Matrix4x4 worldToFluid, Vector3 size, bool planar = false)
    {
        _obstacles.Clear();
        _current.Clear();
        _pool = physics?.BufferPool;
        _planar = planar;
        CanProjectInParallel = true;
        if (physics == null)
        {
            _last.Clear();
            return;
        }

        _radiusScale = Math.Max(Vector3.TransformNormal(Vector3.UnitX, domain).Length(),
            Math.Max(Vector3.TransformNormal(Vector3.UnitY, domain).Length(), Vector3.TransformNormal(Vector3.UnitZ, domain).Length()));
        var shapes = physics.Simulation.Shapes;
        void Add(BodyHandle handle, object? owner)
        {
            var body = physics.Simulation.Bodies[handle];
            var shape = body.Collidable.Shape;
            if (!shape.Exists || shape.Type is not (Box.Id or Sphere.Id or ConvexHull.Id or Mesh.Id))
            {
                return;
            }
            var pose = body.Pose;
            shapes.UpdateBounds(pose, shape, out var bounds);
            var center = Vector3.Transform((bounds.Min + bounds.Max) * 0.5f, worldToFluid);
            var half = (bounds.Max - bounds.Min) * 0.5f;
            var extent = Vector3.Abs(Vector3.TransformNormal(Vector3.UnitX, worldToFluid)) * half.X
                + Vector3.Abs(Vector3.TransformNormal(Vector3.UnitY, worldToFluid)) * half.Y
                + Vector3.Abs(Vector3.TransformNormal(Vector3.UnitZ, worldToFluid)) * half.Z;
            var min = center - extent;
            var max = center + extent;
            var toWorld = Matrix4x4.CreateFromQuaternion(pose.Orientation) * Matrix4x4.CreateTranslation(pose.Position);
            var inversePose = Matrix4x4.CreateTranslation(-pose.Position) * Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(pose.Orientation));
            var toShape = domain * inversePose;
            var previous = toShape;
            Vector4[]? planes = null;
            var sameShape = _last.TryGetValue(handle, out var old) && old.Shape.Packed == shape.Packed && ReferenceEquals(old.Owner, owner);
            if (sameShape)
            {
                previous = old.ToShape;
                planes = old.Planes;
            }
            var radius = 0f;
            var mesh = default(Mesh);
            switch (shape.Type)
            {
                case Box.Id:
                    planes ??= BoxPlanes(shapes.GetShape<Box>(shape.Index));
                    break;
                case ConvexHull.Id:
                    planes ??= HullPlanes(shapes.GetShape<ConvexHull>(shape.Index));
                    break;
                case Sphere.Id:
                    radius = shapes.GetShape<Sphere>(shape.Index).Radius;
                    break;
                case Mesh.Id:
                    mesh = shapes.GetShape<Mesh>(shape.Index);
                    break;
            }
            Vector4[]? domainPlanes = null;
            Vector4[]? previousPlanes = null;
            if (planes != null)
            {
                if (sameShape && old.ToShape == toShape)
                {
                    domainPlanes = old.DomainPlanes;
                }
                domainPlanes ??= ProjectPlanes(planes, toShape, planar);
                previousPlanes = domainPlanes;
                if (sameShape && old.DomainPlanes != null && (!planar || old.Min.Z <= 0f && old.Max.Z >= 0f))
                {
                    previousPlanes = old.DomainPlanes;
                }
            }
            // Keep previous poses for nearby bodies so moving platforms can sweep across the tank boundary.
            var obstacle = new Obstacle(shape, owner, toShape, previous, toWorld * worldToFluid,
                min, max, planes, domainPlanes, previousPlanes, radius, mesh);
            var low = Vector3.Min(min, old.Min);
            var high = Vector3.Max(max, old.Max);
            if (sameShape)
            {
                obstacle = obstacle with { Min = low, Max = high };
            }
            var margin = Math.Max(size.X, Math.Max(size.Y, size.Z)) * 0.05f;
            if ((!planar || min.Z <= 1e-5f && max.Z >= -1e-5f)
                && (obstacle.Max.X >= -margin && obstacle.Max.Y >= -margin && obstacle.Max.Z >= -margin)
                && obstacle.Min.X <= size.X + margin && obstacle.Min.Y <= size.Y + margin && obstacle.Min.Z <= size.Z + margin)
            {
                _obstacles.Add(obstacle);
                CanProjectInParallel &= shape.Type != Mesh.Id;
            }
            _current.Add(handle, obstacle with { Min = min, Max = max });
        }

        foreach (var (handle, collider) in physics.PhysicsMap)
        {
            Add(handle, collider);
        }
        foreach (var handle in physics.DirectBodies)
        {
            Add(handle, null);
        }
        (_last, _current) = (_current, _last);
    }

    public Vector3 Project(Vector3 start, Vector3 end, float radius, bool moving)
    {
        var padding = new Vector3(radius);
        var worldRadius = radius * _radiusScale;
        var high = Vector3.Max(start, end) + padding;
        var low = Vector3.Min(start, end) - padding;
        foreach (ref readonly var obstacle in CollectionsMarshal.AsSpan(_obstacles))
        {
            if (high.X < obstacle.Min.X || high.Y < obstacle.Min.Y || high.Z < obstacle.Min.Z
                || low.X > obstacle.Max.X || low.Y > obstacle.Max.Y || low.Z > obstacle.Max.Z)
            {
                continue;
            }
            var next = end;
            if (obstacle.DomainPlanes is { } planes)
            {
                var previous = planes;
                if (moving && obstacle.PreviousPlanes != null)
                {
                    previous = obstacle.PreviousPlanes;
                }
                next = AgainstPlanes(planes, previous, start, end, radius);
            }
            else if (_planar && obstacle.SphereRadius > 0f)
            {
                var center = obstacle.ToFluid.Translation;
                var distance = center.Z * _radiusScale;
                var square = obstacle.SphereRadius * obstacle.SphereRadius - distance * distance;
                if (square > 0f)
                {
                    center.Z = 0f;
                    var previous = center;
                    if (moving && Matrix4x4.Invert(obstacle.Previous, out var previousTransform))
                    {
                        previous = previousTransform.Translation;
                        previous.Z = 0f;
                    }
                    next = AgainstSphere(start - previous, end - center, MathF.Sqrt(square) / _radiusScale + radius) + center;
                }
            }
            else
            {
                var startTransform = obstacle.ToShape;
                if (moving)
                {
                    startTransform = obstacle.Previous;
                }
                var from = Vector3.Transform(start, startTransform);
                var candidate = Vector3.Transform(end, obstacle.ToShape);
                var to = candidate;
                if (obstacle.SphereRadius > 0f)
                {
                    to = AgainstSphere(from, to, obstacle.SphereRadius + worldRadius);
                }
                else if (_pool != null)
                {
                    to = AgainstMesh(obstacle.Mesh, from, to, worldRadius, _pool);
                }
                if (to != candidate)
                {
                    next = Vector3.Transform(to, obstacle.ToFluid);
                }
            }
            if (next != end)
            {
                end = next;
                high = Vector3.Max(start, end) + padding;
                low = Vector3.Min(start, end) - padding;
            }
        }
        return end;
    }

    private static Vector4[] ProjectPlanes(Vector4[] source, Matrix4x4 matrix, bool planar)
    {
        var result = new Vector4[source.Length];
        var x = new Vector3(matrix.M11, matrix.M12, matrix.M13);
        var y = new Vector3(matrix.M21, matrix.M22, matrix.M23);
        var z = new Vector3(matrix.M31, matrix.M32, matrix.M33);
        if (planar)
        {
            z = Vector3.Zero;
        }
        for (var i = 0; i < source.Length; i++)
        {
            var plane = source[i];
            var normal = new Vector3(plane.X, plane.Y, plane.Z);
            var projected = new Vector3(Vector3.Dot(normal, x), Vector3.Dot(normal, y), Vector3.Dot(normal, z));
            var distance = plane.W - Vector3.Dot(normal, matrix.Translation);
            var length = projected.Length();
            if (length > 1e-5f)
            {
                result[i] = new Vector4(projected, distance) / length;
            }
            else
            {
                // A face parallel to the simulation plane either excludes the whole plane or adds no limit.
                result[i] = new Vector4(0, 0, 0, MathF.CopySign(1e6f, distance));
            }
        }
        return result;
    }

    private static Vector4[] BoxPlanes(Box box) =>
    [
        new(1, 0, 0, box.HalfWidth), new(-1, 0, 0, box.HalfWidth),
        new(0, 1, 0, box.HalfHeight), new(0, -1, 0, box.HalfHeight),
        new(0, 0, 1, box.HalfLength), new(0, 0, -1, box.HalfLength)
    ];

    private static Vector4[] HullPlanes(ConvexHull hull)
    {
        var planes = new List<Vector4>();
        for (var i = 0; i < hull.FaceToVertexIndicesStart.Length; i++)
        {
            hull.GetVertexIndicesForFace(i, out var vertices);
            hull.GetPoint(vertices[0], out var a);
            hull.GetPoint(vertices[1], out var b);
            for (var j = 2; j < vertices.Length; j++)
            {
                hull.GetPoint(vertices[j], out var c);
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-12f)
                {
                    continue;
                }
                normal = Vector3.Normalize(normal);
                var distance = Vector3.Dot(normal, a);
                if (distance < 0f)
                {
                    normal = -normal;
                    distance = -distance;
                }
                planes.Add(new Vector4(normal, distance));
                break;
            }
        }
        return planes.ToArray();
    }

    private static Vector3 AgainstPlanes(Vector4[] planes, Vector4[] previous, Vector3 from, Vector3 to, float radius)
    {
        var enter = 0f;
        var exit = 1f;
        var enteringNormal = Vector3.Zero;
        var enteringDistance = 0f;
        var closest = float.NegativeInfinity;
        var closestNormal = Vector3.Zero;
        for (var i = 0; i < planes.Length; i++)
        {
            var plane = planes[i];
            var before = previous[i];
            var normal = new Vector3(plane.X, plane.Y, plane.Z);
            var a = Vector3.Dot(new Vector3(before.X, before.Y, before.Z), from) - before.W - radius;
            var b = Vector3.Dot(normal, to) - plane.W - radius;
            if (a > 0f && b > 0f)
            {
                return to;
            }
            if (b > closest)
            {
                closest = b;
                closestNormal = normal;
            }
            if (a > 0f)
            {
                var t = a / (a - b);
                if (t >= enter)
                {
                    enter = t;
                    enteringNormal = normal;
                    enteringDistance = b;
                }
            }
            else if (b > 0f)
            {
                exit = Math.Min(exit, a / (a - b));
            }
            if (exit <= enter)
            {
                return to;
            }
        }
        if (enteringNormal != Vector3.Zero)
        {
            return to + enteringNormal * (0.0001f - enteringDistance);
        }
        if (closest <= 0f && closestNormal != Vector3.Zero)
        {
            return to + closestNormal * (0.0001f - closest);
        }
        return to;
    }

    private static Vector3 AgainstSphere(Vector3 from, Vector3 to, float radius)
    {
        var difference = to - from;
        var speedSquared = difference.LengthSquared();
        var c = from.LengthSquared() - radius * radius;
        var b = Vector3.Dot(from, difference);
        var discriminant = b * b - speedSquared * c;
        if (c >= 0f && speedSquared > 1e-12f && discriminant >= 0f && b < 0f)
        {
            var t = (-b - MathF.Sqrt(discriminant)) / speedSquared;
            if (t <= 1f)
            {
                var normal = (from + difference * t) / radius;
                return Slide(from, to, t, normal);
            }
        }
        var distance = to.Length();
        if (distance < 1e-6f)
        {
            return Vector3.UnitY * radius;
        }
        if (distance < radius)
        {
            return to * ((radius + 0.0001f) / distance);
        }
        return to;
    }

    private static Vector3 AgainstMesh(Mesh mesh, Vector3 from, Vector3 to, float radius, BufferPool pool)
    {
        var direction = to - from;
        if (direction.LengthSquared() < 1e-12f)
        {
            return to;
        }
        var ray = new RayData { Origin = from, Direction = direction };
        var handler = new MeshHit();
        var maximum = 1f + radius / direction.Length();
        mesh.RayTest(new RigidPose(Vector3.Zero), ray, ref maximum, pool, ref handler);
        var into = -Vector3.Dot(direction, handler.Normal);
        if (into > 1e-7f)
        {
            var t = maximum - radius / into;
            if (t <= 1f)
            {
                return Slide(from, to, t, handler.Normal);
            }
        }
        return to;
    }

    private static Vector3 Slide(Vector3 from, Vector3 to, float t, Vector3 normal)
    {
        var travel = to - from;
        var contact = from + t * travel;
        var remainder = to - contact;
        return to + normal * (0.0001f - Math.Min(0f, Vector3.Dot(remainder, normal)));
    }

    private struct MeshHit : IShapeRayHitHandler
    {
        public Vector3 Normal;

        public bool AllowTest(int childIndex) => true;

        public void OnRayHit(in RayData ray, ref float maximumT, float t, Vector3 normal, int childIndex)
        {
            maximumT = t;
            Normal = normal;
        }
    }
}
