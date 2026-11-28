using System.Runtime.InteropServices;
using ManaCore.Graphics;

namespace Mana.Code.Components;

/// <summary>Draws the level set of the planar particles and clips it to the same collider slice used by 2D effects.</summary>
internal sealed class ManaParticleFluidPicture
{
    private const int Samples = 6;
    private const float EdgeDensity = 0.43f;
    private readonly ManaFluidObstacles _clip;
    private readonly Vector2 _pixelsPerUnit;
    private readonly float _support;
    private readonly float[] _density;
    private readonly float[] _edgeDistance;
    private readonly float[] _sampleX;
    private readonly float[] _sampleY;

    public ManaParticleFluidPicture(Vector2 size, float spacing)
    {
        var columns = Math.Clamp((int)MathF.Ceiling(size.X / spacing), 1, 144);
        var rows = Math.Clamp((int)MathF.Ceiling(size.Y / spacing), 1, 144);
        var grid = new ManaFluidGrid(columns, rows);
        _clip = new ManaFluidObstacles(grid, Samples);
        Texture = new ManaDynamicTexture(columns * Samples, rows * Samples);
        _pixelsPerUnit = new Vector2(Texture.Width / size.X, Texture.Height / size.Y);
        _support = 1.63f * spacing;
        _density = new float[Texture.Width * Texture.Height];
        _edgeDistance = new float[(Texture.Width + 2) * (Texture.Height + 2)];
        _sampleX = SamplePositions(Texture.Width, _pixelsPerUnit.X);
        _sampleY = SamplePositions(Texture.Height, _pixelsPerUnit.Y);
    }

    public ManaDynamicTexture Texture { get; }

    public void RefreshClip(ManaPhysics? physics, Matrix4x4 inverse)
    {
        if (physics != null)
        {
            _clip.Refresh(physics, inverse * Matrix4x4.CreateScale(_pixelsPerUnit.X / Samples, _pixelsPerUnit.Y / Samples, 1f));
        }
    }

    public bool IsSolid(Vector3 point)
    {
        var x = Math.Clamp((int)(point.X * _pixelsPerUnit.X), 0, Texture.Width - 1);
        var y = Math.Clamp((int)(point.Y * _pixelsPerUnit.Y), 0, Texture.Height - 1);
        return _clip.RenderMask[y * Texture.Width + x] != 0;
    }

    public void Draw(ReadOnlySpan<Vector3> positions, Vector4 color, float fadeDistance, float darkening, bool drainAtEdges)
    {
        Array.Clear(_density);
        var inverseSupportSquared = 1f / (_support * _support);
        var width = Texture.Width;
        var height = Texture.Height;
        foreach (var point in positions)
        {
            var x0 = Math.Max(0, (int)((point.X - _support) * _pixelsPerUnit.X));
            var x1 = Math.Min(width - 1, (int)((point.X + _support) * _pixelsPerUnit.X));
            var y0 = Math.Max(0, (int)((point.Y - _support) * _pixelsPerUnit.Y));
            var y1 = Math.Min(height - 1, (int)((point.Y + _support) * _pixelsPerUnit.Y));
            for (var y = y0; y <= y1; y++)
            {
                var deltaY = _sampleY[y] - point.Y;
                var ySquared = deltaY * deltaY;
                var offset = y * width;
                for (var x = x0; x <= x1; x++)
                {
                    var deltaX = _sampleX[x] - point.X;
                    var weight = Math.Max(0f, 1f - (deltaX * deltaX + ySquared) * inverseSupportSquared);
                    _density[offset + x] += weight * weight * weight;
                }
            }
        }

        var depth = darkening > 0f;
        if (depth)
        {
            MeasureEdgeDistance(fadeDistance, drainAtEdges);
        }
        var stride = width + 2;
        var inverseFade = 1f / fadeDistance;
        var body = new Vector3(color.X * 0.78f, color.Y * 0.89f, color.Z);
        var empty = Pack(body, 0f);
        lock (Texture.Sync)
        {
            var pixels = MemoryMarshal.Cast<byte, uint>(Texture.Pixels.AsSpan());
            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                var depthRow = (y + 1) * stride + 1;
                for (var x = 0; x < width; x++)
                {
                    var i = row + x;
                    var density = _density[i];
                    if (density <= EdgeDensity || _clip.RenderMask[i] != 0)
                    {
                        pixels[i] = empty;
                        continue;
                    }
                    var attenuation = 0f;
                    if (depth)
                    {
                        var t = _edgeDistance[depthRow + x] * inverseFade;
                        attenuation = t * t * (3f - 2f * t) * darkening;
                    }
                    var alpha = color.W * Math.Clamp((density - EdgeDensity) * 5f, 0f, 1f);
                    var rim = Math.Clamp(1f - Math.Abs(density - 0.65f) * 2.9f, 0f, 1f) * 0.24f * (1f - attenuation);
                    var shaded = body * (Vector3.One - new Vector3(0.67f, 0.75f, 0.54f) * attenuation);
                    pixels[i] = Pack(shaded + new Vector3(rim), alpha);
                }
            }
        }
        Texture.Publish();
    }

    private void MeasureEdgeDistance(float limit, bool drainAtEdges)
    {
        var width = Texture.Width;
        var height = Texture.Height;
        var stride = width + 2;
        var xStep = 1f / _pixelsPerUnit.X;
        var yStep = 1f / _pixelsPerUnit.Y;
        var diagonal = MathF.Sqrt(xStep * xStep + yStep * yStep);
        // Only free air seeds the distance. Sweeping across obstacles keeps the color smooth at their corners.
        var border = float.PositiveInfinity;
        if (drainAtEdges)
        {
            border = 0f;
        }
        _edgeDistance.AsSpan(0, stride).Fill(border);
        _edgeDistance.AsSpan((height + 1) * stride, stride).Fill(border);
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var target = (y + 1) * stride;
            _edgeDistance[target] = border;
            _edgeDistance[target + width + 1] = border;
            for (var x = 0; x < width; x++)
            {
                var pixel = row + x;
                var distance = 0f;
                if (_clip.RenderMask[pixel] != 0 || _density[pixel] > EdgeDensity)
                {
                    distance = limit;
                }
                _edgeDistance[target + x + 1] = distance;
            }
        }
        SweepDistances(1, 1, width, height, stride, xStep, yStep, diagonal);
        SweepDistances(width, height, 1, 1, stride, xStep, yStep, diagonal);
    }

    private void SweepDistances(int x0, int y0, int x1, int y1, int stride, float dx, float dy, float diagonal)
    {
        var direction = 1;
        if (x0 > x1 || y0 > y1)
        {
            direction = -1;
        }
        for (var y = y0; y != y1 + direction; y += direction)
        {
            var row = y * stride;
            var previous = row - direction * stride;
            for (var x = x0; x != x1 + direction; x += direction)
            {
                var cell = row + x;
                var current = _edgeDistance[cell];
                if (current <= 0f)
                {
                    continue;
                }
                var axial = Math.Min(_edgeDistance[cell - direction] + dx, _edgeDistance[previous + x] + dy);
                var oblique = Math.Min(_edgeDistance[previous + x - 1], _edgeDistance[previous + x + 1]) + diagonal;
                _edgeDistance[cell] = Math.Min(current, Math.Min(axial, oblique));
            }
        }
    }

    private static float[] SamplePositions(int count, float pixelsPerUnit)
    {
        var samples = new float[count];
        for (var i = 0; i < count; i++)
        {
            samples[i] = (i + 0.5f) / pixelsPerUnit;
        }
        return samples;
    }

    private static uint Pack(Vector3 color, float alpha) =>
        Channel(color.X) | Channel(color.Y) << 8 | Channel(color.Z) << 16 | Channel(alpha) << 24;

    private static uint Channel(float value) => (uint)(Math.Clamp(value, 0f, 1f) * 255f + 0.5f);
}
