using System.Numerics;
using System.Runtime.InteropServices;
using ManaCore.Graphics;

namespace ManaGraphics.Code.Graphics.Resources;

/// <summary>
/// Joins a model's parts that look alike into one mesh, kept until the parts change; never touches the scene's objects.
/// Merged in the first part's own space, so a model that moves as a whole keeps its mesh.
/// </summary>
public sealed class ManaStaticMeshBatcher
{
    public int MaxVertices { get; init; } = 1 << 20;
    private long _nextId;
    private ManaRenderMeshInstance[]? _lastInput;
    private List<ManaRenderMeshInstance>? _lastOutput;
    /// <summary>Frames a model's parts must hold still against one another before they are joined again.</summary>
    private const int StillFrames = 60;

    private Dictionary<(string Scope, string First), Slot> _slots = new();
    private readonly Dictionary<ulong, List<Slot>> _alike = new();

    /// <summary>A part and its place measured from the first part.</summary>
    private sealed record Source(string? Instance, string? Mesh, ulong Version, ulong Geometry, Matrix4x4 Place);

    private sealed class Slot
    {
        public required Source[] Sources;
        public required Maps Maps;
        public string Id = "";
        public Matrix4x4 Anchor;
        public ManaMeshCpuData? Data;
        public ManaRenderMeshInstance? Merged;
        public int Wait;
    }

    /// <summary>The pictures a merged mesh carries; the rest of the look is the instance's and can change freely.</summary>
    private sealed record Maps(string? Albedo, byte[]? AlbedoBytes, Vector4? Factor, string? Normal, string? Emission, string? Metallic,
        string? Roughness, string? Occlusion, string? Opacity, bool Nearest)
    {
        public Maps(ManaMeshCpuData data)
            : this(data.AlbedoTexturePath, data.AlbedoTextureBytes, data.AlbedoFactor, data.NormalTexturePath, data.EmissionTexturePath,
                data.MetallicTexturePath, data.RoughnessTexturePath, data.OcclusionTexturePath, data.OpacityTexturePath, data.NearestFiltering)
        {
        }
    }

    private sealed record Surface(
        string? StaticBatchKey,
        string? ShaderName,
        Vector4 Albedo,
        float Metallic,
        float Roughness,
        bool FlatShaded,
        bool Unlit,
        float AmbientOcclusion,
        Vector4 Emission,
        float EmissionStrength,
        float? PbrDebugMode,
        bool IncludeInEnvironmentCapture,
        bool IsTransparent,
        bool DisableDepthWrite,
        bool AlwaysOnTop,
        bool OutlineEnabled,
        byte PostEffects,
        Vector4 UvTransform,
        float InsetDepth,
        float NormalStrength,
        ManaOpacityMode OpacityMode,
        float AlphaCutoff,
        float Opacity,
        float Fade,
        float StandOut,
        float? BuiltTo,
        Vector3 BuiltGlow,
        bool CastsShadows,
        string? AlbedoTexturePath,
        string? NormalTexturePath,
        string? EmissionTexturePath,
        string? MetallicTexturePath,
        string? RoughnessTexturePath,
        string? OcclusionTexturePath,
        string? OpacityTexturePath,
        byte[]? AlbedoTextureBytes,
        Vector4? AlbedoFactor,
        bool NearestFiltering);
    private static Surface Key(ManaRenderMeshInstance i) => new(
        i.StaticBatchKey,
        i.ShaderName,
        i.Albedo,
        i.Metallic,
        i.Roughness,
        i.FlatShaded,
        i.Unlit,
        i.AmbientOcclusion,
        i.Emission,
        i.EmissionStrength,
        i.PbrDebugMode,
        i.IncludeInEnvironmentCapture,
        i.IsTransparent,
        i.DisableDepthWrite,
        i.AlwaysOnTop,
        i.OutlineEnabled,
        i.PostEffects,
        i.UvTransform,
        i.InsetDepth,
        i.NormalStrength,
        i.OpacityMode,
        i.AlphaCutoff,
        i.Opacity,
        i.Fade,
        i.StandOut,
        i.BuiltTo,
        i.BuiltGlow,
        i.CastsShadows,
        i.MeshData.AlbedoTexturePath,
        i.MeshData.NormalTexturePath,
        i.MeshData.EmissionTexturePath,
        i.MeshData.MetallicTexturePath,
        i.MeshData.RoughnessTexturePath,
        i.MeshData.OcclusionTexturePath,
        i.MeshData.OpacityTexturePath,
        i.MeshData.AlbedoTextureBytes,
        i.MeshData.AlbedoFactor,
        i.MeshData.NearestFiltering);

    public List<ManaRenderMeshInstance> Build(IReadOnlyList<ManaRenderMeshInstance> input)
    {
        if (_lastInput != null && _lastOutput != null && input.SequenceEqual(_lastInput)) return _lastOutput;
        var output = new List<ManaRenderMeshInstance>();
        var groups = new Dictionary<Surface, List<List<ManaRenderMeshInstance>>>();
        var vertexCounts = new Dictionary<Surface, int>();
        foreach (var instance in input)
        {
            if (instance.MeshData.Positions.Length == 0 || instance.MeshData.Indexes.Length == 0) continue;
            if (instance.StaticBatchKey == null || instance.IsTransparent || instance.AlwaysOnTop || instance.OutlineEnabled
                || instance.CustomShaderUniforms is { Count: > 0 } || (instance.ShaderName != null && instance.ShaderName != "ManaPbrShader")
                || instance.PrecisePosition != null || !Matrix4x4.Invert(instance.WorldTransform, out _))
            {
                output.Add(instance);
                continue;
            }
            var key = Key(instance);
            if (!groups.TryGetValue(key, out var chunks)) groups[key] = chunks = new();
            if (chunks.Count == 0 || vertexCounts.GetValueOrDefault(key) + instance.MeshData.Positions.Length > MaxVertices)
            {
                chunks.Add(new());
                vertexCounts[key] = 0;
            }
            chunks[^1].Add(instance);
            vertexCounts[key] += instance.MeshData.Positions.Length;
        }
        var next = new Dictionary<(string Scope, string First), Slot>();
        var merged = false;
        var waiting = false;
        foreach (var (key, chunks) in groups)
        {
            foreach (var parts in chunks)
            {
                if (parts.Count == 1)
                {
                    output.Add(parts[0]);
                    continue;
                }
                var anchor = parts[0].WorldTransform;
                Matrix4x4.Invert(anchor, out var toAnchor);
                var sources = parts.Select(i => new Source(i.InstanceKey, i.MeshKey, i.MeshVersion, i.MeshData.GeometryHash, i.WorldTransform * toAnchor)).ToArray();
                var slotKey = (key.StaticBatchKey ?? "", parts[0].InstanceKey ?? "");
                var maps = new Maps(parts[0].MeshData);
                if (!_slots.TryGetValue(slotKey, out var slot) || slot.Maps != maps || !SameParts(slot.Sources, sources))
                {
                    slot = new Slot { Sources = sources, Maps = maps };
                }
                else if (!SamePlaces(slot.Sources, sources, anchor, slot.Anchor == anchor))
                {
                    // Its parts move against one another: drawn one by one until they have been still a while.
                    slot.Sources = sources;
                    slot.Merged = null;
                    slot.Data = null;
                    slot.Wait = StillFrames;
                }
                slot.Anchor = anchor;
                next.TryAdd(slotKey, slot);
                if (slot.Wait > 0)
                {
                    slot.Wait--;
                    waiting = true;
                    output.AddRange(parts);
                    continue;
                }
                if (slot.Data == null)
                {
                    slot.Data = FindAlike(slot, anchor) ?? Merge(parts, toAnchor);
                    slot.Id = $"static-batch:{++_nextId}";
                    Share(slot);
                    merged = true;
                }
                var instance = parts[0] with { InstanceKey = slot.Id, MeshKey = slot.Id, MeshVersion = 1, Name = "Static render batch", MeshData = slot.Data };
                if (slot.Merged == null || !slot.Merged.Equals(instance))
                {
                    slot.Merged = instance;
                }
                output.Add(slot.Merged);
            }
        }
        var dropped = merged || next.Count != _slots.Count;
        _slots = next;
        if (dropped)
        {
            _alike.Clear();
            foreach (var slot in next.Values)
            {
                Share(slot);
            }
        }
        _lastInput = null;
        if (!waiting)
        {
            _lastInput = input.ToArray();
        }
        _lastOutput = output;
        return output;
    }

    public void Clear()
    {
        _slots.Clear();
        _alike.Clear();
        _lastInput = null;
        _lastOutput = null;
    }

    private static bool SameParts(Source[] a, Source[] b)
    {
        return a.Length == b.Length && a.Zip(b).All(pair => pair.First.Instance == pair.Second.Instance && pair.First.Mesh == pair.Second.Mesh
            && pair.First.Version == pair.Second.Version && pair.First.Geometry == pair.Second.Geometry);
    }

    // The whole thing moving leaves rounding in each part's place, so only one standing still is compared to the bit.
    private static bool SamePlaces(Source[] a, Source[] b, Matrix4x4 anchor, bool exactly)
    {
        var scale = MathF.Max(new Vector3(anchor.M11, anchor.M12, anchor.M13).Length(), 1e-6f);
        for (var i = 0; i < a.Length; i++)
        {
            var (p, q) = (a[i].Place, b[i].Place);
            if (p == q)
            {
                continue;
            }
            if (exactly || Vector3.Distance(p.Translation, q.Translation) * scale > 0.001f)
            {
                return false;
            }
            var size = MathF.Max(MathF.Max(MathF.Abs(p.M11) + MathF.Abs(p.M12) + MathF.Abs(p.M13), MathF.Abs(p.M21) + MathF.Abs(p.M22) + MathF.Abs(p.M23)), 1e-6f);
            var d = p - q;
            var turned = MathF.Max(MathF.Max(Largest(d.M11, d.M12, d.M13), Largest(d.M21, d.M22, d.M23)), Largest(d.M31, d.M32, d.M33));
            if (turned > 0.0005f * size)
            {
                return false;
            }
        }
        return true;
    }

    private static float Largest(float x, float y, float z) => MathF.Max(MathF.Abs(x), MathF.Max(MathF.Abs(y), MathF.Abs(z)));

    private static ulong ShapeKey(Slot slot)
    {
        var hash = 14695981039346656037UL;
        foreach (var source in slot.Sources)
        {
            hash = (hash ^ source.Geometry) * 1099511628211UL;
        }
        return hash;
    }

    private void Share(Slot slot)
    {
        if (slot.Data == null)
        {
            return;
        }
        var key = ShapeKey(slot);
        if (!_alike.TryGetValue(key, out var alike))
        {
            _alike[key] = alike = new();
        }
        if (!alike.Any(other => ReferenceEquals(other.Data, slot.Data)))
        {
            alike.Add(slot);
        }
    }

    // Another copy of the same model, merged already: its geometry serves for this one too, and the two draw as instances.
    private ManaMeshCpuData? FindAlike(Slot slot, Matrix4x4 anchor)
    {
        if (!_alike.TryGetValue(ShapeKey(slot), out var alike))
        {
            return null;
        }
        return alike.FirstOrDefault(other => other.Maps == slot.Maps && other.Sources.Length == slot.Sources.Length
            && other.Sources.Zip(slot.Sources).All(pair => pair.First.Geometry == pair.Second.Geometry)
            && SamePlaces(other.Sources, slot.Sources, anchor, false))?.Data;
    }

    private static ManaMeshCpuData Merge(List<ManaRenderMeshInstance> parts, Matrix4x4 toAnchor)
    {
        var count = parts.Sum(i => i.MeshData.Positions.Length);
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        var colors = new Vector4[count];
        var uv0 = new Vector2[count];
        var uv1 = new Vector2[count];
        var indexes = new uint[parts.Sum(i => i.MeshData.Indexes.Length)];
        int vertex = 0, index = 0;
        foreach (var part in parts)
        {
            var data = part.MeshData;
            var place = part.WorldTransform * toAnchor;
            Matrix4x4.Invert(place, out var inverse);
            var normalTransform = Matrix4x4.Transpose(inverse);
            // iOS AOT can read past the end of Vector2/Vector3 arrays; read their scalar storage instead.
            var points = MemoryMarshal.Cast<Vector3, float>(data.Positions.AsSpan());
            var directions = MemoryMarshal.Cast<Vector3, float>(data.Normals.AsSpan());
            var tex0 = MemoryMarshal.Cast<Vector2, float>(data.TextureCoordinates0.AsSpan());
            var tex1 = MemoryMarshal.Cast<Vector2, float>(data.TextureCoordinates1.AsSpan());
            for (var v = 0; v < data.Positions.Length; v++)
            {
                positions[vertex + v] = Vector3.Transform(new Vector3(points[v * 3], points[v * 3 + 1], points[v * 3 + 2]), place);
                var n = Vector3.TransformNormal(v < data.Normals.Length ? new Vector3(directions[v * 3], directions[v * 3 + 1], directions[v * 3 + 2]) : Vector3.UnitY, normalTransform);
                normals[vertex + v] = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
                colors[vertex + v] = v < data.Colors.Length ? data.Colors[v] : Vector4.One;
                uv0[vertex + v] = v < data.TextureCoordinates0.Length ? new Vector2(tex0[v * 2], tex0[v * 2 + 1]) : Vector2.Zero;
                uv1[vertex + v] = v < data.TextureCoordinates1.Length ? new Vector2(tex1[v * 2], tex1[v * 2 + 1]) : Vector2.Zero;
            }
            for (var i = 0; i < data.Indexes.Length; i++) indexes[index + i] = data.Indexes[i] + (uint)vertex;
            index += data.Indexes.Length;
            vertex += data.Positions.Length;
        }
        var template = parts[0].MeshData;
        return new ManaMeshCpuData
        {
            Positions = positions, Normals = normals, Colors = colors, Indexes = indexes,
            TextureCoordinates0 = ManaMeshCpuData.Used(uv0), TextureCoordinates1 = ManaMeshCpuData.Used(uv1),
            AlbedoTexturePath = template.AlbedoTexturePath,
            NormalTexturePath = template.NormalTexturePath,
            EmissionTexturePath = template.EmissionTexturePath,
            MetallicTexturePath = template.MetallicTexturePath,
            RoughnessTexturePath = template.RoughnessTexturePath,
            OcclusionTexturePath = template.OcclusionTexturePath,
            OpacityTexturePath = template.OpacityTexturePath,
            AlbedoTextureBytes = template.AlbedoTextureBytes,
            AlbedoFactor = template.AlbedoFactor,
            NearestFiltering = template.NearestFiltering,
        };
    }
}
