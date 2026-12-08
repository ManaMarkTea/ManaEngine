using System.Numerics;

namespace ManaCore.Graphics
{
    /// <summary>What the VR controllers hold down, as the keys and buttons a desktop player would press.</summary>
    [Flags]
    public enum ManaXrPress
    {
        None = 0,
        Forward = 1 << 0,
        Back = 1 << 1,
        Left = 1 << 2,
        Right = 1 << 3,
        Run = 1 << 4,
        Up = 1 << 5,
        Down = 1 << 6,
        Jump = 1 << 7,
        Fire = 1 << 8,
        Draw = 1 << 9,
        Menu = 1 << 10
    }

    /// <summary>
    /// The controllers as key presses, so every game plays in VR as it does on a keyboard. Left stick: walk the way the
    /// head faces (W/A/S/D against the game camera's heading), run when pushed all the way or clicked in. Right stick:
    /// snap turn sideways, up and down (E/Q) fore and aft. A or X: jump. Right trigger: fire (left mouse). Right grip:
    /// draw (F, the bow). Menu: Escape.
    /// </summary>
    public sealed class ManaXrControllerKeys
    {
        public const float SnapDegrees = 30.0f;
        private const float StickDeadZone = 0.3f;
        private const float DirectionShare = 0.38f;
        private bool _snapArmed = true;

        /// <param name="headYaw">The head's heading against the game camera's, radians (snap turn plus where the head
        /// looks in the headset's space).</param>
        /// <param name="snapTurn">Radians to turn the player by this frame (left positive), or 0.</param>
        public ManaXrPress Update(ManaXrController left, ManaXrController right, float headYaw, out float snapTurn)
        {
            var press = ManaXrPress.None;
            snapTurn = 0.0f;

            var stick = left.Thumbstick;
            var amount = stick.Length();
            if (amount > StickDeadZone)
            {
                // The stick's own angle, left positive like a heading, then turned by where the head faces.
                var angle = MathF.Atan2(-stick.X, stick.Y) + headYaw;
                var forward = MathF.Cos(angle);
                var leftward = MathF.Sin(angle);
                if (forward > DirectionShare)
                {
                    press |= ManaXrPress.Forward;
                }
                else if (forward < -DirectionShare)
                {
                    press |= ManaXrPress.Back;
                }
                if (leftward > DirectionShare)
                {
                    press |= ManaXrPress.Left;
                }
                else if (leftward < -DirectionShare)
                {
                    press |= ManaXrPress.Right;
                }
                if (amount > 0.9f)
                {
                    press |= ManaXrPress.Run;
                }
            }
            if (left.ThumbstickClick)
            {
                press |= ManaXrPress.Run;
            }

            var turn = right.Thumbstick;
            if (MathF.Abs(turn.X) < StickDeadZone)
            {
                _snapArmed = true;
            }
            else if (_snapArmed && MathF.Abs(turn.X) > 0.7f)
            {
                _snapArmed = false;
                snapTurn = -MathF.Sign(turn.X) * SnapDegrees * MathF.PI / 180.0f;
            }
            if (turn.Y > 0.7f)
            {
                press |= ManaXrPress.Up;
            }
            else if (turn.Y < -0.7f)
            {
                press |= ManaXrPress.Down;
            }

            if (right.Primary || left.Primary)
            {
                press |= ManaXrPress.Jump;
            }
            if (right.Trigger > 0.6f)
            {
                press |= ManaXrPress.Fire;
            }
            if (right.Squeeze > 0.6f)
            {
                press |= ManaXrPress.Draw;
            }
            if (left.Menu)
            {
                press |= ManaXrPress.Menu;
            }
            return press;
        }

        /// <summary>A heading, radians, left positive: 0 looks down -Z.</summary>
        public static float YawOf(Quaternion orientation)
        {
            var forward = Vector3.Transform(-Vector3.UnitZ, orientation);
            if (forward.X * forward.X + forward.Z * forward.Z < 1e-8f)
            {
                return 0.0f;
            }
            return MathF.Atan2(-forward.X, -forward.Z);
        }
    }
}
