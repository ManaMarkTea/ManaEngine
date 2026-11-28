namespace Mana.Code;

/// <summary>A fixed grid of liquid volumes. Each cell holds one unit at rest and slightly more under pressure.</summary>
internal sealed class ManaFluidGrid(int columns, int rows)
{
    private const float Compression = 0.06f;
    private const float MinimumFlow = 0.0001f;
    private const float SideConductance = 0.32f;
    private float[] _volume = new float[columns * rows];
    private float[] _next = new float[columns * rows];
    private readonly bool[] _movingFootprint = new bool[columns * rows];
    private readonly bool[] _wake = new bool[columns * rows];

    public int Columns { get; } = columns;
    public int Rows { get; } = rows;
    public int[] Obstacles { get; } = new int[columns * rows];
    public bool Solid(int index) => Obstacles[index] != 0;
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

    public void DisplaceMovingObstacle(int[] previous, int[] footprint, Vector2 travel)
    {
        if (Math.Abs(travel.Y) <= Math.Abs(travel.X) || footprint.Length < 5)
        {
            return;
        }

        foreach (var cell in footprint)
        {
            _movingFootprint[cell] = Obstacles[cell] == 1;
        }
        var descending = travel.Y < 0f;
        if (!descending)
        {
            foreach (var cell in previous)
            {
                _wake[cell] = !Solid(cell);
            }
        }
        // Read the waterline before this shove so successive cells cannot stack a jet higher in the same tick.
        Array.Copy(_volume, _next, _volume.Length);
        foreach (var cell in footprint)
        {
            var amount = _volume[cell];
            if (amount < MinimumFlow || !_movingFootprint[cell])
            {
                continue;
            }

            // A descending platform squeezes the water out sideways. Trace through its own footprint so
            // a wide platform expels water at both shoulders without passing through an adjacent wall.
            var left = SideExit(cell, -1);
            var right = SideExit(cell, 1);
            if (!descending && (left >= 0 || right >= 0))
            {
                // Water above an ascending platform can go around its edge into the space it just opened below.
                // Use the adjacent pool as a supply only while that wake is still submerged.
                var trailing = WakeBelow(cell);
                if (trailing >= 0 && WakeTouchesWater(trailing, left, right))
                {
                    var refill = Math.Min(amount * 0.85f, Math.Max(0f, 1f - _volume[trailing]));
                    _volume[trailing] += refill;
                    amount -= refill;
                }
            }
            if (left >= 0 && right >= 0)
            {
                var leftAmount = amount * (right - cell) / (right - left);
                Expel(left, -1, leftAmount, descending);
                Expel(right, 1, amount - leftAmount, descending);
            }
            else if (left >= 0)
            {
                Expel(left, -1, amount, descending);
            }
            else if (right >= 0)
            {
                Expel(right, 1, amount, descending);
            }
            else
            {
                continue;
            }
            _volume[cell] = 0f;
        }
        foreach (var cell in footprint)
        {
            _movingFootprint[cell] = false;
        }
        if (!descending)
        {
            foreach (var cell in previous)
            {
                _wake[cell] = false;
            }
        }
    }

    private int WakeBelow(int cell)
    {
        var trailing = cell - Columns;
        while (trailing >= 0 && _movingFootprint[trailing])
        {
            trailing -= Columns;
        }
        if (trailing >= 0 && _wake[trailing])
        {
            return trailing;
        }
        return -1;
    }

    private bool WakeTouchesWater(int wake, int left, int right)
    {
        var row = wake / Columns * Columns;
        return (left >= 0 && HasWaterPath(wake, row + left % Columns, -1))
            || (right >= 0 && HasWaterPath(wake, row + right % Columns, 1));
    }

    private bool HasWaterPath(int from, int to, int direction)
    {
        if (_next[to] <= 0.3f)
        {
            return false;
        }
        for (var cell = from + direction; cell != to + direction; cell += direction)
        {
            if (Solid(cell))
            {
                return false;
            }
        }
        return true;
    }

    private int SideExit(int cell, int direction)
    {
        var rowStart = cell / Columns * Columns;
        for (var target = cell + direction; target >= rowStart && target < rowStart + Columns; target += direction)
        {
            if (!Solid(target))
            {
                return target;
            }
            if (!_movingFootprint[target])
            {
                break;
            }
        }
        return -1;
    }

    private void Expel(int exit, int direction, float amount, bool descending)
    {
        if (!descending)
        {
            _volume[exit] += amount;
            return;
        }
        // Transmit part of the displacement to the top of the connected water column. This preserves
        // the volume and lets the free surface respond during the impact instead of several ticks later.
        var rise = amount * 0.52f;
        _volume[exit] += amount - rise;
        var rowStart = exit / Columns * Columns;
        for (var step = 0; step < 3; step++)
        {
            var column = exit + step * direction;
            var next = column + direction;
            if (step == 2 || next < rowStart || next >= rowStart + Columns || Solid(next))
            {
                _volume[SurfaceAbove(column)] += rise;
                break;
            }
            var share = rise * 0.55f;
            _volume[SurfaceAbove(column)] += share;
            rise -= share;
        }
    }

    private int SurfaceAbove(int cell)
    {
        while (cell + Columns < _volume.Length && !Solid(cell + Columns) && _next[cell] >= 0.65f)
        {
            cell += Columns;
        }
        return cell;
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
                return available * SideConductance;
            }
            return 0f;
        }
        if (Solid(neighbour))
        {
            return 0f;
        }
        return Math.Min((available - _volume[neighbour]) * SideConductance, 1f);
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
