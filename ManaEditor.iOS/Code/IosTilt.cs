using CoreMotion;
using Mana.Code.Input;

namespace ManaEditor.iOS;

/// <summary>The phone's tilt into <see cref="ManaTouchInput.Gravity"/>, for modes that steer by it.</summary>
public sealed class IosTilt : IDisposable
{
    private readonly CMMotionManager _motion = new();

    public void Start()
    {
        if (!_motion.DeviceMotionAvailable || _motion.DeviceMotionActive)
        {
            return;
        }
        _motion.DeviceMotionUpdateInterval = 1.0 / 60.0;
        // CoreMotion's gravity is already in the device frame (x right, y to the top, z out of the screen), in g.
        _motion.StartDeviceMotionUpdates(NSOperationQueue.MainQueue, (motion, error) =>
        {
            if (motion?.Gravity is { } g)
            {
                ManaTouchInput.Shared.Gravity = new System.Numerics.Vector3((float)g.X, (float)g.Y, (float)g.Z);
            }
        });
    }

    public void Stop()
    {
        if (_motion.DeviceMotionActive)
        {
            _motion.StopDeviceMotionUpdates();
        }
    }

    public void Dispose()
    {
        Stop();
        _motion.Dispose();
    }
}
