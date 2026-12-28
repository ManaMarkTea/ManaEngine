using ManaCore.Graphics;

namespace Mana
{
    /// <summary>
    /// An extra camera, drawn into a rectangle of the window over the main picture: a picture-in-picture, a rear-view
    /// mirror, a debugging close-up, a split screen's other half. Add it to <see cref="ManaWorld.Views"/>; each is a whole
    /// scene render (shadows, lights, sky; no ambient occlusion and FXAA in place of SMAA), so keep them few and small.
    /// </summary>
    public sealed class ManaView
    {
        /// <summary>Where it is drawn: x, y, width and height as shares of the window, from its top left.</summary>
        public Vector4 Rect { get; set; } = new(0.7f, 0.05f, 0.25f, 0.25f);

        public Vector3 Position { get; set; }

        /// <summary>Pitch, yaw and roll in radians, in <see cref="ManaSceneNode.Rotation"/>'s convention.</summary>
        public Vector3 Rotation { get; set; }

        public float FieldOfViewDegrees { get; set; } = 55.0f;

        /// <summary>Clip planes; zero takes the main camera's.</summary>
        public float NearClipPlane { get; set; }
        public float FarClipPlane { get; set; }

        /// <summary>Matches camera-specific meshes. Zero shares the main camera's selection.</summary>
        public int ViewId { get; set; }

        public bool Visible { get; set; } = true;

        /// <summary>
        /// A flat colour (linear) in place of the sky past what the view draws -- for a short far clip inside a cave,
        /// where the sky would show through the cut-off rock. Null draws the sky.
        /// </summary>
        public Vector3? Background { get; set; }

        /// <summary>When set, the view takes its pose (and field of view) from this rig each frame, after the scene has moved.</summary>
        public IManaCameraRig? Rig { get; set; }

        /// <summary>Puts the view at <paramref name="eye"/> facing <paramref name="target"/>, level.</summary>
        public void LookAt(Vector3 eye, Vector3 target)
        {
            Position = eye;
            Rotation = RotationToward(target - eye);
        }

        /// <summary>The pitch and yaw that face along <paramref name="look"/>, as a camera rig gives them.</summary>
        public static Vector3 RotationToward(Vector3 look)
        {
            var flat = MathF.Sqrt(look.X * look.X + look.Z * look.Z);
            return new Vector3(MathF.Atan2(look.Y, flat), MathF.Atan2(-look.X, -look.Z), 0.0f);
        }

        /// <summary>Takes this frame's pose from the rig, if there is one.</summary>
        public void Evaluate(float deltaSeconds)
        {
            if (Rig == null)
            {
                return;
            }
            Rig.Evaluate(deltaSeconds);
            Position = Rig.CameraPosition;
            Rotation = Rig.CameraRotation;
            FieldOfViewDegrees = Rig.FieldOfView(FieldOfViewDegrees);
        }

        /// <summary>The camera to draw it with, for a window of <paramref name="windowWidth"/> by <paramref name="windowHeight"/>.</summary>
        public ManaCameraData CameraData(float windowWidth, float windowHeight, float mainNear, float mainFar)
        {
            var near = NearClipPlane;
            if (near <= 0.0f)
            {
                near = mainNear;
            }
            var far = FarClipPlane;
            if (far <= near)
            {
                far = mainFar;
            }
            var aspect = MathF.Max(windowWidth * Rect.Z, 1.0f) / MathF.Max(windowHeight * Rect.W, 1.0f);
            var turn = Matrix4x4.CreateFromYawPitchRoll(Rotation.Y, Rotation.X, Rotation.Z);
            var forward = Vector3.TransformNormal(-Vector3.UnitZ, turn);
            var up = Vector3.TransformNormal(Vector3.UnitY, turn);
            var fov = Math.Clamp(FieldOfViewDegrees, 1.0f, 170.0f) * MathF.PI / 180.0f;
            return new ManaCameraData(
                Matrix4x4.CreateLookTo(Position, forward, up),
                Matrix4x4.CreatePerspectiveFieldOfView(fov, aspect, near, far),
                Position, near, far) { ViewId = ViewId, Subject = Rig?.Subject };
        }
    }
}
