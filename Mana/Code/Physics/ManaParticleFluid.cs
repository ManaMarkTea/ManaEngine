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
    private readonly int[] _heads, _links, _pairCounts;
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
        _width = (int)(size.X / _support) + 1;
        _height = (int)(size.Y / _support) + 1;
        _depth = (int)(size.Z * extent / _support) + 1;
        _heads = new int[_width * _height * _depth];
        _links = new int[capacity];
        _pairCounts = new int[capacity];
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
        for (var i = 0; i < _count; i++)
        {
            _velocity[i] = Limit(_velocity[i] + acceleration, speedLimit);
            var start = _positions[i];
            var next = Constrain(start + _velocity[i] * dt);
            _predicted[i] = Constrain(colliders.Project(start, next, _radius, movingColliders));
        }

        FindPairs();
        var correctionLimit = Spacing * 0.24f;
        for (var iteration = 0; iteration < 2; iteration++)
        {
            SolveDensity();
            for (var i = 0; i < _count; i++)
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

        var inverseTime = 1f / dt;
        for (var i = 0; i < _count; i++)
        {
            _velocity[i] = (_predicted[i] - _positions[i]) * inverseTime;
            _positions[i] = _predicted[i];
        }
        if (viscosity > 0f)
        {
            SmoothVelocities(viscosity);
        }
        if (_drain)
        {
            RemoveEscapedParticles();
        }
    }

    private void FindPairs()
    {
        Array.Fill(_heads, -1);
        Array.Clear(_pairCounts, 0, _count);
        _pairs.Clear();
        for (var i = 0; i < _count; i++)
        {
            var point = _predicted[i];
            var cx = Math.Clamp((int)(point.X / _support), 0, _width - 1);
            var cy = Math.Clamp((int)(point.Y / _support), 0, _height - 1);
            var cz = Math.Clamp((int)(point.Z / _support), 0, _depth - 1);
            var x0 = Math.Max(0, cx - 1);
            var x1 = Math.Min(_width - 1, cx + 1);
            var y0 = Math.Max(0, cy - 1);
            var y1 = Math.Min(_height - 1, cy + 1);
            var z1 = Math.Min(_depth - 1, cz + 1);
            for (var z = Math.Max(0, cz - 1); z <= z1; z++)
            {
                for (var y = y0; y <= y1; y++)
                {
                    var row = (z * _height + y) * _width;
                    for (var x = x0; x <= x1; x++)
                    {
                        for (var j = _heads[row + x]; j >= 0 && _pairCounts[i] < NeighbourLimit; j = _links[j])
                        {
                            if (_pairCounts[j] < NeighbourLimit && Vector3.DistanceSquared(point, _predicted[j]) < _support * _support)
                            {
                                _pairs.Add((i, j));
                                _pairCounts[i]++;
                                _pairCounts[j]++;
                            }
                        }
                    }
                }
            }
            var cell = (cz * _height + cy) * _width + cx;
            _links[i] = _heads[cell];
            _heads[cell] = i;
        }
        if (_gradients.Length < _pairs.Count)
        {
            _gradients = new Vector4[_pairs.Count * 2];
        }
    }

    private void SolveDensity()
    {
        var derivative = -6f * _inverseSupportSquared / _restDensity;
        var softness = 0.35f * _inverseSupportSquared;
        Array.Fill(_density, 1f, 0, _count);
        Array.Clear(_selfGradients, 0, _count);
        Array.Clear(_gradientSquared, 0, _count);
        for (var pair = 0; pair < _pairs.Count; pair++)
        {
            var (a, b) = _pairs[pair];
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
        for (var pair = 0; pair < _pairs.Count; pair++)
        {
            var (a, b) = _pairs[pair];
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
        foreach (var (a, b) in _pairs)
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
