namespace Mana.Code;

/// <summary>A fixed grid of liquid volumes. Each cell holds one unit at rest and slightly more under pressure.</summary>
internal sealed class ManaFluidGrid(int columns, int rows)
{
    private const float Compression = 0.06f;
    private const float MinimumFlow = 0.0001f;
    private float[] _volume = new float[columns * rows];
    private float[] _next = new float[columns * rows];

    public int Columns { get; } = columns;
    public int Rows { get; } = rows;
    public int[] Obstacles { get; } = new int[columns * rows];
    public bool Solid(int index) => Obstacles[index] != 0;
    public float Volume(int index) => _volume[index];
    public float Fill(int index) => Solid(index) ? 0f : Math.Min(1f, _volume[index]);

    public void Clear() => Array.Clear(_volume);

    public bool Add(int index, float amount)
    {
        if (!Solid(index))
        {
            var previous = _volume[index];
            _volume[index] += Math.Min(amount, Math.Max(0f, 1f - previous));
            return previous != _volume[index];
        }
        return false;
    }

    public bool Step(bool drainAtEdges)
    {
        Array.Copy(_volume, _next, _volume.Length);
        for (var y = 0; y < Rows; y++)
        {
            for (var x = 0; x < Columns; x++)
            {
                var cell = y * Columns + x;
                var available = _volume[cell];
                if (available < MinimumFlow)
                {
                    continue;
                }

                var below = cell - Columns;
                var above = cell + Columns;
                if (Solid(cell))
                {
                    // A moving obstacle displaces liquid into adjacent open cells. If all four are covered,
                    // keep its volume until a neighbour opens up, so even a wide piston cannot erase water.
                    var open = 0;
                    open += OpenNeighbour(x > 0, cell - 1);
                    open += OpenNeighbour(x + 1 < Columns, cell + 1);
                    open += OpenNeighbour(y > 0, below);
                    open += OpenNeighbour(y + 1 < Rows, above);
                    if (open > 0)
                    {
                        var share = available / open;
                        Displace(x > 0, cell - 1, share);
                        Displace(x + 1 < Columns, cell + 1, share);
                        Displace(y > 0, below, share);
                        Displace(y + 1 < Rows, above, share);
                        _next[cell] -= available;
                    }
                    continue;
                }

                if (y > 0 && !Solid(below))
                {
                    var flow = StableLowerVolume(available + _volume[below]) - _volume[below];
                    Transfer(cell, below, Math.Min(flow * 0.75f, 1f), ref available);
                }
                else if (y == 0 && drainAtEdges)
                {
                    Transfer(cell, -1, available, ref available);
                }

                // Work out both side flows with the same remaining volume, so the left and right are symmetric.
                var left = cell - 1;
                var right = cell + 1;
                if (x == 0)
                {
                    left = -1;
                }
                if (x + 1 == Columns)
                {
                    right = -1;
                }
                var leftFlow = SideFlow(left, available, drainAtEdges);
                var rightFlow = SideFlow(right, available, drainAtEdges);
                Transfer(cell, left, leftFlow, ref available);
                Transfer(cell, right, rightFlow, ref available);

                if (y + 1 < Rows && !Solid(above))
                {
                    var flow = available - StableLowerVolume(available + _volume[above]);
                    Transfer(cell, above, Math.Min(flow * 0.5f, 1f), ref available);
                }
                else if (y + 1 == Rows && drainAtEdges)
                {
                    Transfer(cell, -1, (available - 1f) * 0.5f, ref available);
                }
            }
        }
        var changed = !_volume.AsSpan().SequenceEqual(_next);
        (_volume, _next) = (_next, _volume);
        return changed;
    }

    private int OpenNeighbour(bool inBounds, int index)
    {
        if (inBounds && !Solid(index))
        {
            return 1;
        }
        return 0;
    }

    private void Displace(bool inBounds, int index, float amount)
    {
        if (inBounds && !Solid(index))
        {
            _next[index] += amount;
        }
    }

    private float SideFlow(int neighbour, float available, bool drainAtEdges)
    {
        if (neighbour < 0)
        {
            if (drainAtEdges)
            {
                return available * 0.22f;
            }
            return 0f;
        }
        if (Solid(neighbour))
        {
            return 0f;
        }
        return Math.Min((available - _volume[neighbour]) * 0.22f, 1f);
    }

    private void Transfer(int from, int to, float amount, ref float available)
    {
        amount = Math.Min(amount, available);
        if (amount < MinimumFlow)
        {
            return;
        }
        available -= amount;
        _next[from] -= amount;
        if (to >= 0)
        {
            _next[to] += amount;
        }
    }

    // One full cell over a lower one compresses it by Compression. This also lets liquid rise in connected vessels.
    private static float StableLowerVolume(float total)
    {
        if (total <= 1f)
        {
            return total;
        }
        if (total < 2f + Compression)
        {
            return (1f + total * Compression) / (1f + Compression);
        }
        return (total + Compression) * 0.5f;
    }
}
