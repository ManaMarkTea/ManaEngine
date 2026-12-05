using Mana;
using Mana.Code;
using Mana.Code.ManaShaders;
using Mana.Code.Materials;
using Mana.Code.Shapes;
using ManaCore.Graphics;

namespace ManaGeoTools.Code.Planet
{
    /// <summary>
    /// A cell's roads of one class as ribbons drawn by planet_road.wgsl: two corners at each point of the centre line, the
    /// shader widening them along the way across the road (vertex colour) to the road's own width or its minimum on
    /// screen, whichever is wider. uv0 is the side (-1, +1) and the metres along the road, for the lane dashes; colour.w
    /// is the junction a stretch is part of (<see cref="PlanetRoadJunctions.Pack"/>), so the paint stops there. Reads the
    /// point arrays it is given every rebuild, so laying them on the ground again is a rebuild.
    /// </summary>
    internal sealed class PlanetRoadMesh : ManaProceduralMesh
    {
        // Paint past a junction's reach that still belongs to it: room for the stop line.
        private const float Margin = 1.5f;

        private readonly Vector3[][] _lines;
        private readonly float _metresPerUnit;
        private readonly IReadOnlyList<PlanetRoadJunctions.Mark>? _junctions;
        private readonly IReadOnlyList<PlanetRoadJunctions.Corner>? _corners;
        private readonly Vector3 _east;
        private readonly Vector3 _north;

        public override ManaPosition? RenderOrigin { get; }

        public PlanetRoadMesh(ManaContext context, Vector3[][] lines, float metresPerUnit, ManaPosition? origin,
            PlanetRoadJunctions? junctions = null, int lineClass = 0) : base(context)
        {
            _lines = lines;
            _metresPerUnit = metresPerUnit;
            if (junctions != null)
            {
                _junctions = junctions.For(lineClass);
                _corners = junctions.CornersFor(lineClass);
                _east = junctions.East;
                _north = junctions.North;
            }
            RenderOrigin = origin;
            GenerateData();
        }

        public override ManaMaterial GenerateMaterial()
        {
            var material = new ManaMaterial(Context)
            {
                Name = "Planet Road Material",
                Shader = new ManaPlanetRoadShader(Context)
            };
            material.EnsureShaderMetadataDefaults();
            return material;
        }

        private readonly record struct Zone(float Start, float End, int Flags)
        {
            public float Centre => 0.5f * (Start + End);
            public float Reach => 0.5f * (End - Start) - Margin;
        }

        protected override void GenerateData()
        {
            base.GenerateData();
            var marksByLine = new Dictionary<int, List<PlanetRoadJunctions.Mark>>();
            foreach (var mark in _junctions ?? [])
            {
                if (!marksByLine.TryGetValue(mark.Line, out var list))
                {
                    list = [];
                    marksByLine[mark.Line] = list;
                }
                list.Add(mark);
            }

            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var sides = new List<Vector4>();
            var uvs = new List<Vector2>();
            var indexes = new List<uint>();
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            var origin = RenderOrigin.GetValueOrDefault().ToVector3();
            for (var l = 0; l < _lines.Length; l++)
            {
                var line = _lines[l];
                if (line.Length < 2)
                {
                    continue;
                }
                var along = new float[line.Length];
                for (var i = 1; i < line.Length; i++)
                {
                    along[i] = along[i - 1] + Vector3.Distance(line[i], line[i - 1]) * _metresPerUnit;
                }
                List<Zone> zones = [];
                if (marksByLine.TryGetValue(l, out var marks))
                {
                    zones = Zones(marks, line, along);
                }
                var points = Refine(line, along, zones);

                var pieceStart = 0;
                for (var i = 1; i < points.Count; i++)
                {
                    if (!points[i].Boundary && i < points.Count - 1)
                    {
                        continue;
                    }
                    var middle = 0.5f * (points[pieceStart].Along + points[i].Along);
                    var zone = zones.FindIndex(z => middle >= z.Start && middle <= z.End);
                    var start = (uint)positions.Count;
                    for (var p = pieceStart; p <= i; p++)
                    {
                        var point = points[p].Position;
                        var before = points[Math.Max(0, p - 1)].Position;
                        var after = points[Math.Min(points.Count - 1, p + 1)].Position;
                        var up = Vector3.Normalize(point + origin);
                        var tangent = UnitDirection(point - before) + UnitDirection(after - point);
                        if (tangent.LengthSquared() < 1e-6f)
                        {
                            tangent = after - before;
                        }
                        var side = Vector3.Cross(tangent, up);
                        if (side.LengthSquared() > 1e-12f)
                        {
                            side = Vector3.Normalize(side);
                        }
                        var junction = 0.0f;
                        if (zone >= 0)
                        {
                            var z = zones[zone];
                            junction = PlanetRoadJunctions.Pack(z.Reach, z.Flags, points[p].Along - z.Centre);
                        }
                        for (var s = 0; s < 2; s++)
                        {
                            positions.Add(point);
                            normals.Add(up);
                            sides.Add(new Vector4(side, junction));
                            uvs.Add(new Vector2(s * 2.0f - 1.0f, points[p].Along));
                        }
                        min = Vector3.Min(min, point);
                        max = Vector3.Max(max, point);
                    }
                    for (var p = 0; p < i - pieceStart; p++)
                    {
                        var a = start + (uint)(p * 2);
                        indexes.AddRange([a, a + 1, a + 2, a + 1, a + 3, a + 2]);
                    }
                    pieceStart = i;
                }
            }

            foreach (var corner in _corners ?? [])
            {
                AddCorner(corner, positions, normals, sides, uvs, indexes, ref min, ref max);
            }

            MinSize = Vector3.Zero;
            MaxSize = Vector3.Zero;
            if (positions.Count > 0)
            {
                MinSize = min;
                MaxSize = max;
            }
            SetCpuData(new ManaMeshCpuData
            {
                Indexes = indexes.ToArray(),
                Positions = positions.ToArray(),
                Normals = normals.ToArray(),
                Colors = sides.ToArray(),
                TextureCoordinates0 = uvs.ToArray(),
                TextureCoordinates1 = new Vector2[positions.Count],
                Unshared = true
            });
        }

        // A rounded corner, flat at the junction's place on its line as laid now: the curb band (uv0.y metres from the
        // curb, for its edge line), then a fan out to where the road edges meet. uv0.x 0 keeps the shader from widening it.
        private void AddCorner(PlanetRoadJunctions.Corner corner, List<Vector3> positions, List<Vector3> normals, List<Vector4> sides,
            List<Vector2> uvs, List<uint> indexes, ref Vector3 min, ref Vector3 max)
        {
            if (corner.Line >= _lines.Length || corner.Segment + 1 >= _lines[corner.Line].Length)
            {
                return;
            }
            var line = _lines[corner.Line];
            var at = Vector3.Lerp(line[corner.Segment], line[corner.Segment + 1], corner.T);
            var up = Vector3.Normalize(at + RenderOrigin.GetValueOrDefault().ToVector3());
            // A few centimetres over the ribbons it overlaps near the curb's ends, so its edge line meets theirs.
            at += up * (0.05f / _metresPerUnit);
            var look = new Vector4(Vector3.Zero, PlanetRoadJunctions.Pack(1.0f, PlanetRoadJunctions.ClearAll | PlanetRoadJunctions.Fillet, 0.0f));
            var newMin = min;
            var newMax = max;
            uint Vertex(Vector2 offset, float fromCurb)
            {
                var position = at + _east * offset.X + _north * offset.Y;
                positions.Add(position);
                normals.Add(up);
                sides.Add(look);
                uvs.Add(new Vector2(0.0f, fromCurb));
                newMin = Vector3.Min(newMin, position);
                newMax = Vector3.Max(newMax, position);
                return (uint)(positions.Count - 1);
            }

            var arc = corner.Arc.Select(p => Vertex(p, 0.0f)).ToArray();
            var inner = corner.Inner.Select(p => Vertex(p, PlanetRoadJunctions.CurbBand)).ToArray();
            var tip = Vertex(corner.Point, PlanetRoadJunctions.CurbBand);
            for (var k = 0; k + 1 < arc.Length; k++)
            {
                indexes.AddRange([arc[k], arc[k + 1], inner[k + 1], arc[k], inner[k + 1], inner[k]]);
                indexes.AddRange([tip, inner[k], inner[k + 1]]);
            }
            min = newMin;
            max = newMax;
        }

        // A line's junction stretches in metres along it, overlapping ones run together.
        private static List<Zone> Zones(List<PlanetRoadJunctions.Mark> marks, Vector3[] line, float[] along)
        {
            var zones = new List<Zone>();
            foreach (var mark in marks)
            {
                if (mark.Segment < 0 || mark.Segment + 1 >= line.Length)
                {
                    continue;
                }
                var at = along[mark.Segment] + (along[mark.Segment + 1] - along[mark.Segment]) * mark.T;
                zones.Add(new Zone(at - mark.Reach - Margin, at + mark.Reach + Margin, mark.Flags));
            }
            zones.Sort((a, b) => a.Start.CompareTo(b.Start));
            var merged = new List<Zone>();
            foreach (var zone in zones)
            {
                if (merged.Count > 0 && zone.Start <= merged[^1].End)
                {
                    var last = merged[^1];
                    var flags = last.Flags | zone.Flags;
                    // Gaps on both edges, or a gap meeting a crossing: clear it all.
                    if ((flags & (PlanetRoadJunctions.GapPlus | PlanetRoadJunctions.GapMinus)) == (PlanetRoadJunctions.GapPlus | PlanetRoadJunctions.GapMinus))
                    {
                        flags |= PlanetRoadJunctions.ClearAll;
                    }
                    var end = MathF.Max(last.End, zone.End);
                    // A packed reach is capped; a run of junctions longer than that stays one zone at most that long.
                    end = MathF.Min(end, last.Start + 2.0f * (PlanetRoadJunctions.MaxReach + Margin));
                    merged[^1] = new Zone(last.Start, end, flags);
                }
                else
                {
                    merged.Add(zone);
                }
            }
            return merged;
        }

        private readonly record struct RoadPoint(Vector3 Position, float Along, bool Boundary);

        // The line's points with one added at each zone edge, marked as where a piece ends.
        private static List<RoadPoint> Refine(Vector3[] line, float[] along, List<Zone> zones)
        {
            var cuts = new List<float>();
            foreach (var zone in zones)
            {
                cuts.Add(zone.Start);
                cuts.Add(zone.End);
            }
            var total = along[^1];
            var points = new List<RoadPoint>(line.Length + cuts.Count);
            var next = 0;
            for (var i = 0; i < line.Length; i++)
            {
                if (i > 0)
                {
                    while (next < cuts.Count && cuts[next] < along[i] - 1e-3f)
                    {
                        var cut = cuts[next++];
                        if (cut > along[i - 1] + 1e-3f && cut < total)
                        {
                            var share = (cut - along[i - 1]) / MathF.Max(along[i] - along[i - 1], 1e-6f);
                            points.Add(new RoadPoint(Vector3.Lerp(line[i - 1], line[i], share), cut, true));
                        }
                    }
                }
                var boundary = false;
                while (next < cuts.Count && MathF.Abs(cuts[next] - along[i]) <= 1e-3f)
                {
                    boundary = true;
                    next++;
                }
                points.Add(new RoadPoint(line[i], along[i], boundary));
            }
            return points;
        }

        private static Vector3 UnitDirection(Vector3 delta)
        {
            if (delta.LengthSquared() > 1e-12f)
            {
                return Vector3.Normalize(delta);
            }
            return Vector3.Zero;
        }
    }
}
