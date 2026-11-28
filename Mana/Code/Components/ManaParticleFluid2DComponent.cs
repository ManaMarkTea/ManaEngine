using System.ComponentModel;
using Mana.Code.Nodes;
using Mana.Code.Shapes;
using ManaCore.Graphics;
using ManaCore.Diagnostics;

namespace Mana.Code.Components;

/// <summary>Liquid particles constrained to the node's XY plane, with a continuous source and a reconstructed surface.</summary>
[DisplayName("Particle Fluid 2D")]
public sealed class ManaParticleFluid2DComponent : ManaComponent
{
    public const string ScriptType = "ParticleFluid2D";
    private const float StepSeconds = 1f / 90f;
    private const float DrawInterval = 1f / 30f;

    [Category("Volume")] public Vector2 Size { get; set; } = new(12f, 8f);
    [Category("Volume")] public float ParticleSpacing { get; set; } = 0.14f;
    [Category("Volume")] public float InitialFillHeight { get; set; }
    [Category("Volume")] public bool DrainAtEdges { get; set; }
    [Category("Volume")] public bool PreviewInEditor { get; set; } = true;
    [Category("Source")] public Vector2 SourceOffset { get; set; } = new(2f, 5f);
    [Category("Source")] public Vector2 SourceSize { get; set; } = new(1.5f, 1f);
    [Category("Source")] public bool StartFilled { get; set; } = true;
    /// <summary>Square node units of water emitted per simulated second.</summary>
    [Category("Source")] public float SourceRate { get; set; }
    [Category("Motion")] public Vector2 Gravity { get; set; } = new(0f, -9.81f);
    [Category("Motion")] public float Viscosity { get; set; } = 0.17f;
    [Category("Motion")] public float Speed { get; set; } = 1f;
    [Category("Appearance")] public Vector4 Color { get; set; } = new(0.075f, 0.51f, 0.82f, 0.94f);
    /// <summary>Distance from the free edge, in node units, where the water reaches its deepest color.</summary>
    [Category("Appearance")] public float DepthFadeDistance { get; set; } = 0.95f;
    [Category("Appearance")] public float DepthDarkening { get; set; } = 0.88f;

    private readonly ManaDrawingNode _drawing;
    private readonly Action _tick;
    private (Vector2 Size, Vector2 SourceMin, Vector2 SourceMax, float Waterline, float Spacing, bool Drain, bool StartFilled) _layout;
    private ManaFluidColliders _colliders = new();
    private ManaParticleFluid? _fluid;
    private ManaParticleFluidPicture? _picture;
    private MeshRendererComponent? _renderer;
    private Random _random = new(27);
    private (Vector4 Color, float FadeDistance, float Darkening) _drawnAppearance;
    private float _carry;
    private float _drawTime;
    private float _sourceCarry;
    private bool _restart = true;

    public ManaParticleFluid2DComponent(ManaSceneNode owner) : base(owner)
    {
        Name = "Particle Fluid 2D";
        _drawing = new ManaDrawingNode(owner, Name);
        _tick = Tick;
    }

    public ReadOnlySpan<Vector3> GetParticlePositions()
    {
        if (_fluid != null)
        {
            return _fluid.Positions;
        }
        return [];
    }

    public override void UpdateComponent() => Context.World.PostUpdateFutures.Add(_tick);
    public override void BeginPlay() => _restart = true;
    public override void EndPlay() => _restart = true;

    public override void OnRemoved()
    {
        _drawing.Clear();
        _colliders = new ManaFluidColliders();
        _fluid = null;
        _picture = null;
        _renderer = null;
        _restart = true;
    }

    private void Tick()
    {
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
        var offset = Clamp(SourceOffset, -100f, 100f);
        var start = Vector2.Clamp(offset, Vector2.Zero, size);
        var end = Vector2.Clamp(offset + Clamp(SourceSize, 0f, 100f), Vector2.Zero, size);
        var waterline = Clamp(InitialFillHeight, 0f, size.Y);
        var spacing = Math.Max(Clamp(ParticleSpacing, 0.035f, 100f), Math.Max(size.X, size.Y) / 124f);
        var layout = (size, start, end, waterline, spacing, DrainAtEdges, StartFilled);
        var reset = _restart || _fluid == null || _layout != layout;
        if (reset)
        {
            _restart = false;
            _layout = layout;
            var fills = new List<(Vector3, Vector3)> { (Vector3.Zero, new Vector3(size.X, waterline, 0f)) };
            if (StartFilled)
            {
                fills.Add((new Vector3(start.X, Math.Max(start.Y, waterline), 0f), new Vector3(end, 0f)));
            }
            _fluid = new ManaParticleFluid(new Vector3(size, 0f), fills.ToArray(), spacing, true, DrainAtEdges, true);
            _colliders = new ManaFluidColliders();
            _picture = new ManaParticleFluidPicture(size, _fluid.Spacing);
            _picture.RefreshClip(Context.Physics, inverse);
            _fluid.RemoveParticlesInside(_picture.IsSolid);
            _drawing.Clear();
            _renderer = null;
            _carry = 0f;
            _drawTime = 0f;
            _sourceCarry = 0f;
            _random = new Random(27);
        }
        if (_fluid is not { } fluid || _picture is not { } picture)
        {
            return;
        }

        var clipRefreshed = reset;
        _carry = Math.Min(2f * StepSeconds, _carry + Clamp(elapsed, 0f, 0.1f) * Clamp(Speed, 0f, 4f));
        if (_carry >= StepSeconds)
        {
            using var profile = ManaFrameProfiler.Measure("Fluid 2D: particles");
            _colliders.Refresh(Context.Physics, domain, inverse, new Vector3(size, 0f), planar: true);
            var gravity = new Vector3(Clamp(Gravity, -120f, 120f), 0f);
            var viscosity = Clamp(Viscosity, 0f, 1f);
            var rate = Clamp(SourceRate, 0f, 100f);
            var emitting = rate > 0f && start.X < end.X && start.Y < end.Y;
            if (emitting && !clipRefreshed)
            {
                picture.RefreshClip(Context.Physics, inverse);
                clipRefreshed = true;
            }
            var moving = true;
            while (_carry >= StepSeconds)
            {
                if (emitting)
                {
                    Emit(fluid, picture, start, end, rate);
                }
                fluid.Step(StepSeconds, gravity, viscosity, _colliders, moving);
                moving = false;
                _carry -= StepSeconds;
                _drawTime += StepSeconds;
            }
        }

        var appearance = (Color: Vector4.Clamp(Color, Vector4.Zero, Vector4.One),
            FadeDistance: Clamp(DepthFadeDistance, 0.01f, 100f), Darkening: Clamp(DepthDarkening, 0f, 1f));
        if (Context.GraphicsDevice != null && (_renderer == null || _drawTime >= DrawInterval || _drawnAppearance != appearance))
        {
            using var profile = ManaFrameProfiler.Measure("Fluid 2D: surface");
            _drawTime = 0f;
            _drawnAppearance = appearance;
            if (!clipRefreshed)
            {
                picture.RefreshClip(Context.Physics, inverse);
            }
            picture.Draw(fluid.Positions, appearance.Color, appearance.FadeDistance, appearance.Darkening, DrainAtEdges);
            if (_renderer == null)
            {
                var texture = picture.Texture;
                var mesh = new ManaSpriteMesh(Context, texture, Name, size, Vector2.Zero, Vector4.One, false, lift: 0.01f);
                var material = mesh.Materials[0];
                material.Unlit = true;
                material.OpacityMode = ManaOpacityMode.Blend;
                material.UvOffset = new Vector2(0.5f / texture.Width, 0.5f / texture.Height);
                material.UvScale = Vector2.One - material.UvOffset * 2f;
                _renderer = _drawing.Add(mesh);
            }
        }
    }

    private void Emit(ManaParticleFluid fluid, ManaParticleFluidPicture picture, Vector2 start, Vector2 end, float rate)
    {
        _sourceCarry = Math.Min(12f, _sourceCarry + rate * StepSeconds / (fluid.Spacing * fluid.Spacing));
        var attempts = (int)_sourceCarry * 4;
        for (var i = 0; i < attempts && _sourceCarry >= 1f; i++)
        {
            var random = new Vector2(_random.NextSingle(), _random.NextSingle());
            var point = new Vector3(start + (end - start) * random, 0f);
            if (!picture.IsSolid(point) && fluid.TryEmit(point, _colliders))
            {
                _sourceCarry--;
            }
        }
    }

    private static Vector2 Clamp(Vector2 value, float min, float max) =>
        new(Clamp(value.X, min, max), Clamp(value.Y, min, max));

    private static float Clamp(float value, float min, float max)
    {
        if (!float.IsFinite(value))
        {
            value = 0f;
        }
        return Math.Clamp(value, min, max);
    }
}
