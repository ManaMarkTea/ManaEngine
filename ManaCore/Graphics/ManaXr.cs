using System.Numerics;

namespace ManaCore.Graphics
{
    public enum ManaXrStatus
    {
        /// <summary>Not asked for.</summary>
        Off,

        /// <summary>The session is made; the headset has not started taking frames (asleep, not worn, Link off).</summary>
        Waiting,

        /// <summary>Drawing to the headset; the window mirrors it.</summary>
        Running,

        /// <summary>Asked for, but it could not start (<see cref="ManaXr.Message"/> says why); asking again retries.</summary>
        Unavailable
    }

    /// <summary>
    /// One VR controller as the headset last saw it, in world space (the headset's play space placed on the game's
    /// camera). The renderer fills it once a headset frame; game code may read it directly or rely on the key presses
    /// it is mapped to (ManaXrControllerKeys).
    /// </summary>
    public sealed class ManaXrController
    {
        /// <summary>Held and tracked: the poses below mean something.</summary>
        public bool Tracked { get; set; }

        /// <summary>Where the hand holds it (its handle), and where it points from: its tip, -Z forward.</summary>
        public Vector3 GripPosition { get; set; }
        public Quaternion GripOrientation { get; set; } = Quaternion.Identity;
        public Vector3 AimPosition { get; set; }
        public Quaternion AimOrientation { get; set; } = Quaternion.Identity;

        public Vector3 AimDirection => Vector3.Transform(-Vector3.UnitZ, AimOrientation);

        /// <summary>x right, y forward, each -1..1.</summary>
        public Vector2 Thumbstick { get; set; }
        public float Trigger { get; set; }
        public float Squeeze { get; set; }

        /// <summary>A (right) or X (left); B or Y; the stick pressed in; the menu button (left only on Touch).</summary>
        public bool Primary { get; set; }
        public bool Secondary { get; set; }
        public bool ThumbstickClick { get; set; }
        public bool Menu { get; set; }

        private float _hapticAmplitude;
        private float _hapticSeconds;

        /// <summary>A buzz, 0..1 for <paramref name="seconds"/>: sent on the next headset frame.</summary>
        public void Vibrate(float amplitude, float seconds)
        {
            _hapticAmplitude = Math.Clamp(amplitude, 0.0f, 1.0f);
            _hapticSeconds = Math.Max(seconds, 0.0f);
        }

        /// <summary>The buzz asked for since the last call, if any (the session's to send).</summary>
        public bool TakeVibration(out float amplitude, out float seconds)
        {
            amplitude = _hapticAmplitude;
            seconds = _hapticSeconds;
            _hapticAmplitude = 0.0f;
            _hapticSeconds = 0.0f;
            return amplitude > 0.0f && seconds > 0.0f;
        }

        public void Clear()
        {
            Tracked = false;
            Thumbstick = Vector2.Zero;
            Trigger = 0.0f;
            Squeeze = 0.0f;
            Primary = false;
            Secondary = false;
            ThumbstickClick = false;
            Menu = false;
        }
    }

    /// <summary>A tracked bare hand: its joints (OpenXR's 26, palm first) in world space, with their radii.</summary>
    public sealed class ManaXrHand
    {
        public const int JointCount = 26;

        public bool Tracked { get; set; }
        public Vector3[] JointPositions { get; } = new Vector3[JointCount];
        public float[] JointRadii { get; } = new float[JointCount];
        public bool[] JointValid { get; } = new bool[JointCount];
    }

    /// <summary>
    /// PC VR switched on and off while the app runs: the View menu, the <c>vr</c> script command and <c>--vr</c> set
    /// <see cref="Requested"/>; the renderer starts or ends the OpenXR session at its next frame and reports back here.
    /// </summary>
    public static class ManaXr
    {
        private static bool _requested;

        public static bool Requested
        {
            get { return _requested; }
            set
            {
                _requested = value;
                if (value && Status == ManaXrStatus.Unavailable)
                {
                    Status = ManaXrStatus.Off;
                }
            }
        }

        public static ManaXrStatus Status { get; set; }

        public static string Message { get; set; } = "";

        /// <summary>This build can drive a headset at all: the renderer's wgpu-native has the VR exports (Windows).</summary>
        public static bool Supported { get; set; }

        public static ManaXrController LeftController { get; } = new();
        public static ManaXrController RightController { get; } = new();
        public static ManaXrHand LeftHand { get; } = new();
        public static ManaXrHand RightHand { get; } = new();

        /// <summary>The runtime tracks bare hands (XR_EXT_hand_tracking), drawn when the controllers are put down.</summary>
        public static bool HandTrackingAvailable { get; set; }

        /// <summary>
        /// Radians the player has turned with the right stick (snap turn): added to the camera's heading, so the world
        /// turns round them without the game's camera moving.
        /// </summary>
        public static float TurnYaw { get; set; }

        /// <summary>The controllers' sticks and buttons press keys and mouse buttons (see ManaXrControllerKeys).</summary>
        public static bool ControllersPressKeys { get; set; } = true;

        /// <summary>Draw the controllers and their aim rays (and tracked hands) in the headset.</summary>
        public static bool ShowControllers { get; set; } = true;

        /// <summary>
        /// Show the window's UI (the HUD, menus, the editor's panels) on a panel in front of the player, pointed at with
        /// the right controller's ray and clicked with its trigger. The left controller's Y button toggles it.
        /// </summary>
        public static bool ShowPanel { get; set; } = true;
    }
}
