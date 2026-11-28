using ManaCore.Graphics;

namespace Mana.Code.Shapes;

/// <summary>Samples the particle density and joins the intersected cells into a surface mesh.</summary>
internal sealed class ManaParticleFluidSurface(Vector3 size, float spacing)
{
    // Corner indices use the XYZ bits. Every edge starts at a corner whose bit in that axis is clear.
    private static readonly (int A, int B)[] Edges =
    [
        (0, 1), (2, 3), (4, 5), (6, 7), (0, 2), (1, 3), (4, 6), (5, 7), (0, 4), (1, 5), (2, 6), (3, 7)
    ];
    private const float SurfaceDensity = 0.69f;
    private readonly float _step = spacing * 0.65f;
    private readonly float _radius = spacing * 1.7f;
    private readonly int _width = (int)MathF.Ceiling(size.X / (spacing * 0.65f)) + 3;
    private readonly int _height = (int)MathF.Ceiling(size.Y / (spacing * 0.65f)) + 3;
    private readonly int _depth = (int)MathF.Ceiling(size.Z / (spacing * 0.65f)) + 3;
    private float[] _density = [];
    private float[] _waterDepth = [];
    private int[] _vertices = [];
    private readonly List<Vector3> _positions = new();
    private readonly List<Vector3> _normals = new();
    private readonly List<Vector4> _colors = new();
    private readonly List<uint> _triangles = new();
    private Vector3 _firstSample;
    private Vector3 _lastSample;
    private Vector3[] _sums = [];
    private int[] _counts = [];

    public ManaMeshCpuData Build(ReadOnlySpan<Vector3> particles, float fadeDistance, float darkening)
    {
        var length = _width * _height * _depth;
        if (_density.Length != length)
        {
            _density = new float[length];
            _vertices = new int[length];
        }
        Array.Clear(_density);
        Array.Fill(_vertices, -1);
        _positions.Clear();
        _normals.Clear();
        _colors.Clear();
        _triangles.Clear();
        _firstSample = new Vector3(_width, _height, _depth);
        _lastSample = Vector3.Zero;
        foreach (var particle in particles)
        {
            Splat(particle);
        }
        if (darkening > 0f)
        {
            if (_waterDepth.Length != length)
            {
                _waterDepth = new float[length];
            }
            MeasureWaterDepth();
        }
        BuildVertices(1f / fadeDistance, darkening);
        BuildFaces();
        SmoothSurface();

        var count = _positions.Count;
        var coordinates = new Vector2[count];
        return new ManaMeshCpuData
        {
            Positions = _positions.ToArray(), Normals = _normals.ToArray(), Indexes = _triangles.ToArray(),
            Colors = _colors.ToArray(), TextureCoordinates0 = coordinates, TextureCoordinates1 = coordinates, Unshared = true
        };
    }

    private void Splat(Vector3 point)
    {
        var unit = point / _step + Vector3.One;
        var radius = _radius / _step;
        var inverseRadiusSquared = 1f / (radius * radius);
        var min = Vector3.Max(Vector3.One, unit - new Vector3(radius));
        var max = Vector3.Min(new Vector3(_width - 2, _height - 2, _depth - 2), unit + new Vector3(radius));
        _firstSample = Vector3.Min(_firstSample, min);
        _lastSample = Vector3.Max(_lastSample, max);
        for (var z = (int)MathF.Ceiling(min.Z); z <= (int)max.Z; z++)
        {
            for (var y = (int)MathF.Ceiling(min.Y); y <= (int)max.Y; y++)
            {
                var yzDistance = (unit.Y - y) * (unit.Y - y) + (unit.Z - z) * (unit.Z - z);
                var row = Index(0, y, z);
                for (var x = (int)MathF.Ceiling(min.X); x <= (int)max.X; x++)
                {
                    var distance = (unit.X - x) * (unit.X - x) + yzDistance;
                    var weight = Math.Max(0f, 1f - distance * inverseRadiusSquared);
                    _density[row + x] += weight * weight * weight;
                }
            }
        }
    }

    private void MeasureWaterDepth()
    {
        // Accumulate only the continuous span of water in each column. Air gaps reset the thickness.
        var firstY = (int)_firstSample.Y;
        for (var z = (int)_firstSample.Z - 1; z <= (int)_lastSample.Z + 1; z++)
        {
            for (var y = firstY; y <= (int)_lastSample.Y; y++)
            {
                for (var x = (int)_firstSample.X - 1; x <= (int)_lastSample.X + 1; x++)
                {
                    var cell = Index(x, y, z);
                    var density = _density[cell];
                    if (density < SurfaceDensity)
                    {
                        continue;
                    }
                    var below = _density[cell - _width];
                    if (y > firstY && below >= SurfaceDensity)
                    {
                        _waterDepth[cell] = _waterDepth[cell - _width] + _step;
                    }
                    else
                    {
                        _waterDepth[cell] = _step * (density - SurfaceDensity) / Math.Max(1e-6f, density - below);
                    }
                }
            }
        }
    }

    private void BuildVertices(float inverseFade, float darkening)
    {
        Span<float> samples = stackalloc float[8];
        Span<int> corners = stackalloc int[8];
        for (var z = (int)_firstSample.Z - 1; z <= (int)_lastSample.Z; z++)
        {
            for (var y = (int)_firstSample.Y - 1; y <= (int)_lastSample.Y; y++)
            {
                for (var x = (int)_firstSample.X - 1; x <= (int)_lastSample.X; x++)
                {
                    var cell = Index(x, y, z);
                    var bits = 0;
                    for (var corner = 0; corner < 8; corner++)
                    {
                        corners[corner] = cell + (corner & 1) + (corner >> 1 & 1) * _width + (corner >> 2) * _width * _height;
                        samples[corner] = _density[corners[corner]] - SurfaceDensity;
                        if (samples[corner] >= 0f)
                        {
                            bits |= 1 << corner;
                        }
                    }
                    if (bits == 0 || bits == 255)
                    {
                        continue;
                    }

                    var position = Vector3.Zero;
                    var intersections = 0;
                    foreach (var (a, b) in Edges)
                    {
                        if ((samples[a] >= 0f) != (samples[b] >= 0f))
                        {
                            var t = samples[a] / (samples[a] - samples[b]);
                            position += Vector3.Lerp(Corner(a), Corner(b), t);
                            intersections++;
                        }
                    }
                    _vertices[cell] = _positions.Count;
                    position /= intersections;
                    var local = (new Vector3(x - 1, y - 1, z - 1) + position) * _step;
                    _positions.Add(Vector3.Clamp(local, Vector3.Zero, size));
                    var color = Vector4.One;
                    if (darkening > 0f)
                    {
                        color = DepthColor(bits, corners, position, inverseFade, darkening);
                    }
                    _colors.Add(color);

                    var gradient = new Vector3(samples[0] + samples[2] + samples[4] + samples[6] - samples[1] - samples[3] - samples[5] - samples[7],
                        samples[0] + samples[1] + samples[4] + samples[5] - samples[2] - samples[3] - samples[6] - samples[7],
                        samples[0] + samples[1] + samples[2] + samples[3] - samples[4] - samples[5] - samples[6] - samples[7]);
                    if (gradient.LengthSquared() < 1e-10f)
                    {
                        gradient = Vector3.UnitY;
                    }
                    _normals.Add(Vector3.Normalize(gradient));
                }
            }
        }
    }

    private Vector4 DepthColor(int inside, ReadOnlySpan<int> corners, Vector3 vertex, float inverseFade, float darkening)
    {
        var distance = 0f;
        var sum = 0f;
        for (var corner = 0; corner < 8; corner++)
        {
            if ((inside & (1 << corner)) == 0)
            {
                continue;
            }
            var delta = vertex - Corner(corner);
            var weight = 1f / (0.2f + delta.LengthSquared());
            distance += Math.Max(0f, _waterDepth[corners[corner]] + delta.Y * _step) * weight;
            sum += weight;
        }
        var t = Math.Clamp(distance * inverseFade / sum, 0f, 1f);
        var attenuation = t * t * (3f - 2f * t) * darkening;
        return new Vector4(Vector3.One - new Vector3(0.55f, 0.64f, 0.43f) * attenuation, 1f);
    }

    private void BuildFaces()
    {
        var slice = _width * _height;
        for (var z = (int)_firstSample.Z - 1; z <= (int)_lastSample.Z; z++)
        {
            for (var y = (int)_firstSample.Y - 1; y <= (int)_lastSample.Y; y++)
            {
                for (var x = (int)_firstSample.X - 1; x <= (int)_lastSample.X; x++)
                {
                    var cell = Index(x, y, z);
                    if (_vertices[cell] < 0)
                    {
                        continue;
                    }
                    var inside = _density[cell] >= SurfaceDensity;
                    if (y > 0 && z > 0 && inside != (_density[cell + 1] >= SurfaceDensity))
                    {
                        Face(cell, _width, slice, inside);
                    }
                    if (z > 0 && x > 0 && inside != (_density[cell + _width] >= SurfaceDensity))
                    {
                        Face(cell, slice, 1, inside);
                    }
                    if (x > 0 && y > 0 && inside != (_density[cell + slice] >= SurfaceDensity))
                    {
                        Face(cell, 1, _width, inside);
                    }
                }
            }
        }
    }

    private void SmoothSurface()
    {
        // A light relaxation removes the sampling grid's ridges while preserving the shape of small drops.
        var count = _positions.Count;
        if (_sums.Length < count)
        {
            _sums = new Vector3[count * 2];
            _counts = new int[count * 2];
        }
        Array.Clear(_sums, 0, count);
        Array.Clear(_counts, 0, count);
        for (var face = 0; face < _triangles.Count; face += 3)
        {
            var a = (int)_triangles[face];
            var b = (int)_triangles[face + 1];
            var c = (int)_triangles[face + 2];
            _sums[a] += _positions[b] + _positions[c];
            _sums[b] += _positions[a] + _positions[c];
            _sums[c] += _positions[a] + _positions[b];
            _counts[a] += 2;
            _counts[b] += 2;
            _counts[c] += 2;
        }
        for (var i = 0; i < count; i++)
        {
            if (_counts[i] > 0)
            {
                _positions[i] = Vector3.Lerp(_positions[i], _sums[i] / _counts[i], 0.34f);
            }
        }
    }

    private void Face(int cell, int u, int v, bool inside)
    {
        var a = _vertices[cell];
        var b = _vertices[cell - u];
        var c = _vertices[cell - u - v];
        var d = _vertices[cell - v];
        if (b < 0 || c < 0 || d < 0)
        {
            return;
        }
        if (!inside)
        {
            (b, d) = (d, b);
        }
        _triangles.Add((uint)a);
        _triangles.Add((uint)b);
        _triangles.Add((uint)c);
        _triangles.Add((uint)a);
        _triangles.Add((uint)c);
        _triangles.Add((uint)d);
    }

    private int Index(int x, int y, int z) => (z * _height + y) * _width + x;

    private static Vector3 Corner(int corner) => new(corner & 1, corner >> 1 & 1, corner >> 2);
}
