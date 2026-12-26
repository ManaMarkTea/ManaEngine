using global::Android.Content;
using global::Android.Hardware;
using global::Android.Runtime;
using global::Android.Views;
using Mana.Code.Input;

namespace ManaEditor.Android;

/// <summary>The phone's tilt into <see cref="ManaTouchInput.Gravity"/>, turned with the screen when it rotates.</summary>
public sealed class AndroidTilt : Java.Lang.Object, ISensorEventListener
{
    private readonly SensorManager? _sensors;
    private readonly Sensor? _gravity;
    private readonly IWindowManager? _windows;

    public AndroidTilt(Context context)
    {
        _sensors = context.GetSystemService(Context.SensorService) as SensorManager;
        _gravity = _sensors?.GetDefaultSensor(SensorType.Gravity) ?? _sensors?.GetDefaultSensor(SensorType.Accelerometer);
        _windows = context.GetSystemService(Context.WindowService).JavaCast<IWindowManager>();
    }

    public void Start()
    {
        if (_gravity != null)
        {
            _sensors?.RegisterListener(this, _gravity, SensorDelay.Game);
        }
    }

    public void Stop() => _sensors?.UnregisterListener(this);

    public void OnAccuracyChanged(Sensor? sensor, [GeneratedEnum] SensorStatus accuracy)
    {
    }

    public void OnSensorChanged(SensorEvent? e)
    {
        if (e?.Values is not { Count: >= 3 } v)
        {
            return;
        }
        // Android reports the push back up (lying face up: +z); the engine wants the pull down, in the screen's frame.
        var x = -v[0];
        var y = -v[1];
        var z = -v[2];
        switch (_windows?.DefaultDisplay?.Rotation)
        {
            case SurfaceOrientation.Rotation90:
                (x, y) = (-y, x);
                break;
            case SurfaceOrientation.Rotation180:
                (x, y) = (-x, -y);
                break;
            case SurfaceOrientation.Rotation270:
                (x, y) = (y, -x);
                break;
        }
        var length = MathF.Sqrt(x * x + y * y + z * z);
        if (length > 0.1f)
        {
            ManaTouchInput.Shared.Gravity = new System.Numerics.Vector3(x, y, z) / length;
        }
    }
}
