using System.ComponentModel;
using Mana.Code.Nodes;
using Mana.Code.Shapes;
using ManaCore.Graphics;

namespace Mana.Code.Components;

/// <summary>Local XY liquid that falls along -Y and collides with physics shapes crossing the plane.</summary>
[DisplayName("Fluid 2D")]
public sealed class ManaFluid2DComponent : ManaComponent
{
    public const string ScriptType = "Fluid2D";
    private const float StepSeconds = 1f / 120f;
    private const int PixelsPerCell = 3;
    private const int MaxCellsPerAxis = 160;

    /// <summary>Simulation rectangle in local units, measured up and right from the node.</summary>
    [Category("Simulation")]
    public Vector2 Size { get; set; } = new(12f, 8f);

    /// <summary>Target cell size in local units. Very large domains use coarser cells to stay within the grid limit.</summary>
    [Category("Simulation")]
    public float CellSize { get; set; } = 0.125f;

    [Category("Simulation")]
    public float Speed { get; set; } = 1f;

    [Category("Simulation")]
    public bool PreviewInEditor { get; set; } = true;

    /// <summary>Let liquid leaving the simulation rectangle drain away.</summary>
    [Category("Simulation")]
    public bool DrainAtEdges { get; set; }

    /// <summary>Bottom-left of the source, relative to the node.</summary>
    [Category("Source")]
    public Vector2 SourceOffset { get; set; } = new(2f, 5f);

    [Category("Source")]
    public Vector2 SourceSize { get; set; } = new(1.5f, 1f);

    [Category("Source")]
    public bool StartFilled { get; set; } = true;

    /// <summary>Optional starting waterline above the bottom of the domain, in local units.</summary>
    [Category("Source")]
    public float InitialFillHeight { get; set; }

    /// <summary>Area of liquid added per simulated second, in square local units. Zero gives a single pour.</summary>
    [Category("Source")]
    public float SourceRate { get; set; }

    [Category("Appearance")]
    public Vector4 Color { get; set; } = new(0.075f, 0.51f, 0.82f, 0.94f);

    private readonly ManaDrawingNode _drawing;
    private readonly Action _tick;
    private (Vector2 Size, int Columns, int Rows) _layout;
    private (Vector2 Offset, Vector2 Size, bool Filled, float Waterline) _source;
    private ManaFluidGrid? _grid;
    private ManaFluidObstacles? _obstacles;
    private ManaDynamicTexture? _texture;
    private MeshRendererComponent? _renderer;
    private Vector4 _drawnColor;
    private float _carry;
    private bool _restart = true;
    private bool _hasLiquid;

    public ManaFluid2DComponent(ManaSceneNode owner) : base(owner)
    {
        Name = "Fluid 2D";
        _drawing = new ManaDrawingNode(owner, Name);
        _tick = Tick;
    }

    public override void UpdateComponent() => Context.World.PostUpdateFutures.Add(_tick);

    private void Tick()
    {
        // The scene walk has finished syncing moving colliders, including those listed after this node.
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

    public override void BeginPlay() => Restart();
    public override void EndPlay() => Restart();

    /// <summary>Refill the source and start again on the next update.</summary>
    public void Restart() => _restart = true;

    public override void OnRemoved()
    {
        _drawing.Clear();
        _grid = null;
        _obstacles = null;
        _texture = null;
        _renderer = null;
    }

    /// <summary>The fraction of a cell occupied by liquid at a point in the node's XY plane.</summary>
    public float FillAt(Vector2 localPoint)
    {
        if (_grid == null || !float.IsFinite(localPoint.X) || !float.IsFinite(localPoint.Y) || localPoint.X < 0f || localPoint.Y < 0f
            || localPoint.X >= _layout.Size.X || localPoint.Y >= _layout.Size.Y)
        {
            return 0f;
        }
        var x = Math.Min(_grid.Columns - 1, (int)(localPoint.X * _grid.Columns / _layout.Size.X));
        var y = Math.Min(_grid.Rows - 1, (int)(localPoint.Y * _grid.Rows / _layout.Size.Y));
        return _grid.Fill(y * _grid.Columns + x);
    }

    /// <summary>Advances the liquid using the current poses of the level's colliders.</summary>
    public void Advance(float elapsed)
    {
        if (!Matrix4x4.Invert(Owner.WorldTransform, out var worldToLocal))
        {
            return;
        }
        var size = new Vector2(Clamp(Size.X, 0.05f, 1000f), Clamp(Size.Y, 0.05f, 1000f));
        var cell = Math.Max(Clamp(CellSize, 0.025f, 1000f), Math.Max(size.X, size.Y) / MaxCellsPerAxis);
        var columns = Math.Clamp((int)MathF.Ceiling(size.X / cell), 1, MaxCellsPerAxis);
        var rows = Math.Clamp((int)MathF.Ceiling(size.Y / cell), 1, MaxCellsPerAxis);
        var layout = (size, columns, rows);
        if (_grid == null || _layout != layout)
        {
            _layout = layout;
            _grid = new ManaFluidGrid(columns, rows);
            _obstacles = new ManaFluidObstacles(_grid);
            _drawing.Clear();
            _renderer = null;
            _texture = null;
            Restart();
        }
        var grid = _grid;
        var scaleX = columns / size.X;
        var scaleY = rows / size.Y;
        var changed = false;
        if (Context.Physics is { } physics)
        {
            changed = _obstacles?.Refresh(physics, worldToLocal * Matrix4x4.CreateScale(scaleX, scaleY, 1f)) == true;
        }

        var source = (SourceOffset, SourceSize, StartFilled, Waterline: Clamp(InitialFillHeight, 0f, size.Y));
        var x0 = CellEdge(source.SourceOffset.X * scaleX, columns, false);
        var y0 = CellEdge(source.SourceOffset.Y * scaleY, rows, false);
        var x1 = CellEdge((source.SourceOffset.X + source.SourceSize.X) * scaleX, columns, true);
        var y1 = CellEdge((source.SourceOffset.Y + source.SourceSize.Y) * scaleY, rows, true);
        var sourceCells = Math.Max(0, x1 - x0) * Math.Max(0, y1 - y0);
        if (source.SourceSize.X <= 0f || source.SourceSize.Y <= 0f)
        {
            sourceCells = 0;
        }
        if (_restart || source != _source)
        {
            _source = source;
            _restart = false;
            _carry = 0f;
            _hasLiquid = false;
            grid.Clear();
            var waterline = source.Waterline * scaleY;
            for (var row = 0; row < rows && row < waterline; row++)
            {
                _hasLiquid |= Pour(grid, 0, row, columns, row + 1, Math.Min(1f, waterline - row));
            }
            if (StartFilled && sourceCells > 0)
            {
                _hasLiquid |= Pour(grid, x0, y0, x1, y1, 1f);
            }
            changed = true;
        }

        _carry = Math.Min(12 * StepSeconds, _carry + Clamp(elapsed, 0f, 0.1f) * Clamp(Speed, 0f, 4f));
        var rate = 0f;
        if (sourceCells > 0)
        {
            rate = Clamp(SourceRate, 0f, 10000f) * StepSeconds * scaleX * scaleY / sourceCells;
        }
        while (_carry >= StepSeconds)
        {
            if (rate > 0f)
            {
                var poured = Pour(grid, x0, y0, x1, y1, rate);
                _hasLiquid |= poured;
                changed |= poured;
            }
            if (_hasLiquid)
            {
                changed |= grid.Step(DrainAtEdges);
            }
            _carry -= StepSeconds;
        }

        if (_renderer == null && Context.GraphicsDevice != null)
        {
            BuildDrawing();
            changed = true;
        }
        if (_texture is { } texture && (changed || Color != _drawnColor))
        {
            DrawLiquid(grid, texture);
        }
    }

    private static int CellEdge(float value, int limit, bool ceiling)
    {
        value = Clamp(value, 0f, limit);
        if (ceiling)
        {
            return (int)MathF.Ceiling(value);
        }
        return (int)value;
    }

    private static float Clamp(float value, float min, float max)
    {
        if (!float.IsFinite(value))
        {
            return min;
        }
        return Math.Clamp(value, min, max);
    }

    private static bool Pour(ManaFluidGrid grid, int x0, int y0, int x1, int y1, float amount)
    {
        var changed = false;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                changed |= grid.Add(y * grid.Columns + x, amount);
            }
        }
        return changed;
    }

    private void BuildDrawing()
    {
        var texture = new ManaDynamicTexture(_layout.Columns * PixelsPerCell, _layout.Rows * PixelsPerCell);
        _texture = texture;
        var mesh = new ManaSpriteMesh(Context, texture, Name, _layout.Size, Vector2.Zero, Vector4.One, false, lift: 0.01f);
        var material = mesh.Materials[0];
        material.Unlit = true;
        material.OpacityMode = ManaOpacityMode.Blend;
        // Keep linear sampling within the texture's edge texels, including when liquid meets a domain boundary.
        material.UvOffset = new Vector2(0.5f / texture.Width, 0.5f / texture.Height);
        material.UvScale = Vector2.One - material.UvOffset * 2f;
        _renderer = _drawing.Add(mesh);
    }

    private void DrawLiquid(ManaFluidGrid grid, ManaDynamicTexture texture)
    {
        _drawnColor = Color;
        var color = Vector4.Clamp(Color, Vector4.Zero, Vector4.One);
        var red = ToByte(color.X * 0.77f);
        var green = ToByte(color.Y * 0.88f);
        var blue = ToByte(color.Z);
        var rimRed = ToByte(color.X * 0.77f + 0.36f);
        var rimGreen = ToByte(color.Y * 0.88f + 0.36f);
        var rimBlue = ToByte(color.Z + 0.36f);
        lock (texture.Sync)
        {
            var pixels = texture.Pixels;
            Array.Clear(pixels);
            for (var row = 0; row < grid.Rows; row++)
            {
                for (var column = 0; column < grid.Columns; column++)
                {
                    var cell = row * grid.Columns + column;
                    var fill = grid.Fill(cell);
                    if (fill < 0.003f)
                    {
                        continue;
                    }
                    var over = row + 1 < grid.Rows && grid.Fill(cell + grid.Columns) > 0.02f;
                    var below = cell - grid.Columns;
                    var falling = row > 0 && !grid.Solid(below) && grid.Volume(below) < 0.85f;
                    var left = fill;
                    var right = fill;
                    if (column > 0 && !grid.Solid(cell - 1))
                    {
                        left = (fill + grid.Fill(cell - 1)) * 0.5f;
                    }
                    if (column + 1 < grid.Columns && !grid.Solid(cell + 1))
                    {
                        right = (fill + grid.Fill(cell + 1)) * 0.5f;
                    }

                    for (var x = 0; x < PixelsPerCell; x++)
                    {
                        var height = x switch { 0 => left, PixelsPerCell - 1 => right, _ => fill };
                        var opacity = color.W;
                        if (falling && fill < 0.85f)
                        {
                            // A lightly filled falling cell is a thin stream spanning the cell vertically.
                            opacity *= MathF.Sqrt(height);
                            height = 1f;
                        }
                        else if (over && fill > 0.6f)
                        {
                            height = 1f;
                        }
                        for (var y = 0; y < PixelsPerCell; y++)
                        {
                            var coverage = Math.Clamp(height * PixelsPerCell - y, 0f, 1f);
                            var index = ((row * PixelsPerCell + y) * texture.Width + column * PixelsPerCell + x) * 4;
                            if (!falling && !over && fill > 0.1f && y + 1 >= height * PixelsPerCell)
                            {
                                pixels[index] = rimRed;
                                pixels[index + 1] = rimGreen;
                                pixels[index + 2] = rimBlue;
                            }
                            else
                            {
                                pixels[index] = red;
                                pixels[index + 1] = green;
                                pixels[index + 2] = blue;
                            }
                            pixels[index + 3] = ToByte(opacity * coverage);
                        }
                    }
                }
            }
        }
        texture.Publish();
    }

    private static byte ToByte(float value) => (byte)(Clamp(value, 0f, 1f) * 255f + 0.5f);
}
