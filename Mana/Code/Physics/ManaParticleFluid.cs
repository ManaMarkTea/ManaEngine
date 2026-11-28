using ManaCore.Diagnostics;
using System.Runtime.InteropServices;

namespace Mana.Code;

/// <summary>Position-based liquid using the same density and contact solve in a plane or a volume.</summary>
internal sealed class ManaParticleFluid
{
    public const int MaximumParticles = 3600;
    private const float SupportInParticles = 1.9f;
    private const int NeighbourLimit = 56;
    private readonly Vector3 _size;
    private readonly bool _planar;
    private readonly bool _drain;
    private readonly float _radius;
    private readonly float _support;
    private readonly float _inverseSupportSquared;
    private readonly float _restDensity;
    private readonly Vector3 _minimum;
    private readonly Vector3 _maximum;
    private readonly int _width, _height, _depth;
    private readonly int[] _heads, _links, _pairCounts, _activeCells, _neighborOffsets;
    private readonly Vector3[] _positions, _predicted, _velocity, _changes, _selfGradients;
    private readonly float[] _pressure, _density, _gradientSquared;
    private readonly List<(int A, int B)> _pairs;
    private Vector4[] _gradients;
    private int _count;

    public ManaParticleFluid(Vector3 size, Vector3 start, Vector3 end, float spacing)
        : this(size, [(start, end)], spacing, false, false, false)
    {
    }

    public ManaParticleFluid(Vector3 size, (Vector3 Start, Vector3 End)[] fills, float spacing, bool planar, bool drain, bool canEmit)
    {
        _size = size;
        _planar = planar;
        _drain = drain;
        var initialCount = fills.Sum(fill => SeedCount(fill.End - fill.Start, spacing));
        while (initialCount > MaximumParticles)
        {
            spacing *= 1.07f;
            initialCount = fills.Sum(fill => SeedCount(fill.End - fill.Start, spacing));
        }
        Spacing = spacing;
        _radius = Math.Min(spacing * 0.45f, Math.Min(size.X, size.Y) * 0.49f);
        var capacity = initialCount;
        var extent = 1;
        if (canEmit)
        {
            capacity = MaximumParticles;
        }
        if (planar)
        {
            extent = 0;
        }
        else
        {
            _radius = Math.Min(_radius, size.Z * 0.49f);
        }

        _minimum = new Vector3(_radius, _radius, _radius * extent);
        _maximum = new Vector3(size.X - _radius, size.Y - _radius, (size.Z - _radius) * extent);
        _support = spacing * SupportInParticles;
        _inverseSupportSquared = 1f / (_support * _support);
        // A cell of padding lets the half-stencil step over the boundary without wrapping into another row.
        _width = (int)(size.X / _support) + 3;
        _height = (int)(size.Y / _support) + 3;
        _depth = (int)(size.Z * extent / _support) + 3;
        _heads = new int[_width * _height * _depth];
        _links = new int[capacity];
        _pairCounts = new int[capacity];
        _activeCells = new int[capacity];
        _neighborOffsets = NeighborOffsets(extent);
        _positions = new Vector3[capacity];
        _predicted = new Vector3[capacity];
        _velocity = new Vector3[capacity];
        _changes = new Vector3[capacity];
        _selfGradients = new Vector3[capacity];
        _pressure = new float[capacity];
        _density = new float[capacity];
        _gradientSquared = new float[capacity];
        _pairs = new List<(int, int)>(capacity * 12);
        _gradients = new Vector4[capacity * 12];

        var density = 0f;
        for (var z = -extent; z <= extent; z++)
        {
            for (var y = -1; y <= 1; y++)
            {
                for (var x = -1; x <= 1; x++)
                {
                    density += Weight((x * x + y * y + z * z) / (SupportInParticles * SupportInParticles));
                }
            }
        }
        _restDensity = density * 0.96f;

        var random = new Random(27);
        foreach (var (start, end) in fills)
        {
            var fill = Vector3.Max(Vector3.Zero, end - start);
            var columns = AxisCount(fill.X, spacing);
            var rows = AxisCount(fill.Y, spacing);
            var layers = 1;
            if (!planar)
            {
                layers = AxisCount(fill.Z, spacing);
            }
            var counts = new Vector3(columns, rows, layers);
            var padding = Vector3.Max(Vector3.Zero, (fill - counts * spacing) * 0.5f);
            var axisSpacing = Vector3.Min(fill, new Vector3(spacing));
            for (var z = 0; z < layers; z++)
            {
                for (var y = 0; y < rows; y++)
                {
                    for (var x = 0; x < columns; x++)
                    {
                        var jitter = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) - new Vector3(0.5f);
                        var point = start + padding + (new Vector3(x, y, z) + new Vector3(0.5f) + jitter * 0.12f) * axisSpacing;
                        _positions[_count++] = Constrain(point);
                    }
                }
            }
        }
    }

    public float Spacing { get; }
    public ReadOnlySpan<Vector3> Positions => _positions.AsSpan(0, _count);

    public void RemoveParticlesInside(Func<Vector3, bool> isSolid)
    {
        for (var i = _count - 1; i >= 0; i--)
        {
            if (isSolid(_positions[i]))
            {
                Remove(i);
            }
        }
    }

    public bool TryEmit(Vector3 point, ManaFluidColliders colliders)
    {
        if (_count >= _positions.Length)
        {
            return false;
        }
        point = Vector3.Clamp(point, _minimum, _maximum);
        if (Vector3.DistanceSquared(point, colliders.Project(point, point, _radius, false)) > 1e-6f)
        {
            return false;
        }
        var minimum = Spacing * Spacing * 0.44f;
        for (var i = 0; i < _count; i++)
        {
            if (Vector3.DistanceSquared(_positions[i], point) < minimum)
            {
                return false;
            }
        }
        _positions[_count] = point;
        _velocity[_count++] = Vector3.Zero;
        return true;
    }

    public void Step(float dt, Vector3 gravity, float viscosity, ManaFluidColliders colliders, bool movingColliders)
    {
        var acceleration = gravity * dt;
        var speedLimit = Spacing * 1.5f / dt;
        var workers = 1;
        if (_count >= 1024 && colliders.CanProjectInParallel && !OperatingSystem.IsBrowser())
        {
            workers = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        }
        using (ManaFrameProfiler.Measure("Fluid: predict contacts"))
        {
            if (workers > 1)
            {
                Parallel.For(0, workers, i => Predict(i * _count / workers, (i + 1) * _count / workers,
                    dt, acceleration, speedLimit, colliders, movingColliders));
            }
            else
            {
                Predict(0, _count, dt, acceleration, speedLimit, colliders, movingColliders);
            }
        }

        using (ManaFrameProfiler.Measure("Fluid: find neighbors"))
        {
            FindPairs();
        }
        var correctionLimit = Spacing * 0.24f;
        for (var iteration = 0; iteration < 2; iteration++)
        {
            using (ManaFrameProfiler.Measure("Fluid: solve pressure"))
            {
                SolveDensity();
            }
            using var contactScope = ManaFrameProfiler.Measure("Fluid: correct contacts");
            if (workers > 1)
            {
                Parallel.For(0, workers, i => Correct(i * _count / workers, (i + 1) * _count / workers, correctionLimit, colliders));
            }
            else
            {
                Correct(0, _count, correctionLimit, colliders);
            }
        }

        var inverseTime = 1f / dt;
        for (var i = 0; i < _count; i++)
        {
            _velocity[i] = (_predicted[i] - _positions[i]) * inverseTime;
            _positions[i] = _predicted[i];
        }
        if (viscosity > 0f)
        {
            using var viscosityScope = ManaFrameProfiler.Measure("Fluid: viscosity");
            SmoothVelocities(viscosity);
        }
        if (_drain)
        {
            RemoveEscapedParticles();
        }
    }

    private void Predict(int first, int last, float dt, Vector3 acceleration, float speedLimit,
        ManaFluidColliders colliders, bool movingColliders)
    {
        for (var i = first; i < last; i++)
        {
            _velocity[i] = Limit(_velocity[i] + acceleration, speedLimit);
            var start = _positions[i];
            var next = Constrain(start + _velocity[i] * dt);
            _predicted[i] = Constrain(colliders.Project(start, next, _radius, movingColliders));
        }
    }

    private void Correct(int first, int last, float correctionLimit, ManaFluidColliders colliders)
    {
        for (var i = first; i < last; i++)
        {
            var delta = Limit(_changes[i], correctionLimit);
            if (delta.LengthSquared() < 1e-10f)
            {
                continue;
            }
            var start = _predicted[i];
            var next = Constrain(start + delta);
            _predicted[i] = Constrain(colliders.Project(start, next, _radius, false));
        }
    }

    private void FindPairs()
    {
        Array.Fill(_heads, -1);
        Array.Clear(_pairCounts, 0, _count);
        _pairs.Clear();
        var activeCount = 0;
        var inverseSupport = 1f / _support;
        for (var i = 0; i < _count; i++)
        {
            var point = _predicted[i];
            var x = Math.Clamp((int)(point.X * inverseSupport) + 1, 1, _width - 2);
            var y = Math.Clamp((int)(point.Y * inverseSupport) + 1, 1, _height - 2);
            var z = Math.Clamp((int)(point.Z * inverseSupport) + 1, 1, _depth - 2);
            var cell = (z * _height + y) * _width + x;
            if (_heads[cell] < 0)
            {
                _activeCells[activeCount++] = cell;
            }
            _links[i] = _heads[cell];
            _heads[cell] = i;
        }

        var supportSquared = _support * _support;
        for (var index = 0; index < activeCount; index++)
        {
            var cell = _activeCells[index];
            var head = _heads[cell];
            for (var a = head; a >= 0; a = _links[a])
            {
                AddPairs(a, _links[a], supportSquared);
            }
            // Visit each occupied cell pair once, then compare the two lists of particles.
            foreach (var offset in _neighborOffsets)
            {
                var other = _heads[cell + offset];
                if (other < 0)
                {
                    continue;
                }
                for (var a = head; a >= 0; a = _links[a])
                {
                    AddPairs(a, other, supportSquared);
                }
            }
        }
        if (_gradients.Length < _pairs.Count)
        {
            _gradients = new Vector4[_pairs.Count * 2];
        }
    }

    private void AddPairs(int a, int b, float supportSquared)
    {
        var point = _predicted[a];
        var remaining = NeighbourLimit - _pairCounts[a];
        for (; b >= 0 && remaining > 0; b = _links[b])
        {
            if (_pairCounts[b] < NeighbourLimit && Vector3.DistanceSquared(point, _predicted[b]) < supportSquared)
            {
                _pairs.Add((a, b));
                remaining--;
                _pairCounts[b]++;
            }
        }
        _pairCounts[a] = NeighbourLimit - remaining;
    }

    private int[] NeighborOffsets(int depth)
    {
        var offsets = new List<int>(13);
        for (var z = -depth; z <= depth; z++)
        {
            for (var y = -1; y <= 1; y++)
            {
                for (var x = -1; x <= 1; x++)
                {
                    var offset = (z * _height + y) * _width + x;
                    if (offset > 0)
                    {
                        offsets.Add(offset);
                    }
                }
            }
        }
        return offsets.ToArray();
    }

    private void SolveDensity()
    {
        var derivative = -6f * _inverseSupportSquared / _restDensity;
        var softness = 0.35f * _inverseSupportSquared;
        Array.Fill(_density, 1f, 0, _count);
        Array.Clear(_selfGradients, 0, _count);
        Array.Clear(_gradientSquared, 0, _count);
        var pairs = CollectionsMarshal.AsSpan(_pairs);
        for (var pair = 0; pair < pairs.Length; pair++)
        {
            var (a, b) = pairs[pair];
            var delta = _predicted[a] - _predicted[b];
            var weight = Weight(delta.LengthSquared() * _inverseSupportSquared, out var square);
            var gradient = delta * (derivative * square);
            var norm = gradient.LengthSquared();
            _density[a] += weight;
            _density[b] += weight;
            _selfGradients[a] += gradient;
            _selfGradients[b] -= gradient;
            _gradientSquared[a] += norm;
            _gradientSquared[b] += norm;
            _gradients[pair] = new Vector4(gradient, weight);
        }
        for (var i = 0; i < _count; i++)
        {
            var error = Math.Max(-0.045f, _density[i] / _restDensity - 1f);
            _pressure[i] = -error / (_gradientSquared[i] + _selfGradients[i].LengthSquared() + softness);
        }

        Array.Clear(_changes, 0, _count);
        var repulsion = 0.005f * _support * _support;
        for (var pair = 0; pair < pairs.Length; pair++)
        {
            var (a, b) = pairs[pair];
            var gradient = _gradients[pair];
            var correction = new Vector3(gradient.X, gradient.Y, gradient.Z)
                * (_pressure[a] + _pressure[b] - repulsion * gradient.W);
            _changes[a] += correction;
            _changes[b] -= correction;
        }
    }

    private void SmoothVelocities(float viscosity)
    {
        Array.Clear(_changes, 0, _count);
        Array.Fill(_density, 1f, 0, _count);
        foreach (var (a, b) in CollectionsMarshal.AsSpan(_pairs))
        {
            var weight = Weight(Vector3.DistanceSquared(_positions[a], _positions[b]) * _inverseSupportSquared);
            var change = (_velocity[b] - _velocity[a]) * weight;
            _changes[a] += change;
            _changes[b] -= change;
            _density[a] += weight;
            _density[b] += weight;
        }
        for (var i = 0; i < _count; i++)
        {
            _velocity[i] += _changes[i] * (viscosity / _density[i]);
        }
    }

    private void RemoveEscapedParticles()
    {
        for (var i = _count - 1; i >= 0; i--)
        {
            var point = _positions[i];
            if (point.X < 0f || point.Y < 0f || point.X > _size.X || point.Y > _size.Y)
            {
                Remove(i);
            }
        }
    }

    private void Remove(int index)
    {
        _count--;
        _positions[index] = _positions[_count];
        _velocity[index] = _velocity[_count];
    }

    private Vector3 Constrain(Vector3 point)
    {
        if (_drain)
        {
            return new Vector3(point.X, point.Y, 0f);
        }
        return Vector3.Clamp(point, _minimum, _maximum);
    }

    private static Vector3 Limit(Vector3 value, float max)
    {
        var length = value.LengthSquared();
        if (length > max * max)
        {
            return value * (max / MathF.Sqrt(length));
        }
        return value;
    }

    private static float Weight(float distanceSquared) => Weight(distanceSquared, out _);

    private static float Weight(float distanceSquared, out float square)
    {
        var fraction = Math.Max(0f, 1f - distanceSquared);
        square = fraction * fraction;
        return square * fraction;
    }

    private static int AxisCount(float extent, float spacing)
    {
        if (extent <= 0f)
        {
            return 0;
        }
        return Math.Max(1, (int)(extent / spacing));
    }

    private int SeedCount(Vector3 size, float spacing)
    {
        var area = AxisCount(size.X, spacing) * AxisCount(size.Y, spacing);
        if (_planar)
        {
            return area;
        }
        return area * AxisCount(size.Z, spacing);
    }
}
