using Mana.Code.Models;
using Mana.Code.Nodes;

namespace Mana.Code.Components;

/// <summary>Normalized channels relative to an authored face. Positive gaze looks toward local +X.</summary>
public readonly record struct ManaFacePose(float Open = 0, float Round = 0, float Blink = 0,
    float Brow = 0, float Gaze = 0, float Nod = 0, float Tilt = 0);

/// <summary>Bind once at rest. Only the mouth is required. Apply default to restore the authored pose.</summary>
public sealed class ManaFaceRig
{
    private readonly List<Action<ManaFacePose>> _parts = [];

    /// <summary>Binds to an actor's face parts.</summary>
    /// <param name="actor">The character, with a Mouth node and whatever else of the face it has.</param>
    /// <param name="moveHead">Without it nod and tilt are ignored and the head is left to whatever else poses it.</param>
    public ManaFaceRig(ManaSceneNode actor, bool moveHead = true)
    {
        var mouth = ManaPrefabs.Find(actor, "Mouth")
            ?? throw new ArgumentException($"{actor.Name} needs a Mouth node.", nameof(actor));
        var scale = mouth.Scale;
        _parts.Add(p => mouth.Scale = scale * new Vector3(1 - 0.55f * p.Round, 1 + 5 * p.Open, 1));

        foreach (var side in new[] { "Left", "Right" })
        {
            if (ManaPrefabs.Find(actor, side + " Eye") is { } eye)
            {
                var size = eye.Scale;
                _parts.Add(p => eye.Scale = size with { Y = size.Y * (1 - 0.96f * p.Blink) });
            }
            if (ManaPrefabs.Find(actor, side + " Pupil") is { } pupil)
            {
                var home = pupil.Position;
                _parts.Add(p => pupil.Position = home + Vector3.UnitX * (0.035f * p.Gaze));
            }
            if (ManaPrefabs.Find(actor, side + " Brow") is { } brow)
            {
                var home = brow.Position;
                var rotation = brow.Rotation;
                var sign = MathF.Sign(home.X);
                _parts.Add(p =>
                {
                    brow.Position = home + Vector3.UnitY * (0.045f * p.Brow);
                    brow.Rotation = rotation - Vector3.UnitZ * (sign * 0.25f * p.Brow);
                });
            }
        }
        if (moveHead && ManaPrefabs.Find(actor, "Head") is { } head)
        {
            var home = head.Rotation;
            _parts.Add(p => head.Rotation = home + new Vector3(0.18f * p.Nod, 0, 0.16f * p.Tilt));
        }
    }

    public void Apply(ManaFacePose pose)
    {
        static float Signed(float value) => Math.Clamp(value, -1, 1);
        var bounded = new ManaFacePose(Math.Clamp(pose.Open, 0, 1), Math.Clamp(pose.Round, 0, 1),
            Math.Clamp(pose.Blink, 0, 1), Signed(pose.Brow), Signed(pose.Gaze), Signed(pose.Nod), Signed(pose.Tilt));
        foreach (var apply in _parts)
        {
            apply(bounded);
        }
    }
}
