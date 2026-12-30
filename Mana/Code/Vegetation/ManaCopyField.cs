using Mana.Code.Nodes;
using ManaCore.Graphics;

namespace Mana.Code.Vegetation
{
    /// <summary>
    /// Copies of a few templates strewn over the ground in cells, drawn as instances: one render record for each part of a
    /// template, holding a cluster for every patch of ground that shows. A cell can be shown, faded, drawn with the
    /// templates' coarse builds, or hidden, each frame at the cost of a list. Copies are no nodes.
    /// </summary>
    public sealed class ManaCopyField(string name, float clusterMetres = ManaCopyField.ClusterMetres)
    {
        // ---- Tuning ----
        /// <summary>Side of the patch of ground whose copies are kept or left out together, metres.</summary>
        public const float ClusterMetres = 40.0f;

        private sealed class Template
        {
            public required ManaSceneNode[] Nodes;
            public required float Sway;
            public required float ClearsViewAbove;
            /// <summary>Its coarse build is drawn in cells at least this far off, whatever they were shown as.</summary>
            public required float FarFrom;
            /// <summary>How far each build reaches round its foot, metres.</summary>
            public float[] Reach = [0.0f, 0.0f];
            public ManaRenderMeshInstance[]?[] Read = [null, null];
            public ManaRenderMeshInstance[][] Parts = [[], []];
        }

        private sealed class Cell
        {
            public readonly Dictionary<(int Template, int X, int Z), List<Matrix4x4>> Places = [];
            /// <summary>Clusters by template, near or far build, and part; made when first drawn.</summary>
            public readonly Dictionary<(int Template, int Build), List<(int Part, ManaMeshCluster Cluster)>> Clusters = [];
        }

        private static int _made;
        // Two fields can share a name; their records must not.
        private readonly int _id = Interlocked.Increment(ref _made);
        private readonly List<Template> _templates = [];
        private readonly Dictionary<(int X, int Z), Cell> _cells = [];
        private readonly Dictionary<(int X, int Z), (float Fade, bool Far, float Distance)> _shown = [];
        private readonly Dictionary<(int Template, int Build, int Part), List<(ManaMeshCluster, float)>> _gathered = [];
        private readonly List<ManaRenderMeshInstance> _scratch = [];

        public int Templates => _templates.Count;

        /// <summary>Copies placed, shown or not.</summary>
        public int Count { get; private set; }

        /// <summary>Adds something to copy, standing at the origin in no scene. <paramref name="far"/> is its coarse build, if it has one;
        /// <paramref name="sway"/> how much its opaque parts bend in the wind, more the higher up it. With <paramref name="clearsViewAbove"/>
        /// over 0, a copy between the camera and what it follows is dithered from that many metres up. <paramref name="farFrom"/> is
        /// how far off, metres, the coarse build takes over when that is sooner than the cell is shown as far.</summary>
        public int AddTemplate(ManaSceneNode near, ManaSceneNode? far = null, float sway = 0.0f, float clearsViewAbove = 0.0f, float farFrom = float.MaxValue)
        {
            near.UpdateTransform();
            far?.UpdateTransform();
            ManaSceneNode[] nodes = [near];
            if (far != null)
            {
                nodes = [near, far];
            }
            _templates.Add(new Template { Nodes = nodes, Sway = sway, ClearsViewAbove = clearsViewAbove, FarFrom = farFrom });
            return _templates.Count - 1;
        }

        public void Add((int X, int Z) cell, int template, Matrix4x4 place)
        {
            if (!_cells.TryGetValue(cell, out var into))
            {
                into = new Cell();
                _cells[cell] = into;
            }
            var key = (template, (int)MathF.Floor(place.M41 / clusterMetres), (int)MathF.Floor(place.M43 / clusterMetres));
            if (!into.Places.TryGetValue(key, out var places))
            {
                places = [];
                into.Places[key] = places;
            }
            places.Add(place);
            into.Clusters.Remove((template, 0));
            into.Clusters.Remove((template, 1));
            Count++;
        }

        /// <summary>Takes one copy away, given just as it was added; false when it is not there.</summary>
        public bool Remove((int X, int Z) cell, int template, Matrix4x4 place)
        {
            var key = (template, (int)MathF.Floor(place.M41 / clusterMetres), (int)MathF.Floor(place.M43 / clusterMetres));
            if (!_cells.TryGetValue(cell, out var from) || !from.Places.TryGetValue(key, out var places) || !places.Remove(place))
            {
                return false;
            }
            if (places.Count == 0)
            {
                from.Places.Remove(key);
            }
            // The cell's other templates keep the clusters they have: this is done in the middle of play.
            from.Clusters.Remove((template, 0));
            from.Clusters.Remove((template, 1));
            Count--;
            return true;
        }

        /// <summary>Takes every copy away; the templates stay.</summary>
        public void Clear()
        {
            _cells.Clear();
            _shown.Clear();
            Count = 0;
        }

        /// <summary>Shows a cell: <paramref name="fade"/> of it (1 all, between dithered, 0 none), with the coarse builds when <paramref name="far"/>,
        /// or for the templates that ask for theirs by <paramref name="distance"/>.</summary>
        public void Show((int X, int Z) cell, float fade, bool far = false, float distance = 0.0f)
        {
            if (fade > 0.0f && _cells.ContainsKey(cell))
            {
                _shown[cell] = (fade, far, distance);
            }
            else
            {
                _shown.Remove(cell);
            }
        }

        public bool IsFar((int X, int Z) cell) => _shown.TryGetValue(cell, out var shown) && shown.Far;

        public void Collect(List<ManaRenderMeshInstance> output, bool includeInEnvironmentCapture, byte postEffects)
        {
            if (ReadTemplates())
            {
                foreach (var cell in _cells.Values)
                {
                    cell.Clusters.Clear();
                }
            }
            foreach (var list in _gathered.Values)
            {
                list.Clear();
            }
            foreach (var (at, (fade, far, distance)) in _shown)
            {
                var cell = _cells[at];
                foreach (var (template, _, _) in cell.Places.Keys)
                {
                    var build = 0;
                    if (IsCoarse(_templates[template], far, distance))
                    {
                        build = 1;
                    }
                    if (cell.Clusters.ContainsKey((template, build)))
                    {
                        continue;
                    }
                    cell.Clusters[(template, build)] = MakeClusters(cell, template, build);
                }
                foreach (var ((template, build), clusters) in cell.Clusters)
                {
                    // Both builds are kept once made; only the one asked for is drawn.
                    if ((build == 1) != IsCoarse(_templates[template], far, distance))
                    {
                        continue;
                    }
                    foreach (var (part, cluster) in clusters)
                    {
                        if (!_gathered.TryGetValue((template, build, part), out var list))
                        {
                            list = [];
                            _gathered[(template, build, part)] = list;
                        }
                        list.Add((cluster, fade));
                    }
                }
            }

            foreach (var ((template, build, index), clusters) in _gathered)
            {
                if (clusters.Count == 0)
                {
                    continue;
                }
                var part = _templates[template].Parts[build][index];
                var key = $"{name} {_id}: {template}.{build}.{index}";
                var record = part with
                {
                    Name = $"{name}: {_templates[template].Nodes[build].Name}",
                    InstanceKey = key,
                    PrecisePosition = null,
                    IncludeInEnvironmentCapture = includeInEnvironmentCapture,
                    PostEffects = (byte)(part.PostEffects | postEffects),
                    OutlineEnabled = false,
                    SelectionWireframe = false,
                    ClearsViewAbove = _templates[template].ClearsViewAbove
                };
                if (CanBeCopies(part))
                {
                    // A list of its own: the record outlives this frame's gathering.
                    output.Add(record with { WorldTransform = Matrix4x4.Identity, Copies = new ManaMeshCopies(clusters.ToArray()) });
                    continue;
                }
                var number = 0;
                foreach (var (cluster, fade) in clusters)
                {
                    foreach (var place in cluster.Places)
                    {
                        output.Add(record with { InstanceKey = $"{key}#{number++}", WorldTransform = place, Fade = fade });
                    }
                }
            }
        }

        private static bool IsCoarse(Template template, bool far, float distance) =>
            template.Nodes.Length > 1 && (far || distance >= template.FarFrom);

        // Glass is sorted from the back mesh by mesh, and a shader of its own has no instanced build.
        private static bool CanBeCopies(ManaRenderMeshInstance part) =>
            !part.IsTransparent && !part.AlwaysOnTop && part.CustomShaderUniforms is not { Count: > 0 }
            && part.ShaderName is null or "ManaPbrShader";

        private List<(int, ManaMeshCluster)> MakeClusters(Cell cell, int template, int build)
        {
            var made = new List<(int, ManaMeshCluster)>();
            var parts = _templates[template].Parts[build];
            foreach (var ((of, _, _), places) in cell.Places)
            {
                if (of != template)
                {
                    continue;
                }
                Vector4[]? stands = null;
                if (_templates[template].ClearsViewAbove > 0.0f)
                {
                    var reach = _templates[template].Reach[build];
                    stands = [.. places.Select(place => new Vector4(place.Translation, reach * new Vector3(place.M11, place.M12, place.M13).Length()))];
                }
                for (var i = 0; i < parts.Length; i++)
                {
                    var local = parts[i].WorldTransform;
                    made.Add((i, new ManaMeshCluster(parts[i].MeshData, [.. places.Select(place => local * place)], stands)));
                }
            }
            return made;
        }

        // The templates' own records, read again each frame (a handful) so a model or picture that arrives late is picked up.
        private bool ReadTemplates()
        {
            var changed = false;
            foreach (var template in _templates)
            {
                for (var build = 0; build < template.Nodes.Length; build++)
                {
                    _scratch.Clear();
                    template.Nodes[build].CollectRenderMeshInstances(_scratch);
                    if (template.Read[build] is { } before && Same(before, _scratch))
                    {
                        continue;
                    }
                    template.Read[build] = _scratch.ToArray();
                    template.Reach[build] = ReachOf(template.Read[build]!);
                    template.Parts[build] = Swaying(ManaTemplateParts.Joined(template.Read[build]!), template.Sway);
                    changed = true;
                }
            }
            return changed;
        }

        private static float ReachOf(ManaRenderMeshInstance[] parts)
        {
            var reach = 0.0f;
            foreach (var part in parts)
            {
                var (low, high) = part.MeshData.WorldBounds(part.WorldTransform);
                reach = MathF.Max(reach, MathF.Max(MathF.Max(-low.X, high.X), MathF.Max(-low.Z, high.Z)));
            }
            return reach;
        }

        // Each vertex's height up the whole template goes in its colour's alpha, which is how much it bends. Only an opaque part can spare it.
        private static ManaRenderMeshInstance[] Swaying(ManaRenderMeshInstance[] parts, float sway)
        {
            if (sway <= 0.0f)
            {
                return parts;
            }
            var top = parts.Select(part => part.MeshData.WorldBounds(part.WorldTransform).Max.Y).DefaultIfEmpty().Max();
            if (top <= 0.0f)
            {
                return parts;
            }
            return [.. parts.Select(part =>
            {
                if (part.OpacityMode != ManaOpacityMode.Opaque)
                {
                    return part;
                }
                var data = part.MeshData;
                var colors = new Vector4[data.Positions.Length];
                for (var i = 0; i < colors.Length; i++)
                {
                    var color = Vector4.One;
                    if (i < data.Colors.Length)
                    {
                        color = data.Colors[i];
                    }
                    color.W = Math.Clamp(Vector3.Transform(data.Positions[i], part.WorldTransform).Y / top, 0.0f, 1.0f);
                    colors[i] = color;
                }
                return part with { MeshData = data.WithColors(colors), MeshKey = $"{part.MeshKey}|sway", Sway = sway };
            })];
        }

        private static bool Same(ManaRenderMeshInstance[] before, List<ManaRenderMeshInstance> now)
        {
            if (before.Length != now.Count)
            {
                return false;
            }
            for (var i = 0; i < before.Length; i++)
            {
                if (!ReferenceEquals(before[i].MeshData, now[i].MeshData) || before[i].MeshVersion != now[i].MeshVersion
                    || before[i].Albedo != now[i].Albedo || before[i].WorldTransform != now[i].WorldTransform)
                {
                    return false;
                }
            }
            return true;
        }
    }
}
