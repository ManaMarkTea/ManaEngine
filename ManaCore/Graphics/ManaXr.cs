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
    }
}
