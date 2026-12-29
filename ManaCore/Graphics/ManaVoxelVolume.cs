using System.Numerics;

namespace ManaCore.Graphics
{
    /// <summary>The surface of one chunk of a <see cref="ManaVoxelVolume"/>: triangles wound counter-clockwise seen from outside.</summary>
    public sealed record ManaVoxelMesh(Vector3[] Positions, Vector3[] Normals, uint[] Indices)
    {
        public bool IsEmpty => Indices.Length == 0;

        public int TriangleCount => Indices.Length / 3;
    }

    /// <summary>
    /// Voxel terrain's solid: a density on a regular grid, positive inside rock and negative in air, kept in sparse
    /// chunks of <see cref="ChunkCells"/> cubed samples so only the space that was shaped costs memory. Shaped by filling
    /// from a function and by add/carve brushes (a cave carved out of a hill, an overhang added to a cliff), and meshed
    /// per chunk by surface nets -- seamless across chunks, with overhangs and tunnels a heightfield cannot hold.
    /// Plain data, no graphics: a game turns <see cref="Mesh"/> into whatever it draws.
    /// </summary>
    public sealed class ManaVoxelVolume
    {
        /// <summary>Samples along each side of a chunk.</summary>
        public const int ChunkCells = 16;

        private readonly Dictionary<(int X, int Y, int Z), float[]> _chunks = new();
        private readonly HashSet<(int X, int Y, int Z)> _dirty = new();

        /// <param name="voxelSize">Metres between samples.</param>
        /// <param name="origin">Where sample (0, 0, 0) sits.</param>
        /// <param name="outside">The density of space no chunk holds: negative is air, positive solid.</param>
        public ManaVoxelVolume(float voxelSize, Vector3 origin = default, float outside = -1.0f)
        {
            if (voxelSize <= 0.0f)
            {
                throw new ArgumentOutOfRangeException(nameof(voxelSize));
            }
            VoxelSize = voxelSize;
            Origin = origin;
            Outside = outside;
        }

        public float VoxelSize { get; }

        public Vector3 Origin { get; }

        public float Outside { get; }

        /// <summary>Every chunk that holds samples.</summary>
        public IReadOnlyCollection<(int X, int Y, int Z)> Chunks => _chunks.Keys;

        /// <summary>Chunks whose surface may have changed since <see cref="ClearDirty"/>: a change touches its neighbours' too.</summary>
        public IReadOnlyCollection<(int X, int Y, int Z)> Dirty => _dirty;

        public void ClearDirty() => _dirty.Clear();

        /// <summary>
        /// Lets every sample go, once the surface is meshed and nothing will be shaped again: 16 KB a chunk. The grid stays,
        /// so <see cref="ChunkAt"/> and <see cref="ChunkBounds"/> still answer.
        /// </summary>
        public void ReleaseSamples()
        {
            _chunks.Clear();
            _chunks.TrimExcess();
            _dirty.Clear();
            _dirty.TrimExcess();
        }

        /// <summary>The chunk holding a world point.</summary>
        public (int X, int Y, int Z) ChunkAt(Vector3 point)
        {
            var g = (point - Origin) / (VoxelSize * ChunkCells);
            return ((int)MathF.Floor(g.X), (int)MathF.Floor(g.Y), (int)MathF.Floor(g.Z));
        }

        /// <summary>A chunk's corners in the world (its last cells reach into the next chunk's first samples).</summary>
        public (Vector3 Min, Vector3 Max) ChunkBounds((int X, int Y, int Z) chunk)
        {
            var size = VoxelSize * ChunkCells;
            var min = Origin + new Vector3(chunk.X, chunk.Y, chunk.Z) * size;
            return (min, min + new Vector3(size));
        }

        /// <summary>The density at a grid sample.</summary>
        public float Sample(int x, int y, int z)
        {
            var key = (FloorDiv(x), FloorDiv(y), FloorDiv(z));
            if (!_chunks.TryGetValue(key, out var samples))
            {
                return Outside;
            }
            return samples[Index(x - key.Item1 * ChunkCells, y - key.Item2 * ChunkCells, z - key.Item3 * ChunkCells)];
        }

        /// <summary>The density at a world point, blended from the eight samples round it.</summary>
        public float Density(Vector3 point)
        {
            var g = (point - Origin) / VoxelSize;
            var x0 = (int)MathF.Floor(g.X);
            var y0 = (int)MathF.Floor(g.Y);
            var z0 = (int)MathF.Floor(g.Z);
            var fx = g.X - x0;
            var fy = g.Y - y0;
            var fz = g.Z - z0;
            float Lerp(float a, float b, float t) => a + (b - a) * t;
            var c00 = Lerp(Sample(x0, y0, z0), Sample(x0 + 1, y0, z0), fx);
            var c10 = Lerp(Sample(x0, y0 + 1, z0), Sample(x0 + 1, y0 + 1, z0), fx);
            var c01 = Lerp(Sample(x0, y0, z0 + 1), Sample(x0 + 1, y0, z0 + 1), fx);
            var c11 = Lerp(Sample(x0, y0 + 1, z0 + 1), Sample(x0 + 1, y0 + 1, z0 + 1), fx);
            return Lerp(Lerp(c00, c10, fy), Lerp(c01, c11, fy), fz);
        }

        /// <summary>Inside rock at this point.</summary>
        public bool IsSolid(Vector3 point) => Density(point) > 0.0f;

        /// <summary>Sets every sample of the chunks the box touches from <paramref name="density"/> (world point to density).</summary>
        public void Fill(Vector3 min, Vector3 max, Func<Vector3, float> density)
        {
            foreach (var chunk in ChunksIn(min, max))
            {
                FillChunk(chunk, density);
            }
        }

        /// <summary>Sets one chunk's samples from <paramref name="density"/>, whether or not it held any.</summary>
        public void FillChunk((int X, int Y, int Z) chunk, Func<Vector3, float> density)
        {
            var samples = GetOrAdd(chunk);
            for (var z = 0; z < ChunkCells; z++)
            {
                for (var y = 0; y < ChunkCells; y++)
                {
                    for (var x = 0; x < ChunkCells; x++)
                    {
                        samples[Index(x, y, z)] = density(SamplePoint(chunk, x, y, z));
                    }
                }
            }
            Touch(chunk);
        }

        /// <summary>Sets many chunks from <paramref name="density"/> at once, across the machine's cores (it must be safe to call from several threads).</summary>
        public void FillChunks(IReadOnlyCollection<(int X, int Y, int Z)> chunks, Func<Vector3, float> density)
        {
            var list = chunks.ToArray();
            var arrays = list.Select(GetOrAdd).ToArray();
            Parallel.For(0, list.Length, i =>
            {
                var samples = arrays[i];
                for (var z = 0; z < ChunkCells; z++)
                {
                    for (var y = 0; y < ChunkCells; y++)
                    {
                        for (var x = 0; x < ChunkCells; x++)
                        {
                            samples[Index(x, y, z)] = density(SamplePoint(list[i], x, y, z));
                        }
                    }
                }
            });
            foreach (var chunk in list)
            {
                Touch(chunk);
            }
        }

        /// <summary>
        /// Fills chunks from a density worked out a column at a time: <paramref name="column"/> is asked once for each (x, z)
        /// and answers with the density at each height there. For shapes whose costly part does not depend on the height.
        /// </summary>
        public void FillColumns(IReadOnlyCollection<(int X, int Y, int Z)> chunks, Func<float, float, Func<float, float>> column)
        {
            var stacks = chunks.GroupBy(chunk => (chunk.X, chunk.Z)).Select(stack => stack.Select(chunk => (Chunk: chunk, Samples: GetOrAdd(chunk))).ToArray()).ToArray();
            Parallel.For(0, stacks.Length, i =>
            {
                var stack = stacks[i];
                for (var z = 0; z < ChunkCells; z++)
                {
                    for (var x = 0; x < ChunkCells; x++)
                    {
                        var at = SamplePoint(stack[0].Chunk, x, 0, z);
                        var density = column(at.X, at.Z);
                        foreach (var (chunk, samples) in stack)
                        {
                            for (var y = 0; y < ChunkCells; y++)
                            {
                                samples[Index(x, y, z)] = density(SamplePoint(chunk, x, y, z).Y);
                            }
                        }
                    }
                }
            });
            foreach (var chunk in chunks)
            {
                Touch(chunk);
            }
        }

        /// <summary>Adds rock where <paramref name="shape"/> is positive (a signed distance, positive inside).</summary>
        public void Add(Vector3 min, Vector3 max, Func<Vector3, float> shape) => Apply(min, max, (d, s) => MathF.Max(d, s), shape);

        /// <summary>Carves air where <paramref name="shape"/> is positive (a signed distance, positive inside).</summary>
        public void Carve(Vector3 min, Vector3 max, Func<Vector3, float> shape) => Apply(min, max, (d, s) => MathF.Min(d, -s), shape);

        /// <summary>Adds a ball of rock.</summary>
        public void AddSphere(Vector3 center, float radius) => Add(center - new Vector3(radius), center + new Vector3(radius), Sphere(center, radius));

        /// <summary>Carves out a ball.</summary>
        public void CarveSphere(Vector3 center, float radius) => Carve(center - new Vector3(radius), center + new Vector3(radius), Sphere(center, radius));

        /// <summary>Carves a round tunnel from <paramref name="a"/> to <paramref name="b"/>.</summary>
        public void CarveCapsule(Vector3 a, Vector3 b, float radius)
        {
            var r = new Vector3(radius);
            Carve(Vector3.Min(a, b) - r, Vector3.Max(a, b) + r, Capsule(a, b, radius));
        }

        /// <summary>A ball's signed distance, positive inside.</summary>
        public static Func<Vector3, float> Sphere(Vector3 center, float radius) => p => radius - Vector3.Distance(p, center);

        /// <summary>A capsule's signed distance, positive inside.</summary>
        public static Func<Vector3, float> Capsule(Vector3 a, Vector3 b, float radius)
        {
            var ab = b - a;
            var lengthSq = MathF.Max(ab.LengthSquared(), 1e-12f);
            return p =>
            {
                var t = Math.Clamp(Vector3.Dot(p - a, ab) / lengthSq, 0.0f, 1.0f);
                return radius - Vector3.Distance(p, a + ab * t);
            };
        }

        /// <summary>
        /// The chunk's surface by surface nets: a vertex in every cell the surface crosses, at the mean of its edge
        /// crossings, and a quad across every sample edge that changes sign. A chunk owns the edges that start at its own
        /// samples, so neighbouring chunks meet without a seam. Normals follow the density's slope.
        /// </summary>
        public ManaVoxelMesh Mesh((int X, int Y, int Z) chunk)
        {
            var bx = chunk.X * ChunkCells;
            var by = chunk.Y * ChunkCells;
            var bz = chunk.Z * ChunkCells;
            // Samples from one before the chunk to two past it: cells -1..N, each with its far corner.
            const int span = ChunkCells + 3;
            var field = new float[span * span * span];
            int F(int x, int y, int z) => (x + 1) + span * ((y + 1) + span * (z + 1));
            var anySolid = false;
            var anyAir = false;
            for (var z = -1; z <= ChunkCells + 1; z++)
            {
                for (var y = -1; y <= ChunkCells + 1; y++)
                {
                    for (var x = -1; x <= ChunkCells + 1; x++)
                    {
                        var d = Sample(bx + x, by + y, bz + z);
                        field[F(x, y, z)] = d;
                        if (d > 0.0f)
                        {
                            anySolid = true;
                        }
                        else
                        {
                            anyAir = true;
                        }
                    }
                }
            }
            if (!anySolid || !anyAir)
            {
                return new ManaVoxelMesh([], [], []);
            }

            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var indices = new List<uint>();
            const int cells = ChunkCells + 2;
            var vertexOf = new int[cells * cells * cells];
            Array.Fill(vertexOf, -2);
            int Cell(int x, int y, int z) => (x + 1) + cells * ((y + 1) + cells * (z + 1));

            int Vertex(int cx, int cy, int cz)
            {
                var slot = Cell(cx, cy, cz);
                if (vertexOf[slot] != -2)
                {
                    return vertexOf[slot];
                }
                var sum = Vector3.Zero;
                var count = 0;
                for (var e = 0; e < 12; e++)
                {
                    var (a, b) = CubeEdges[e];
                    var pa = Corner(a);
                    var pb = Corner(b);
                    var da = field[F(cx + pa.X, cy + pa.Y, cz + pa.Z)];
                    var db = field[F(cx + pb.X, cy + pb.Y, cz + pb.Z)];
                    if ((da > 0.0f) == (db > 0.0f))
                    {
                        continue;
                    }
                    var t = da / (da - db);
                    sum += new Vector3(pa.X, pa.Y, pa.Z) + (new Vector3(pb.X, pb.Y, pb.Z) - new Vector3(pa.X, pa.Y, pa.Z)) * t;
                    count++;
                }
                if (count == 0)
                {
                    vertexOf[slot] = -1;
                    return -1;
                }
                var local = new Vector3(cx, cy, cz) + sum / count;
                // Density rises into rock, so outward is down its slope.
                var gradient = new Vector3(
                    Diff(cx, cy, cz, 1, 0, 0), Diff(cx, cy, cz, 0, 1, 0), Diff(cx, cy, cz, 0, 0, 1));
                var normal = -gradient;
                if (normal.LengthSquared() < 1e-12f)
                {
                    normal = Vector3.UnitY;
                }
                positions.Add(Origin + (new Vector3(bx, by, bz) + local) * VoxelSize);
                normals.Add(Vector3.Normalize(normal));
                vertexOf[slot] = positions.Count - 1;
                return positions.Count - 1;
            }

            // The density's change across the cell along one axis, from its four edges that way.
            float Diff(int cx, int cy, int cz, int ax, int ay, int az)
            {
                var total = 0.0f;
                for (var i = 0; i < 2; i++)
                {
                    for (var j = 0; j < 2; j++)
                    {
                        var (ox, oy, oz) = (ax, ay, az) switch
                        {
                            (1, 0, 0) => (0, i, j),
                            (0, 1, 0) => (i, 0, j),
                            _ => (i, j, 0)
                        };
                        total += field[F(cx + ox + ax, cy + oy + ay, cz + oz + az)] - field[F(cx + ox, cy + oy, cz + oz)];
                    }
                }
                return total;
            }

            for (var z = 0; z < ChunkCells; z++)
            {
                for (var y = 0; y < ChunkCells; y++)
                {
                    for (var x = 0; x < ChunkCells; x++)
                    {
                        var d0 = field[F(x, y, z)];
                        for (var axis = 0; axis < 3; axis++)
                        {
                            var (nx, ny, nz) = axis switch { 0 => (x + 1, y, z), 1 => (x, y + 1, z), _ => (x, y, z + 1) };
                            var d1 = field[F(nx, ny, nz)];
                            if ((d0 > 0.0f) == (d1 > 0.0f))
                            {
                                continue;
                            }
                            // The four cells round this edge, counter-clockwise about +axis.
                            var (b, c) = axis switch { 0 => (1, 2), 1 => (2, 0), _ => (0, 1) };
                            var c00 = Step(x, y, z, b, c);
                            var c10 = Step(x, y, z, -1, c);
                            var c01 = Step(x, y, z, b, -1);
                            var q0 = Vertex(c00.X, c00.Y, c00.Z);
                            var q1 = Vertex(c10.X, c10.Y, c10.Z);
                            var q2 = Vertex(x, y, z);
                            var q3 = Vertex(c01.X, c01.Y, c01.Z);
                            if (q0 < 0 || q1 < 0 || q2 < 0 || q3 < 0)
                            {
                                continue;
                            }
                            // Rock at the near end: the surface faces on along +axis.
                            if (d0 > 0.0f)
                            {
                                indices.AddRange([(uint)q0, (uint)q1, (uint)q2, (uint)q0, (uint)q2, (uint)q3]);
                            }
                            else
                            {
                                indices.AddRange([(uint)q0, (uint)q2, (uint)q1, (uint)q0, (uint)q3, (uint)q2]);
                            }
                        }
                    }
                }
            }
            return new ManaVoxelMesh(positions.ToArray(), normals.ToArray(), indices.ToArray());
        }

        /// <summary>A cell one back along the axes named (-1 for none).</summary>
        private static (int X, int Y, int Z) Step(int x, int y, int z, int first, int second)
        {
            var p = new[] { x, y, z };
            if (first >= 0)
            {
                p[first]--;
            }
            if (second >= 0)
            {
                p[second]--;
            }
            return (p[0], p[1], p[2]);
        }

        private static readonly (int A, int B)[] CubeEdges =
        [
            (0, 1), (2, 3), (4, 5), (6, 7), (0, 2), (1, 3), (4, 6), (5, 7), (0, 4), (1, 5), (2, 6), (3, 7)
        ];

        // Corner bits are x, y, z.
        private static (int X, int Y, int Z) Corner(int bits) => (bits & 1, (bits >> 1) & 1, (bits >> 2) & 1);

        private void Apply(Vector3 min, Vector3 max, Func<float, float, float> combine, Func<Vector3, float> shape)
        {
            var reach = new Vector3(VoxelSize);
            foreach (var chunk in ChunksIn(min - reach, max + reach))
            {
                var samples = GetOrAdd(chunk);
                var changed = false;
                for (var z = 0; z < ChunkCells; z++)
                {
                    for (var y = 0; y < ChunkCells; y++)
                    {
                        for (var x = 0; x < ChunkCells; x++)
                        {
                            var p = SamplePoint(chunk, x, y, z);
                            if (p.X < min.X - VoxelSize || p.Y < min.Y - VoxelSize || p.Z < min.Z - VoxelSize
                                || p.X > max.X + VoxelSize || p.Y > max.Y + VoxelSize || p.Z > max.Z + VoxelSize)
                            {
                                continue;
                            }
                            var i = Index(x, y, z);
                            var next = combine(samples[i], shape(p));
                            if (next != samples[i])
                            {
                                samples[i] = next;
                                changed = true;
                            }
                        }
                    }
                }
                if (changed)
                {
                    Touch(chunk);
                }
            }
        }

        private IEnumerable<(int X, int Y, int Z)> ChunksIn(Vector3 min, Vector3 max)
        {
            var a = ChunkAt(min);
            var b = ChunkAt(max);
            for (var z = a.Z; z <= b.Z; z++)
            {
                for (var y = a.Y; y <= b.Y; y++)
                {
                    for (var x = a.X; x <= b.X; x++)
                    {
                        yield return (x, y, z);
                    }
                }
            }
        }

        private float[] GetOrAdd((int X, int Y, int Z) chunk)
        {
            if (!_chunks.TryGetValue(chunk, out var samples))
            {
                samples = new float[ChunkCells * ChunkCells * ChunkCells];
                Array.Fill(samples, Outside);
                _chunks[chunk] = samples;
            }
            return samples;
        }

        // A sample's change moves the surface in the cells on both sides of it, and those reach into the chunks round it.
        private void Touch((int X, int Y, int Z) chunk)
        {
            for (var dz = -1; dz <= 1; dz++)
            {
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        _dirty.Add((chunk.X + dx, chunk.Y + dy, chunk.Z + dz));
                    }
                }
            }
        }

        private Vector3 SamplePoint((int X, int Y, int Z) chunk, int x, int y, int z) =>
            Origin + new Vector3(chunk.X * ChunkCells + x, chunk.Y * ChunkCells + y, chunk.Z * ChunkCells + z) * VoxelSize;

        private static int Index(int x, int y, int z) => x + ChunkCells * (y + ChunkCells * z);

        private static int FloorDiv(int value)
        {
            if (value >= 0)
            {
                return value / ChunkCells;
            }
            return (value - ChunkCells + 1) / ChunkCells;
        }
    }
}
