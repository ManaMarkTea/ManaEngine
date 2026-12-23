using Mana.Code.Components;
using Mana.Code.Nodes;

namespace ManaEditor.Code.Gameplay.Course;

/// <summary>Visuals only, attached to the start marker so they have no body, camera or trigger listener.</summary>
internal sealed class RemoteSprite : IDisposable
{
    private readonly ManaPlatformer2DComponent _settings;
    private readonly BowComponent? _bow;
    private readonly byte _id;
    private readonly ManaSpriteSheetComponent _sprite;
    private readonly ManaSpriteSheetComponent? _weapon;
    private double _fired;

    public Vector3 Position { get; private set; }
    public string Animation => _sprite.Animation;
    public bool Present { get; set; }

    public RemoteSprite(ManaPlatformer2DComponent settings, BowComponent? bow, byte id)
    {
        _settings = settings;
        _bow = bow;
        _id = id;
        _sprite = Make("Teammate");
        _sprite.Sheet = settings.Sheet;
        _sprite.PixelArt = settings.PixelArt;
        _sprite.Unlit = settings.Unlit;
        _sprite.Tint = new Vector4(0.65f, 0.88f, 1, 1);
        if (bow != null)
        {
            _weapon = Make("Teammate bow");
            _weapon.Sheet = bow.BowSheet;
            _weapon.Animation = "";
            _weapon.Unlit = true;
        }
    }

    private ManaSpriteSheetComponent Make(string name)
    {
        var marker = _settings.Owner;
        var node = new ManaSceneNode(marker.Context, Matrix4x4.Identity) { Name = name, IsEditorTransient = true };
        var sprite = new ManaSpriteSheetComponent(node);
        node.Components.Add(sprite);
        marker.AddChild(node);
        return sprite;
    }

    public void Update(CoursePlayer player, Vector2 feet, double now)
    {
        Present = true;
        var marker = _settings.Owner;
        if (!Matrix4x4.Invert(marker.WorldTransform, out var inverse))
        {
            return;
        }
        var plane = marker.Context.World.GameState.Player?.PlaneZ ?? marker.WorldTransform.Translation.Z;
        Position = new Vector3(feet, plane - 0.07f - _id * 0.002f);
        var right = (player.Pose & CoursePlayer.Right) != 0;
        var grounded = (player.Pose & CoursePlayer.Grounded) != 0;
        var moving = (player.Pose & CoursePlayer.Moving) != 0;
        _sprite.Owner.LocalTransform = Matrix4x4.CreateTranslation(Position) * inverse;
        _sprite.Animation = _settings.AnimationFor(grounded, moving ? 1 : 0);
        _sprite.FlipX = right != _settings.SheetFacesRight;
        if (_bow == null || _weapon == null)
        {
            return;
        }
        _weapon.Owner.LocalTransform = _bow.RemoteBow(Position, right, (player.Pose & CoursePlayer.AimUp) != 0) * inverse;
        _weapon.FlipX = !right;
        _weapon.Frame = (player.Pose >> 4) & 3;
        if (player.Fired > _fired && player.Fired <= now + 1)
        {
            _fired = player.Fired;
            if (now - _fired < 0.75)
            {
                _bow.RemoteShot(_id, new Vector3(player.ArrowTip, plane + 0.1f), new Vector3(player.ArrowVelocity, 0));
            }
        }
    }

    public void Dispose()
    {
        _bow?.RemoveShots(_id);
        Remove(_sprite);
        if (_weapon != null)
        {
            Remove(_weapon);
        }
    }

    private static void Remove(ManaSpriteSheetComponent sprite)
    {
        sprite.OnRemoved();
        sprite.Owner.Parent?.RemoveChild(sprite.Owner);
    }
}
