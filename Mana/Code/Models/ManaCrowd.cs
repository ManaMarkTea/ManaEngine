using Mana.Code.Components;
using Mana.Code.Nodes;
using ManaCore.Graphics;

namespace Mana.Code.Models
{
    /// <summary>
    /// Hundreds of copies of a few models, each posed anew every frame, drawn as instances: a field of cars, a stadium, a
    /// shoal. A model is baked once into as few meshes as its surfaces allow, with its colours in the vertices, plus one set
    /// for each part that moves by itself (a wheel); alike parts of different models share a draw. Copies are no nodes. For
    /// copies that stand still use <see cref="Vegetation.ManaCopyField"/>, which keeps what it works out.
    /// </summary>
    public sealed class ManaCrowd(ManaSceneNode owner, string name) : ManaComponent(owner), IManaRenderInstanceSource
    {
        // ---- Tuning ----
        /// <summary>Side of the patch of ground whose copies are drawn or left out together, metres.</summary>
        private const float PatchMetres = 40.0f;
        /// <summary>Surfaces this near in roughness and metalness are drawn as one.</summary>
        private const float SurfaceStep = 0.25f;
        /// <summary>A copy fainter than this is left out.</summary>
        private const float Unseen = 0.02f;

        private sealed record Surface(float Metallic, float Roughness, bool FlatShaded, bool Unlit, Vector4 Emission, float EmissionStrength,
            string? Albedo, byte[]? AlbedoBytes, string? Normal, string? Glow, Vector4 UvTransform, bool Nearest);

        private readonly List<ManaRenderMeshInstance> _meshes = [];
        private readonly Dictionary<ulong, List<int>> _alike = [];
        /// <summary>For each model, for its body and then each moving part, the meshes it is drawn with.</summary>
        private readonly List<int[][]> _models = [];
        private readonly Dictionary<(int Mesh, int X, int Z, float Fade), List<Matrix4x4>> _placed = [];
        private readonly object _sync = new();

        public int Models => _models.Count;

        /// <summary>The different meshes everything is drawn with: what a crowd costs, however many are in it.</summary>
        public int Meshes => _meshes.Count;

        /// <summary>Copies placed since <see cref="Clear"/>.</summary>
        public int Count { get; private set; }

        /// <summary>Where the crowd's copies throw shadows.</summary>
        public bool CastsShadows { get; set; } = true;

        /// <summary>
        /// Bakes a model as it stands now, in no scene. Each of <paramref name="moving"/> is left out of the body and baked
        /// about its own place, unturned, to be posed by itself; one that is null takes no place. Returns the model's number.
        /// </summary>
        public int AddModel(ManaSceneNode model, IReadOnlyList<ManaSceneNode?> moving)
        {
            model.UpdateTransform();
            Matrix4x4.Invert(model.WorldTransform, out var toModel);
            var apart = moving.Where(part => part != null).Select(part => part!).ToHashSet();
            var hidden = new List<(MeshRendererComponent Part, bool Shown)>();
            var parts = new int[moving.Count + 1][];
            for (var i = 0; i < moving.Count; i++)
            {
                parts[i + 1] = [];
                if (moving[i] is { } part)
                {
                    var foot = (part.WorldTransform * toModel).Translation;
                    parts[i + 1] = Bake(part, toModel * Matrix4x4.CreateTranslation(-foot));
                }
            }
            // The body is what is left once the moving parts are out of sight.
            foreach (var part in apart)
            {
                Hide(part, hidden);
            }
            parts[0] = Bake(model, toModel);
            foreach (var (part, shown) in hidden)
            {
                part.IsVisible = shown;
            }
            lock (_sync)
            {
                _models.Add(parts);
                return _models.Count - 1;
            }
        }

        /// <summary>Takes every copy away, to place them anew; the models stay.</summary>
        public void Clear()
        {
            lock (_sync)
            {
                foreach (var places in _placed.Values)
                {
                    places.Clear();
                }
                Count = 0;
            }
        }

        /// <summary>Places one copy: its body, and each moving part in the same order as it was given.</summary>
        /// <param name="fade">The share of its pixels drawn: 1 all, less is dithered.</param>
        public void Add(int model, in Matrix4x4 body, ReadOnlySpan<Matrix4x4> moving, float fade = 1.0f)
        {
            if (fade <= Unseen)
            {
                return;
            }
            // In steps, so that copies nearly as faint are still drawn together.
            fade = MathF.Min(1.0f, MathF.Ceiling(fade * 16.0f) / 16.0f);
            lock (_sync)
            {
                var parts = _models[model];
                Place(parts[0], body, fade);
                for (var i = 0; i < Math.Min(moving.Length, parts.Length - 1); i++)
                {
                    Place(parts[i + 1], moving[i], fade);
                }
                Count++;
            }
        }

        private void Place(int[] meshes, in Matrix4x4 place, float fade)
        {
            var x = (int)MathF.Floor(place.M41 / PatchMetres);
            var z = (int)MathF.Floor(place.M43 / PatchMetres);
            foreach (var mesh in meshes)
            {
                if (!_placed.TryGetValue((mesh, x, z, fade), out var places))
                {
                    places = [];
                    _placed[(mesh, x, z, fade)] = places;
                }
                places.Add(place);
            }
        }

        public void CollectRenderMeshInstances(List<ManaRenderMeshInstance> output, bool includeInEnvironmentCapture, byte postEffects)
        {
            lock (_sync)
            {
                var clusters = new List<(ManaMeshCluster, float)>?[_meshes.Count];
                List<(int, int, int, float)>? empty = null;
                foreach (var (key, places) in _placed)
                {
                    if (places.Count == 0)
                    {
                        // Nobody has been in this patch since: the crowd has moved on.
                        (empty ??= []).Add(key);
                        continue;
                    }
                    (clusters[key.Mesh] ??= []).Add((new ManaMeshCluster(_meshes[key.Mesh].MeshData, places.ToArray()), key.Fade));
                }
                foreach (var key in empty ?? [])
                {
                    _placed.Remove(key);
                }
                for (var i = 0; i < clusters.Length; i++)
                {
                    if (clusters[i] is { } some)
                    {
                        output.Add(_meshes[i] with
                        {
                            Copies = new ManaMeshCopies(some), IncludeInEnvironmentCapture = false, PostEffects = postEffects, CastsShadows = CastsShadows
                        });
                    }
                }
            }
        }

        private static void Hide(ManaSceneNode node, List<(MeshRendererComponent, bool)> hidden)
        {
            foreach (var part in node.Components.OfType<MeshRendererComponent>())
            {
                hidden.Add((part, part.IsVisible));
                part.IsVisible = false;
            }
            foreach (var child in node.Children)
            {
                Hide(child, hidden);
            }
        }

        private int[] Bake(ManaSceneNode node, Matrix4x4 toOrigin)
        {
            var read = new List<ManaRenderMeshInstance>();
            node.CollectRenderMeshInstances(read);
            var bySurface = new Dictionary<Surface, List<ManaRenderMeshInstance>>();
            foreach (var part in read)
            {
                if (part.MeshData.Indexes.Length == 0 || part.Copies != null)
                {
                    continue;
                }
                var data = part.MeshData;
                var surface = new Surface(Step(part.Metallic), Step(part.Roughness), part.FlatShaded, part.Unlit, part.Emission, part.EmissionStrength,
                    data.AlbedoTexturePath, data.AlbedoTextureBytes, data.NormalTexturePath, data.EmissionTexturePath, part.UvTransform, data.NearestFiltering);
                if (!bySurface.TryGetValue(surface, out var parts))
                {
                    parts = [];
                    bySurface[surface] = parts;
                }
                parts.Add(part);
            }
            return [.. bySurface.Select(entry => Keep(Merge(entry.Key, entry.Value, toOrigin)))];
        }

        private static float Step(float value) => MathF.Round(value / SurfaceStep) * SurfaceStep;

        // Wheels are the same on every car: a mesh like one already here is that one.
        private int Keep(ManaRenderMeshInstance mesh)
        {
            lock (_sync)
            {
                var hash = mesh.MeshData.GeometryHash;
                if (!_alike.TryGetValue(hash, out var alike))
                {
                    alike = [];
                    _alike[hash] = alike;
                }
                foreach (var index in alike)
                {
                    var other = _meshes[index];
                    if (mesh with { MeshData = other.MeshData, InstanceKey = other.InstanceKey, MeshKey = other.MeshKey, Name = other.Name } == other
                        && mesh.MeshData.AlbedoTexturePath == other.MeshData.AlbedoTexturePath
                        && ReferenceEquals(mesh.MeshData.AlbedoTextureBytes, other.MeshData.AlbedoTextureBytes))
                    {
                        return index;
                    }
                }
                var key = $"crowd:{name}:{Guid.NewGuid():N}";
                _meshes.Add(mesh with { InstanceKey = key, MeshKey = key });
                alike.Add(_meshes.Count - 1);
                return _meshes.Count - 1;
            }
        }

        private ManaRenderMeshInstance Merge(Surface surface, List<ManaRenderMeshInstance> parts, Matrix4x4 toOrigin)
        {
            var vertices = parts.Sum(part => part.MeshData.Positions.Length);
            var positions = new Vector3[vertices];
            var normals = new Vector3[vertices];
            var colors = new Vector4[vertices];
            var uv0 = new Vector2[vertices];
            var uv1 = new Vector2[vertices];
            var indexes = new uint[parts.Sum(part => part.MeshData.Indexes.Length)];
            var vertex = 0;
            var index = 0;
            foreach (var part in parts)
            {
                var data = part.MeshData;
                var place = part.WorldTransform * toOrigin;
                if (!Matrix4x4.Invert(place, out var inverse))
                {
                    inverse = Matrix4x4.Identity;
                }
                var turn = Matrix4x4.Transpose(inverse);
                for (var i = 0; i < data.Positions.Length; i++)
                {
                    positions[vertex + i] = Vector3.Transform(data.Positions[i], place);
                    var normal = Vector3.UnitY;
                    if (i < data.Normals.Length)
                    {
                        normal = Vector3.TransformNormal(data.Normals[i], turn);
                    }
                    if (normal.LengthSquared() > 1e-12f)
                    {
                        normal = Vector3.Normalize(normal);
                    }
                    normals[vertex + i] = normal;
                    var color = part.Albedo;
                    if (i < data.Colors.Length)
                    {
                        color *= data.Colors[i];
                    }
                    // Glass is drawn as solid as the rest: copies are not sorted from the back.
                    colors[vertex + i] = color with { W = 1.0f };
                    if (i < data.TextureCoordinates0.Length)
                    {
                        uv0[vertex + i] = data.TextureCoordinates0[i];
                    }
                    if (i < data.TextureCoordinates1.Length)
                    {
                        uv1[vertex + i] = data.TextureCoordinates1[i];
                    }
                }
                // A mirrored part's faces are wound the other way round.
                var mirrored = place.GetDeterminant() < 0.0f;
                for (var i = 0; i + 2 < data.Indexes.Length; i += 3)
                {
                    indexes[index + i] = data.Indexes[i] + (uint)vertex;
                    var second = data.Indexes[i + 1] + (uint)vertex;
                    var third = data.Indexes[i + 2] + (uint)vertex;
                    if (mirrored)
                    {
                        (second, third) = (third, second);
                    }
                    indexes[index + i + 1] = second;
                    indexes[index + i + 2] = third;
                }
                index += data.Indexes.Length;
                vertex += data.Positions.Length;
            }
            return new ManaRenderMeshInstance
            {
                Name = name,
                MeshVersion = 1,
                WorldTransform = Matrix4x4.Identity,
                Metallic = surface.Metallic,
                Roughness = surface.Roughness,
                FlatShaded = surface.FlatShaded,
                Unlit = surface.Unlit,
                Emission = surface.Emission,
                EmissionStrength = surface.EmissionStrength,
                UvTransform = surface.UvTransform,
                MeshData = new ManaMeshCpuData
                {
                    Positions = positions, Normals = normals, Colors = colors, Indexes = indexes, TextureCoordinates0 = uv0, TextureCoordinates1 = uv1,
                    AlbedoTexturePath = surface.Albedo, AlbedoTextureBytes = surface.AlbedoBytes, NormalTexturePath = surface.Normal,
                    EmissionTexturePath = surface.Glow, NearestFiltering = surface.Nearest, AlbedoFactor = parts[0].MeshData.AlbedoFactor
                }
            };
        }
    }
}
