using Mana.Code.Content;
using Mana.Code.Nodes;
using Mana.Code.GameModes;
using ManaCore.Graphics;
using ManaUI;

namespace Mana.Code.Components;

public enum ManaCanvasSpace { Screen, World }

/// <summary>A screen overlay or a depth-tested ManaUI layout centred on the node's XY plane.</summary>
public sealed class ManaUiCanvasComponent(ManaSceneNode owner) : ManaComponent(owner), IManaRenderInstanceSource
{
    [AssetKind(UiMarkup.Extension)]
    public ManaAssetRef Layout { get; set; } = ManaAssetRef.None;

    /// <summary>The game mode whose view model (<c>HudViewModel</c>) the layout binds to; empty for a static layout.</summary>
    public string BindingSource { get; set; } = string.Empty;
    public bool Visible { get; set; } = true;

    public ManaCanvasSpace Space { get; set; }
    public float Width { get; set; } = 2;
    public float Height { get; set; } = 1;
    public int PixelWidth { get; set; } = 512;
    public int PixelHeight { get; set; } = 256;
    public bool Billboard { get; set; }
    public bool Unlit { get; set; } = true;

    internal ManaLevelGameMode? BindingMode { get; set; }
    private ManaUiTexture? _texture;
    private ManaMeshCpuData? _quad;
    private (ManaAssetRef Layout, int W, int H, UiTheme Theme, ManaLevelGameMode? Mode) _built;
    private long _checkAt;
    private DateTime _written;
    private readonly string _key = $"canvas:{Guid.NewGuid():N}";

    internal ManaUiCanvasComponent CopyTo(ManaSceneNode node) => new(node)
    {
        Layout = Layout, BindingSource = BindingSource, Visible = Visible, Space = Space,
        Width = Width, Height = Height, PixelWidth = PixelWidth, PixelHeight = PixelHeight,
        Billboard = Billboard, Unlit = Unlit
    };

    // Announced each world update: how the play host knows what is alive, without walking every node to find out.
    public override void UpdateComponent()
    {
        base.UpdateComponent();
        Context.World.NoteUiCanvas(this);
        if (Space != ManaCanvasSpace.World || !Visible || Layout.IsEmpty || Context.GameMode?.ManaUi?.Root is not { } host)
        {
            _built = default;
            _texture = null;
            _quad = null;
            return;
        }
        UpdateWorldCanvas(host);
    }

    private void UpdateWorldCanvas(UiRoot host)
    {
        var w = Math.Clamp(PixelWidth, 1, 4096);
        var h = Math.Clamp(PixelHeight, 1, 4096);
        var key = (Layout, w, h, host.Theme, BindingMode);
        var rebuild = _built != key;
        if (rebuild || (!Context.World.IsPlaying && Environment.TickCount64 >= _checkAt))
        {
            _checkAt = Environment.TickCount64 + 500;
            var file = ManaContentAssets.Resolve(Layout, UiMarkup.Extension);
            var written = file == null ? default : File.GetLastWriteTimeUtc(file);
            rebuild |= written != _written;
            _written = written;
        }
        if (rebuild)
        {
            _built = key;
            var layout = Build(host.Theme, BindingMode?.HudViewModel);
            foreach (var problem in layout.Problems)
            {
                ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"UI canvas '{Owner.Name}': {problem}");
            }
            BindingMode?.ConnectHudCanvas(layout);
            _texture = layout.Root == null ? null : new ManaUiTexture(new UiRoot(host.Fonts, host.Theme) { Content = layout.Root }, w, h);
            _quad = _texture == null ? null : Quad(_texture);
        }
        _texture?.Update();
    }

    // Render attachments start at the top row, unlike imported sprite pictures.
    private static ManaMeshCpuData Quad(ManaUiTexture texture) => new()
    {
        Positions = [new(-.5f, -.5f, 0), new(.5f, -.5f, 0), new(.5f, .5f, 0), new(-.5f, .5f, 0)],
        Normals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
        Colors = [Vector4.One, Vector4.One, Vector4.One, Vector4.One],
        TextureCoordinates0 = [new(0, 1), new(1, 1), new(1, 0), new(0, 0)],
        TextureCoordinates1 = [new(0, 1), new(1, 1), new(1, 0), new(0, 0)],
        Indexes = [0, 1, 2, 0, 2, 3],
        AlbedoDynamicTexture = texture
    };

    public void CollectRenderMeshInstances(List<ManaRenderMeshInstance> output, bool includeInEnvironmentCapture, byte postEffects)
    {
        if (!Visible || Space != ManaCanvasSpace.World || _quad == null || Width <= 0 || Height <= 0)
        {
            return;
        }
        var pose = Owner.WorldTransform;
        if (Billboard)
        {
            var camera = Context.World.MainCamera;
            var scale = new Vector3(
                Vector3.TransformNormal(Vector3.UnitX, pose).Length(),
                Vector3.TransformNormal(Vector3.UnitY, pose).Length(), 1);
            var direction = camera.Owner.Position - pose.Translation;
            var up = direction.X * direction.X + direction.Z * direction.Z < 1e-6f && MathF.Abs(direction.Y) > .01f
                ? Vector3.UnitZ : Vector3.UnitY;
            pose = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateBillboard(pose.Translation, camera.Owner.Position, up, -Vector3.UnitZ);
        }
        output.Add(new ManaRenderMeshInstance
        {
            Name = Owner.Name, InstanceKey = _key, MeshKey = _key, MeshVersion = (ulong)_texture!.Id,
            MeshData = _quad, WorldTransform = Matrix4x4.CreateScale(Width, Height, 1) * pose,
            OpacityMode = ManaOpacityMode.Cutout, Unlit = Unlit, PostEffects = postEffects,
            IncludeInEnvironmentCapture = includeInEnvironmentCapture && !Billboard
        });
    }

    /// <summary>Builds the layout; with only <paramref name="viewModelType"/> (the editor's preview) bindings show design-time values.</summary>
    public UiMarkupResult Build(UiTheme theme, object? viewModel = null, Type? viewModelType = null)
    {
        var file = ManaContentAssets.Resolve(Layout, UiMarkup.Extension);
        if (file == null)
        {
            var missing = new UiMarkupResult();
            missing.Problems.Add($"UI layout not found: {Layout.AssetPath}");
            return missing;
        }
        try
        {
            return UiMarkup.Load(File.ReadAllText(file), theme, viewModel, viewModelType);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var failed = new UiMarkupResult();
            failed.Problems.Add(exception.Message);
            return failed;
        }
    }
}
