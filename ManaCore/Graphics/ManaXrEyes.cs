using System.Numerics;

namespace ManaCore.Graphics
{
    /// <summary>One eye as an OpenXR runtime reports it: its pose in the headset's local space and its four half-angles
    /// (radians; left and down negative).</summary>
    public readonly record struct ManaXrEyeView(
        Quaternion Orientation,
        Vector3 Position,
        float AngleLeft,
        float AngleRight,
        float AngleUp,
        float AngleDown);

    /// <summary>
    /// Turns the headset's eyes into cameras for the scene: its local space sits on the game's camera, turned by that
    /// camera's heading only -- the head does the looking up and down, and tilting it never tilts the world.
    /// </summary>
    public static class ManaXrEyes
    {
        /// <summary>The camera's heading about +Y, radians (0 looks down -Z).</summary>
        public static float Yaw(in ManaCameraData camera)
        {
            if (!Matrix4x4.Invert(camera.View, out var world))
            {
                return 0.0f;
            }
            var forwardX = -world.M31;
            var forwardZ = -world.M33;
            if (forwardX * forwardX + forwardZ * forwardZ < 1e-10f)
            {
                return 0.0f;
            }
            return MathF.Atan2(-forwardX, -forwardZ);
        }

        public static ManaCameraData EyeCamera(in ManaCameraData camera, float yaw, ManaXrEyeView eye)
        {
            var heading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            var orientation = Quaternion.Normalize(heading * eye.Orientation);
            // The eye's offset from the camera, kept apart from the camera's place so planet-sized coordinates lose nothing.
            var offset = Vector3.Transform(eye.Position, heading);
            var position = camera.Position + offset;
            var view = Matrix4x4.CreateTranslation(-position) * Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(orientation));
            var result = camera with
            {
                View = view,
                Projection = Projection(eye, camera.NearClipPlane, camera.FarClipPlane),
                Position = position
            };
            if (camera.PrecisePosition is { } precise)
            {
                result = result with { PrecisePosition = precise + new ManaPosition(offset) };
            }
            return result;
        }

        /// <summary>An off-centre perspective in the engine's convention (right-handed, depth 0..1), infinite far allowed.</summary>
        public static Matrix4x4 Projection(ManaXrEyeView eye, float near, float far)
        {
            var left = MathF.Tan(eye.AngleLeft) * near;
            var right = MathF.Tan(eye.AngleRight) * near;
            var down = MathF.Tan(eye.AngleDown) * near;
            var up = MathF.Tan(eye.AngleUp) * near;
            var depth = -1.0f;
            var depthOffset = -near;
            if (float.IsFinite(far))
            {
                depth = far / (near - far);
                depthOffset = near * far / (near - far);
            }
            return new Matrix4x4(
                2.0f * near / (right - left), 0.0f, 0.0f, 0.0f,
                0.0f, 2.0f * near / (up - down), 0.0f, 0.0f,
                (left + right) / (right - left), (up + down) / (up - down), depth, -1.0f,
                0.0f, 0.0f, depthOffset, 0.0f);
        }
    }
}
