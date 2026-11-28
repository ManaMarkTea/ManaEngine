using System.Runtime.InteropServices;
using ManaCore.Graphics;

namespace Mana.Code.Components;

/// <summary>Reconstructs a continuous waterline from the simulation and clips it against the collider outlines.</summary>
internal sealed class ManaFluidSurface
{
    private const int Samples = ManaFluidObstacles.SamplesPerCell;
    private readonly float[] _height;
    private readonly Vector2[] _field;
    private readonly (int First, int Last)[] _wet;
    private readonly (int Left, int Right, float Blend)[] _columns;

    public ManaFluidSurface(ManaFluidGrid grid)
    {
        _height = new float[grid.Columns * grid.Rows];
        _field = new Vector2[_height.Length];
        _wet = new (int, int)[grid.Rows];
        Texture = new ManaDynamicTexture(grid.Columns * Samples, grid.Rows * Samples);
        _columns = new (int, int, float)[Texture.Width];
        for (var x = 0; x < _columns.Length; x++)
        {
            _columns[x] = SampleAxis(x, grid.Columns);
        }
    }

    public ManaDynamicTexture Texture { get; }

    public void Draw(ManaFluidGrid grid, ReadOnlySpan<int> clip, Vector4 color)
    {
        BuildField(grid);
        var body = new Vector3(color.X * 0.77f, color.Y * 0.88f, color.Z);
        var empty = Pack(body, 0f);
        lock (Texture.Sync)
        {
            var pixels = MemoryMarshal.Cast<byte, uint>(Texture.Pixels.AsSpan());
            // Texture filtering also reads transparent texels. Give them the water's RGB to avoid black fringes.
            pixels.Fill(empty);
            for (var y = 0; y < Texture.Height; y++)
            {
                var (low, high, vertical) = SampleAxis(y, grid.Rows);
                var first = Math.Max(0, Math.Min(_wet[low].First, _wet[high].First) - 1) * Samples;
                var last = Math.Min(grid.Columns, Math.Max(_wet[low].Last, _wet[high].Last) + 2) * Samples;
                if (last <= first)
                {
                    continue;
                }
                var row0 = low * grid.Columns;
                var row1 = high * grid.Columns;
                var start = y * Texture.Width;
                for (var x = first; x < last; x++)
                {
                    var pixel = start + x;
                    if (!clip.IsEmpty && clip[pixel] != 0)
                    {
                        continue;
                    }

                    var (left, right, horizontal) = _columns[x];
                    var lower = Vector2.Lerp(_field[row0 + left], _field[row0 + right], horizontal);
                    var upper = Vector2.Lerp(_field[row1 + left], _field[row1 + right], horizontal);
                    var sample = Vector2.Lerp(lower, upper, vertical);
                    var coverage = Math.Clamp(sample.X * Samples + 0.5f, 0f, 1f);
                    var alpha = coverage * sample.Y * color.W;
                    if (alpha < 1f / 255f)
                    {
                        continue;
                    }

                    // The highlight follows the reconstructed free surface. Collider clipping only affects alpha.
                    var rim = Math.Clamp(1f - Math.Abs(sample.X) * 3.5f, 0f, 1f) * sample.Y * sample.Y * sample.Y * 0.28f;
                    pixels[pixel] = Pack(body + new Vector3(rim), alpha);
                }
            }
        }
        Texture.Publish();
    }

    private void BuildField(ManaFluidGrid grid)
    {
        var columns = grid.Columns;
        for (var y = 0; y < grid.Rows; y++)
        {
            var first = columns + 1;
            var last = -2;
            for (var x = 0; x < columns; x++)
            {
                var cell = y * columns + x;
                var fill = grid.Fill(cell);
                var density = 1f;
                if (fill < 0.008f)
                {
                    fill = 0f;
                }
                else
                {
                    first = Math.Min(first, x);
                    last = x;
                    var below = cell - columns;
                    var above = cell + columns;
                    if (y > 0 && !grid.Solid(below) && grid.Fill(below) < 0.8f && fill < 0.95f
                        && above < _height.Length && grid.Fill(above) > 0.04f)
                    {
                        // Falling water spans cells as a stream. Carry its density separately from its outline.
                        density = Math.Min(1f, MathF.Sqrt(fill) * 1.33f);
                        fill = 1f;
                    }
                }
                _height[cell] = fill;
                _field[cell].Y = density;
            }
            _wet[y] = (first, last);
        }

        for (var cell = 0; cell < _height.Length; cell++)
        {
            var height = _height[cell];
            var level = height - 0.5f;
            if (height == 1f && cell + columns < _height.Length)
            {
                level += _height[cell + columns];
            }
            else if (height == 0f && cell >= columns)
            {
                level += _height[cell - columns] - 1f;
            }
            _field[cell].X = level;
        }

        // Keep a thin stream translucent all the way out to its edge, including the blend into dry neighbours.
        for (var cell = 0; cell < _height.Length; cell++)
        {
            if (_height[cell] > 0f || grid.Solid(cell))
            {
                continue;
            }
            var x = cell % columns;
            var density = 0f;
            if (x > 0 && _height[cell - 1] > 0f)
            {
                density = _field[cell - 1].Y;
            }
            if (x + 1 < columns && _height[cell + 1] > 0f)
            {
                density = Math.Max(density, _field[cell + 1].Y);
            }
            if (cell >= columns && _height[cell - columns] > 0f)
            {
                density = Math.Max(density, _field[cell - columns].Y);
            }
            if (cell + columns < _height.Length && _height[cell + columns] > 0f)
            {
                density = Math.Max(density, _field[cell + columns].Y);
            }
            if (density > 0f)
            {
                _field[cell].Y = density;
            }
        }

        // A cell touching a diagonal is blocked for collision, but its open fraction still needs water colour.
        // Extend the neighbouring surface into that fraction, then apply the finer collider mask at draw time.
        for (var cell = 0; cell < _height.Length; cell++)
        {
            if (!grid.Solid(cell))
            {
                continue;
            }
            var sample = new Vector2(-1.5f, 1f);
            var x = cell % columns;
            if (x > 0)
            {
                Extend(grid, cell - 1, 0f, ref sample);
            }
            if (x + 1 < columns)
            {
                Extend(grid, cell + 1, 0f, ref sample);
            }
            if (cell >= columns)
            {
                Extend(grid, cell - columns, -1f, ref sample);
            }
            if (cell + columns < _height.Length)
            {
                Extend(grid, cell + columns, 1f, ref sample);
            }
            _field[cell] = sample;
            if (sample.X > -0.5f)
            {
                ref var wet = ref _wet[cell / columns];
                wet.First = Math.Min(wet.First, x);
                wet.Last = Math.Max(wet.Last, x);
            }
        }
    }

    private void Extend(ManaFluidGrid grid, int cell, float offset, ref Vector2 sample)
    {
        if (!grid.Solid(cell) && _height[cell] > 0f && _field[cell].X + offset > sample.X)
        {
            sample = _field[cell];
            sample.X += offset;
        }
    }

    private static (int First, int Second, float Blend) SampleAxis(int pixel, int length)
    {
        var position = (pixel + 0.5f) / Samples - 0.5f;
        var first = (int)MathF.Floor(position);
        return (Math.Max(0, first), Math.Min(length - 1, first + 1), position - first);
    }

    private static uint Pack(Vector3 color, float alpha) =>
        Channel(color.X) | Channel(color.Y) << 8 | Channel(color.Z) << 16 | Channel(alpha) << 24;

    private static uint Channel(float value) => (uint)(Math.Clamp(value, 0f, 1f) * 255f + 0.5f);
}
