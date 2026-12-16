using global::Android.OS;
using Mana.Code.Input;

namespace ManaEditor.Android;

/// <summary>The phone's vibration motor behind <see cref="ManaRumble"/>: a tick for a tap, stronger clicks for the rest.</summary>
public sealed class AndroidHaptics : IManaHaptics
{
    private readonly Vibrator? _vibrator;

    private AndroidHaptics(Vibrator? vibrator)
    {
        _vibrator = vibrator;
    }

    public static void Install(global::Android.Content.Context context)
    {
        var manager = context.GetSystemService(global::Android.Content.Context.VibratorManagerService) as VibratorManager;
        ManaRumble.Haptics = new AndroidHaptics(manager?.DefaultVibrator);
    }

    public void Play(ManaRumbleStrength strength)
    {
        if (_vibrator == null || !_vibrator.HasVibrator)
        {
            return;
        }
        var effect = VibrationEffect.EffectClick;
        switch (strength)
        {
            case ManaRumbleStrength.Tap:
                effect = VibrationEffect.EffectTick;
                break;
            case ManaRumbleStrength.Light:
                effect = VibrationEffect.EffectClick;
                break;
            default:
                effect = VibrationEffect.EffectHeavyClick;
                break;
        }
        _vibrator.Vibrate(VibrationEffect.CreatePredefined(effect));
    }
}
