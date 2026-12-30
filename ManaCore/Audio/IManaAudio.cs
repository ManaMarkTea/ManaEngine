using System.Numerics;

namespace ManaCore.Audio;

public enum ManaAudioBus { Sfx, Music, Ui }

public sealed record ManaAudioPlayOptions
{
    public bool Loop { get; init; }
    /// <summary>Null means a non-positional sound. Positional clips must be mono.</summary>
    public Vector3? Position { get; init; }
    public float Volume { get; init; } = 1;
    public float Pitch { get; init; } = 1;
    public float ReferenceDistance { get; init; } = 1;
    /// <summary>Not heard from this far or further, unless <see cref="Rolloff"/> is 0. It fades out over the last quarter of the way.</summary>
    public float MaxDistance { get; init; } = 100;
    public float Rolloff { get; init; } = 1;
    public ManaAudioBus Bus { get; init; } = ManaAudioBus.Sfx;
}

/// <summary>One sound as it plays now.</summary>
/// <param name="Name">The clip's name.</param>
/// <param name="Position">Where it is in the world; null when it is everywhere.</param>
/// <param name="Distance">From the listener, metres; 0 when it is everywhere.</param>
/// <param name="Volume">What it was asked to play at.</param>
/// <param name="Loudness">What is heard, after distance and the volume settings.</param>
/// <param name="Seconds">How far through the clip it is, from its pitch and the clock.</param>
/// <param name="Duration">The clip's length in seconds, at a pitch of 1.</param>
public readonly record struct ManaPlayingSound(string Name, Vector3? Position, float Distance, float Volume, float Loudness, float Pitch,
    bool Loop, double Seconds, double Duration)
{
    /// <summary>How far through the clip, from 0 to 1.</summary>
    public float Progress => (float)Math.Clamp(Seconds / Math.Max(Duration, 1e-6), 0.0, 1.0);
}

public interface IManaAudioVoice : IDisposable
{
    bool IsPlaying { get; }
    float Volume { get; set; }
    float Pitch { get; set; }
    Vector3? Position { get; set; }
    void Stop();
}

public interface IManaAudio : IDisposable
{
    string OutputDeviceName { get; }
    bool IsAvailable { get; }
    bool IsUnlocked { get; }
    float MasterVolume { get; set; }
    Task<ManaAudioClip> LoadClipAsync(string path, CancellationToken cancellationToken = default);
    IManaAudioVoice Play(ManaAudioClip clip, ManaAudioPlayOptions? options = null);
    void SetBusVolume(ManaAudioBus bus, float volume);
    void SetListener(Vector3 position, Vector3 forward, Vector3 up);
    void Update();
    void StopAll();

    /// <summary>Every sound playing now, the loudest first.</summary>
    IReadOnlyList<ManaPlayingSound> Playing() => [];
}
