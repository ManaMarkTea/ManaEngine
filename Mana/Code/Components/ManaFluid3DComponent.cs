using System.ComponentModel;
using Mana.Code.ManaShaders;
using Mana.Code.Materials;
using Mana.Code.Nodes;
using Mana.Code.Shapes;
using ManaCore.Diagnostics;

namespace Mana.Code.Components;

/// <summary>A volume of liquid that sloshes, breaks into drops and flows round the level's physics shapes.</summary>
[DisplayName("Fluid 3D")]
public sealed class ManaFluid3DComponent : ManaComponent
{
    public const string ScriptType = "Fluid3D";
    private const float StepSeconds = 1f / 90f;
    private const int MaxStepsPerFrame = 2;

    /// <summary>Closed simulation box extending along the node's local positive axes.</summary>
    [Category("Volume")] public Vector3 Size { get; set; } = new(7f, 5f, 6f);
    [Category("Volume")] public Vector3 FillOffset { get; set; } = new(0.7f, 2.3f, 1.7f);
    [Category("Volume")] public Vector3 FillSize { get; set; } = new(2.5f, 1.8f, 2.5f);
    /// <summary>Spacing in node units. The solver automatically coarsens large particle fills.</summary>
    [Category("Volume")] public float ParticleSpacing { get; set; } = 0.2f;

    [Category("Simulation")] public Vector3 Gravity { get; set; } = new(0f, -9.81f, 0f);
    [Category("Simulation")] public float Viscosity { get; set; } = 0.12f;
    [Category("Simulation")] public float Speed { get; set; } = 1f;
    [Category("Simulation")] public bool PreviewInEditor { get; set; } = true;

    [Category("Appearance")] public Vector4 Color { get; set; } = new(0.035f, 0.43f, 0.59f, 1f);
    [Category("Appearance")] public float Roughness { get; set; } = 0.22f;
    /// <summary>Water thickness along the node's Y axis, in node units, at which the color reaches its deepest shade.</summary>
    [Category("Appearance")] public float DepthFadeDistance { get; set; } = 0.9f;
    [Category("Appearance")] public float DepthDarkening { get; set; } = 0.72f;
    /// <summary>Surface grid cell size as a share of particle spacing. Higher values produce a coarser, cheaper mesh.</summary>
    [Category("Performance")] public float SurfaceCellScale { get; set; } = 0.65f;
    /// <summary>Target mesh refreshes per simulated second, independent of the particle solver's update rate.</summary>
    [Category("Performance")] public float SurfaceUpdateRate { get; set; } = 30f;

    private readonly Action _tick;
    private readonly ManaDrawingNode _drawing;
    private ManaFluidColliders _colliders = new();
    private ManaParticleFluid? _fluid;
    private ManaParticleFluidSurface? _surface;
    private ManaMesh? _mesh;
    private MeshRendererComponent? _renderer;
    private (Vector3 Size, Vector3 Start, Vector3 End, float Spacing) _layout;
    private float _carry;
    private float _sinceMesh;
    private (float CellScale, float FadeDistance, float Darkening) _drawnSurface;
    private bool _restart = true;

    public ManaFluid3DComponent(ManaSceneNode owner) : base(owner)
    {
        Name = "Fluid 3D";
        _tick = Tick;
        _drawing = new ManaDrawingNode(owner, Name);
    }

    /// <summary>Current particle centers in node-local coordinates.</summary>
    public ReadOnlySpan<Vector3> GetParticlePositions()
    {
        if (_fluid is { } fluid)
        {
            return fluid.Positions;
        }
        return [];
    }

    public override void UpdateComponent() => Context.World.PostUpdateFutures.Add(_tick);
    public override void BeginPlay() => Restart();
    public override void EndPlay() => Restart();

    public void Restart() => _restart = true;

    public override void OnRemoved()
    {
        _drawing.Clear();
        _mesh = null;
        _renderer = null;
        _fluid = null;
        _surface = null;
        _colliders = new ManaFluidColliders();
    }

    private void Tick()
    {
        // Collider node transforms are final only after the scene's component walk.
        lock (Context.World.SceneLock)
        {
            if (!Owner.Components.Contains(this))
            {
                return;
            }
            var elapsed = 0f;
            if (!ManaTime.GlobalTime.TimePaused && (PreviewInEditor || Context.World.IsPlaying))
            {
                elapsed = (float)ManaTime.GlobalTime.DeltaTime.TotalSeconds;
            }
            Advance(elapsed);
        }
    }

    public void Advance(float elapsed)
    {
        var domain = Owner.WorldTransform;
        if (!Matrix4x4.Invert(domain, out var inverse))
        {
            return;
        }

        var size = Clamp(Size, 0.05f, 100f);
        var offset = Clamp(FillOffset, -100f, 100f);
        var start = Vector3.Clamp(offset, Vector3.Zero, size);
        var end = Vector3.Clamp(offset + Clamp(FillSize, 0f, 100f), Vector3.Zero, size);
        // Keep the density extraction grid bounded even for very large but mostly empty domains.
        var spacing = Math.Max(Clamp(ParticleSpacing, 0.025f, 100f), Math.Max(size.X, Math.Max(size.Y, size.Z)) / 40f);
        var layout = (size, start, end, spacing);
        var reset = _restart || _layout != layout || _fluid == null;
        if (reset)
        {
            _restart = false;
            _layout = layout;
            _fluid = new ManaParticleFluid(size, start, end, spacing);
            _colliders = new ManaFluidColliders();
            _surface = null;
            _carry = 0f;
            _sinceMesh = 0f;
        }

        if (_fluid is not { } fluid || fluid.Positions.IsEmpty)
        {
            if (_renderer != null)
            {
                _renderer.IsVisible = false;
            }
            return;
        }
        // A slow frame must not schedule a burst of work that makes the next frame even slower.
        _carry = Math.Min(MaxStepsPerFrame * StepSeconds, _carry + Clamp(elapsed, 0f, 0.1f) * Clamp(Speed, 0f, 4f));
        if (_carry >= StepSeconds)
        {
            using var profile = ManaFrameProfiler.Measure("Fluid 3D: particles");
            _colliders.Refresh(Context.Physics, domain, inverse, size);
            var gravity = Clamp(Gravity, -150f, 150f);
            var viscosity = Clamp(Viscosity, 0f, 1f);
            var moving = true;
            while (_carry >= StepSeconds)
            {
                fluid.Step(StepSeconds, gravity, viscosity, _colliders, moving);
                moving = false;
                _carry -= StepSeconds;
                _sinceMesh += StepSeconds;
            }
        }

        if (Context.GraphicsDevice == null)
        {
            return;
        }
        var appearance = (CellScale: Clamp(SurfaceCellScale, 0.5f, 1f),
            FadeDistance: Clamp(DepthFadeDistance, 0.01f, 100f), Darkening: Clamp(DepthDarkening, 0f, 1f));
        var meshInterval = 1f / Clamp(SurfaceUpdateRate, 10f, 90f);
        if (reset || _mesh == null || _sinceMesh >= meshInterval || _renderer is { IsVisible: false } || appearance != _drawnSurface)
        {
            using var profile = ManaFrameProfiler.Measure("Fluid 3D: surface");
            if (_surface == null || _drawnSurface.CellScale != appearance.CellScale)
            {
                _surface = new ManaParticleFluidSurface(size, fluid.Spacing, appearance.CellScale);
            }
            var data = _surface.Build(fluid.Positions, appearance.FadeDistance, appearance.Darkening);
            _drawnSurface = appearance;
            _sinceMesh %= meshInterval;
            if (data.Indexes.Length > 0)
            {
                Publish(data);
            }
            else if (_renderer != null)
            {
                _renderer.IsVisible = false;
            }
        }
        if (_renderer is { } renderer)
        {
            renderer.Material.Albedo.Value = Vector4.Clamp(Color, Vector4.Zero, Vector4.One);
            renderer.Material.Roughness.Value = Clamp(Roughness, 0.06f, 1f);
        }
    }

    private void Publish(ManaCore.Graphics.ManaMeshCpuData data)
    {
        if (_mesh == null)
        {
            var material = new ManaMaterial(Context) { Name = "Liquid", Shader = new ManaPbrShader(Context) };
            material.Metallic.Value = 0.08f;
            _mesh = new ManaMesh(Context) { Name = Name, Materials = [material] };
        }
        _mesh.SetCpuData(data);
        _renderer ??= _drawing.Add(_mesh);
        _renderer.IsVisible = true;
    }

    private static Vector3 Clamp(Vector3 value, float low, float high) => new(Clamp(value.X, low, high), Clamp(value.Y, low, high), Clamp(value.Z, low, high));

    private static float Clamp(float value, float low, float high)
    {
        if (!float.IsFinite(value))
        {
            return Math.Clamp(0f, low, high);
        }
        return Math.Clamp(value, low, high);
    }
}
