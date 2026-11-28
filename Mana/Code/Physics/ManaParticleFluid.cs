namespace Mana.Code;

/// <summary>Position-based particle fluid after Macklin and Müller. Equal-mass particles trade position corrections to resist compression.</summary>
internal sealed class ManaParticleFluid
{
    public const int MaximumParticles = 3600;
    private const int NeighbourLimit = 64;
    private readonly Vector3 _size;
    private readonly float _spacing;
    private readonly float _radius;
    private readonly float _support;
    private readonly float _inverseSupportSquared;
    private readonly float _restDensity;
    private readonly int _width;
    private readonly int _height;
    private readonly int _depth;
    private readonly int[] _heads;
    private readonly int[] _links;
    private readonly int[] _neighbours;
    private readonly int[] _counts;
    private readonly Vector3[] _positions;
    private readonly Vector3[] _predicted;
    private readonly Vector3[] _velocity;
    private readonly Vector3[] _changes;
    private readonly float[] _pressure;

    public ManaParticleFluid(Vector3 size, Vector3 start, Vector3 end, float spacing)
    {
        _size = size;
        var fill = Vector3.Max(Vector3.Zero, end - start);
        var step = spacing;
        while (SeedCount(fill, step) > MaximumParticles)
        {
            step *= 1.07f;
        }
        _spacing = step;
        _radius = Math.Min(step * 0.45f, Math.Min(size.X, Math.Min(size.Y, size.Z)) * 0.49f);
        _support = step * 1.9f;
        _inverseSupportSquared = 1f / (_support * _support);
        _width = (int)(size.X / _support) + 1;
        _height = (int)(size.Y / _support) + 1;
        _depth = (int)(size.Z / _support) + 1;
        _heads = new int[_width * _height * _depth];

        var density = 0f;
        for (var z = -1; z <= 1; z++)
        {
            for (var y = -1; y <= 1; y++)
            {
                for (var x = -1; x <= 1; x++)
                {
                    density += Weight((x * x + y * y + z * z) / (1.9f * 1.9f));
                }
            }
        }
        // A slightly lower threshold offsets the density the free surface loses to its missing neighbours.
        _restDensity = density * 0.96f;

        _positions = new Vector3[SeedCount(fill, step)];
        _predicted = new Vector3[_positions.Length];
        _velocity = new Vector3[_positions.Length];
        _changes = new Vector3[_positions.Length];
        _pressure = new float[_positions.Length];
        _links = new int[_positions.Length];
        _neighbours = new int[_positions.Length * NeighbourLimit];
        _counts = new int[_positions.Length];
        var count = 0;
        var random = new Random(27);
        var counts = new Vector3(AxisCount(fill.X, step), AxisCount(fill.Y, step), AxisCount(fill.Z, step));
        var padding = Vector3.Max(Vector3.Zero, (fill - counts * step) * 0.5f);
        var axisSpacing = Vector3.Min(fill, new Vector3(step));
        for (var z = 0; z < (int)counts.Z; z++)
        {
            for (var y = 0; y < (int)counts.Y; y++)
            {
                for (var x = 0; x < (int)counts.X; x++)
                {
                    var jitter = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) - new Vector3(0.5f);
                    var point = start + padding + (new Vector3(x, y, z) + new Vector3(0.5f) + jitter * 0.12f) * axisSpacing;
                    _positions[count++] = ConstrainToBounds(point);
                }
            }
        }
    }

    public float Spacing => _spacing;
    public ReadOnlySpan<Vector3> Positions => _positions;

    public void Step(float dt, Vector3 gravity, float viscosity, ManaFluidColliders colliders, bool movingColliders)
    {
        var acceleration = gravity * dt;
        for (var i = 0; i < _positions.Length; i++)
        {
            _velocity[i] = Limit(_velocity[i] + acceleration, _spacing * 1.5f / dt);
            var start = _positions[i];
            var next = ConstrainToBounds(start + _velocity[i] * dt);
            _predicted[i] = ConstrainToBounds(colliders.Project(start, next, _radius, movingColliders));
        }

        FindNeighbours();
        for (var iteration = 0; iteration < 2; iteration++)
        {
            SolveDensity();
            for (var i = 0; i < _positions.Length; i++)
            {
                var start = _predicted[i];
                var next = ConstrainToBounds(start + Limit(_changes[i], _spacing * 0.24f));
                _predicted[i] = ConstrainToBounds(colliders.Project(start, next, _radius, false));
            }
        }

        for (var i = 0; i < _positions.Length; i++)
        {
            _velocity[i] = (_predicted[i] - _positions[i]) / dt;
            _positions[i] = _predicted[i];
        }
        if (viscosity > 0f)
        {
            SmoothVelocities(viscosity);
        }
    }

    private void FindNeighbours()
    {
        Array.Fill(_heads, -1);
        for (var i = 0; i < _predicted.Length; i++)
        {
            Cell(_predicted[i], out var x, out var y, out var z);
            var cell = Index(x, y, z);
            _links[i] = _heads[cell];
            _heads[cell] = i;
        }
        for (var i = 0; i < _predicted.Length; i++)
        {
            var point = _predicted[i];
            Cell(point, out var cx, out var cy, out var cz);
            var count = 0;
            var offset = i * NeighbourLimit;
            for (var z = Math.Max(0, cz - 1); z <= Math.Min(_depth - 1, cz + 1); z++)
            {
                for (var y = Math.Max(0, cy - 1); y <= Math.Min(_height - 1, cy + 1); y++)
                {
                    for (var x = Math.Max(0, cx - 1); x <= Math.Min(_width - 1, cx + 1); x++)
                    {
                        for (var j = _heads[Index(x, y, z)]; j >= 0 && count < NeighbourLimit; j = _links[j])
                        {
                            if (i != j && Vector3.DistanceSquared(point, _predicted[j]) < _support * _support)
                            {
                                _neighbours[offset + count++] = j;
                            }
                        }
                    }
                }
            }
            _counts[i] = count;
        }
    }

    private void SolveDensity()
    {
        var derivative = -6f * _inverseSupportSquared / _restDensity;
        var softness = 0.35f * _inverseSupportSquared;
        for (var i = 0; i < _predicted.Length; i++)
        {
            var point = _predicted[i];
            var density = 1f;
            var selfGradient = Vector3.Zero;
            var gradientsSquared = 0f;
            var neighbours = _neighbours.AsSpan(i * NeighbourLimit, _counts[i]);
            foreach (var j in neighbours)
            {
                var delta = point - _predicted[j];
                var weight = Math.Max(0f, 1f - delta.LengthSquared() * _inverseSupportSquared);
                var square = weight * weight;
                density += square * weight;
                var gradient = delta * (derivative * square);
                selfGradient += gradient;
                gradientsSquared += gradient.LengthSquared();
            }
            // Limit tension at the free surface so drops stay together without heavy particle clumping.
            var error = Math.Max(-0.045f, density / _restDensity - 1f);
            _pressure[i] = -error / (gradientsSquared + selfGradient.LengthSquared() + softness);
        }
        for (var i = 0; i < _predicted.Length; i++)
        {
            var point = _predicted[i];
            var correction = Vector3.Zero;
            foreach (var j in _neighbours.AsSpan(i * NeighbourLimit, _counts[i]))
            {
                var delta = point - _predicted[j];
                var weight = Math.Max(0f, 1f - delta.LengthSquared() * _inverseSupportSquared);
                var repel = 0.005f * _support * _support * weight * weight * weight;
                correction += delta * ((_pressure[i] + _pressure[j] - repel) * derivative * weight * weight);
            }
            _changes[i] = correction;
        }
    }

    private void SmoothVelocities(float viscosity)
    {
        for (var i = 0; i < _positions.Length; i++)
        {
            var change = Vector3.Zero;
            var total = 1f;
            foreach (var j in _neighbours.AsSpan(i * NeighbourLimit, _counts[i]))
            {
                var weight = Weight(Vector3.DistanceSquared(_positions[i], _positions[j]) * _inverseSupportSquared);
                change += (_velocity[j] - _velocity[i]) * weight;
                total += weight;
            }
            _changes[i] = change * (viscosity / total);
        }
        for (var i = 0; i < _velocity.Length; i++)
        {
            _velocity[i] += _changes[i];
        }
    }

    private Vector3 ConstrainToBounds(Vector3 point) => Vector3.Clamp(point, new Vector3(_radius), _size - new Vector3(_radius));

    private void Cell(Vector3 point, out int x, out int y, out int z)
    {
        x = (int)(point.X / _support);
        y = (int)(point.Y / _support);
        z = (int)(point.Z / _support);
    }

    private int Index(int x, int y, int z) => (z * _height + y) * _width + x;

    private static Vector3 Limit(Vector3 value, float max)
    {
        var length = value.LengthSquared();
        if (length > max * max)
        {
            return value * (max / MathF.Sqrt(length));
        }
        return value;
    }

    private static float Weight(float distanceSquared)
    {
        var fraction = Math.Max(0f, 1f - distanceSquared);
        return fraction * fraction * fraction;
    }

    private static int AxisCount(float extent, float spacing)
    {
        if (extent <= 0f)
        {
            return 0;
        }
        return Math.Max(1, (int)(extent / spacing));
    }

    private static int SeedCount(Vector3 size, float spacing) => AxisCount(size.X, spacing) * AxisCount(size.Y, spacing) * AxisCount(size.Z, spacing);
}
