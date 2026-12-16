using System.Numerics;
using global::Android.Media;
using ManaAudio;
using ManaCore.Audio;

namespace ManaEditor.Android;

/// <summary>
/// Sound on Android: the voices mixed here in software, 48 kHz stereo floats, into one low-latency AudioTrack fed by
/// a thread of its own. Pitch resamples the clip; positional sound is worked out as OpenAL would (inverse-distance
/// falloff from the listener, panned by which side of it the sound is on), as the iPhone's backend does.
/// </summary>
public sealed class AndroidAudioBackend : IManaAudioBackend
{
    private const int Rate = 48000;
    private const int Block = 256;

    private sealed class Voice
    {
        public required ManaAudioClip Clip { get; init; }
        public required ManaAudioPlayOptions Options { get; init; }
        public double Cursor;
        public float Gain;
        public float Pitch = 1;
        public Vector3? Position;
        public float Left = 1;
        public float Right = 1;
        public volatile bool Finished;
    }

    private readonly object _lock = new();
    private readonly Dictionary<int, Voice> _voices = new();
    private readonly AudioTrack? _track;
    private readonly Thread? _thread;
    private volatile bool _running;
    private int _nextVoice = 1;
    private Vector3 _listener;
    private Vector3 _listenerRight = Vector3.UnitX;

    public static void Install() => ManaAudioFactory.PlatformBackend = () => new AndroidAudioBackend();

    public AndroidAudioBackend()
    {
        try
        {
            var minimum = AudioTrack.GetMinBufferSize(Rate, ChannelOut.Stereo, Encoding.PcmFloat);
            _track = new AudioTrack.Builder()
                .SetAudioAttributes(new AudioAttributes.Builder().SetUsage(AudioUsageKind.Game)!.SetContentType(AudioContentType.Sonification)!.Build()!)!
                .SetAudioFormat(new AudioFormat.Builder().SetSampleRate(Rate)!.SetChannelMask(ChannelOut.Stereo)!.SetEncoding(Encoding.PcmFloat)!.Build()!)!
                .SetBufferSizeInBytes(Math.Max(minimum, Block * 2 * 4 * 4))!
                .SetPerformanceMode(AudioTrackPerformanceMode.LowLatency)!
                .Build();
            _track.Play();
            _running = true;
            _thread = new Thread(Mix) { IsBackground = true, Name = "Mana audio", Priority = ThreadPriority.Highest };
            _thread.Start();
        }
        catch (Exception ex)
        {
            AndroidLog.Trace($"The audio track did not start: {ex.Message}");
            _track = null;
        }
    }

    public string OutputDeviceName => "Android AudioTrack";
    public bool IsAvailable => _running;
    public bool IsUnlocked => _running;

    public int Play(ManaAudioClip clip, ManaAudioPlayOptions options)
    {
        if (!_running || clip.Samples.Length == 0)
        {
            return 0;
        }
        var voice = new Voice { Clip = clip, Options = options };
        lock (_lock)
        {
            var id = _nextVoice++;
            Apply(voice, options.Volume, options.Pitch, options.Position);
            _voices[id] = voice;
            return id;
        }
    }

    public bool IsPlaying(int voice)
    {
        lock (_lock)
        {
            return _voices.TryGetValue(voice, out var playing) && !playing.Finished;
        }
    }

    public void Configure(int voice, float gain, float pitch, Vector3? position)
    {
        lock (_lock)
        {
            if (_voices.TryGetValue(voice, out var playing))
            {
                Apply(playing, gain, pitch, position);
            }
        }
    }

    public void Stop(int voice)
    {
        lock (_lock)
        {
            _voices.Remove(voice);
        }
    }

    public void SetListener(Vector3 position, Vector3 forward, Vector3 up)
    {
        lock (_lock)
        {
            _listener = position;
            var right = Vector3.Cross(forward, up);
            _listenerRight = Vector3.UnitX;
            if (right.LengthSquared() > 1e-6f)
            {
                _listenerRight = Vector3.Normalize(right);
            }
            foreach (var voice in _voices.Values)
            {
                if (voice.Position != null)
                {
                    Apply(voice, voice.Gain, voice.Pitch, voice.Position);
                }
            }
        }
    }

    // Under the lock: the gains the mixer reads.
    private void Apply(Voice voice, float gain, float pitch, Vector3? position)
    {
        voice.Gain = gain;
        voice.Pitch = Math.Clamp(pitch, 0.25f, 4.0f);
        voice.Position = position;
        if (position is not { } at)
        {
            voice.Left = gain;
            voice.Right = gain;
            return;
        }
        var options = voice.Options;
        var distance = Math.Clamp(Vector3.Distance(at, _listener), options.ReferenceDistance, MathF.Max(options.ReferenceDistance, options.MaxDistance));
        var falloff = options.ReferenceDistance / (options.ReferenceDistance + options.Rolloff * (distance - options.ReferenceDistance));
        var pan = 0.0f;
        var toward = at - _listener;
        if (toward.LengthSquared() > 1e-4f)
        {
            pan = Math.Clamp(Vector3.Dot(Vector3.Normalize(toward), _listenerRight), -1.0f, 1.0f) * 0.8f;
        }
        // Equal-power pan.
        var angle = (pan + 1) * MathF.PI / 4;
        voice.Left = gain * falloff * MathF.Cos(angle) * MathF.Sqrt(2);
        voice.Right = gain * falloff * MathF.Sin(angle) * MathF.Sqrt(2);
    }

    private void Mix()
    {
        var buffer = new float[Block * 2];
        while (_running && _track != null)
        {
            Array.Clear(buffer);
            lock (_lock)
            {
                foreach (var (id, voice) in _voices)
                {
                    if (voice.Finished)
                    {
                        continue;
                    }
                    MixVoice(voice, buffer);
                }
            }
            for (var i = 0; i < buffer.Length; i++)
            {
                // A soft clip, so many voices at once crunch less than they would hard-clipped.
                var x = buffer[i];
                buffer[i] = x / (1 + MathF.Abs(x) * 0.25f);
            }
            // Blocks until the track has room: this paces the thread.
            _track.Write(buffer, 0, buffer.Length, WriteMode.Blocking);
        }
    }

    private static void MixVoice(Voice voice, float[] buffer)
    {
        var samples = voice.Clip.Samples.Span;
        var channels = voice.Clip.Channels;
        var frames = samples.Length / channels;
        var step = voice.Pitch * voice.Clip.SampleRate / (double)Rate;
        var left = voice.Left / 32768.0f;
        var right = voice.Right / 32768.0f;
        var cursor = voice.Cursor;
        for (var i = 0; i < Block; i++)
        {
            if (cursor >= frames)
            {
                if (!voice.Options.Loop)
                {
                    voice.Finished = true;
                    break;
                }
                cursor -= frames;
            }
            var index = (int)cursor;
            var fraction = (float)(cursor - index);
            var next = index + 1;
            if (next >= frames)
            {
                next = 0;
                if (!voice.Options.Loop)
                {
                    next = index;
                }
            }
            if (channels == 1)
            {
                var value = samples[index] + (samples[next] - samples[index]) * fraction;
                buffer[i * 2] += value * left;
                buffer[i * 2 + 1] += value * right;
            }
            else
            {
                var l = samples[index * channels] + (samples[next * channels] - samples[index * channels]) * fraction;
                var r = samples[index * channels + 1] + (samples[next * channels + 1] - samples[index * channels + 1]) * fraction;
                buffer[i * 2] += l * left;
                buffer[i * 2 + 1] += r * right;
            }
            cursor += step;
        }
        voice.Cursor = cursor;
    }

    public void Dispose()
    {
        _running = false;
        _thread?.Join(500);
        _track?.Stop();
        _track?.Release();
    }
}
