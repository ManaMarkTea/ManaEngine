using System.Buffers.Binary;

namespace ManaCore.Audio;

/// <summary>
/// The "Quite OK Audio" format (qoaformat.org): sound at a fifth of its PCM16 size, 3.2 bits a sample, that decodes with a
/// few integer sums and loops without a gap. The web build packs its WAVs with it (Tools/Audio/SoundPacker).
/// </summary>
public static class ManaQoa
{
    private const int SliceSamples = 20;
    private const int FrameSlices = 256;
    private const int FrameSamples = SliceSamples * FrameSlices;
    private const int HeaderBytes = 8;
    private const int StateBytes = 16;
    private const int MaxDecodedBytes = 64 * 1024 * 1024;

    // The format's own tables. A residual of -8 to 8, plus 8, gives the 3 bits stored for it.
    private static ReadOnlySpan<byte> Quantized => [7, 7, 7, 5, 5, 3, 3, 1, 0, 0, 2, 2, 4, 4, 6, 6, 6];
    private static ReadOnlySpan<int> Reciprocals => [65536, 9363, 3121, 1457, 781, 475, 311, 216, 156, 117, 90, 71, 57, 47, 39, 32];
    // Eight residuals for each of the 16 scale factors.
    private static ReadOnlySpan<int> Residuals =>
    [
        1, -1, 3, -3, 5, -5, 7, -7,
        5, -5, 18, -18, 32, -32, 49, -49,
        16, -16, 53, -53, 95, -95, 147, -147,
        34, -34, 113, -113, 203, -203, 315, -315,
        63, -63, 210, -210, 378, -378, 588, -588,
        104, -104, 345, -345, 621, -621, 966, -966,
        158, -158, 528, -528, 950, -950, 1477, -1477,
        228, -228, 760, -760, 1368, -1368, 2128, -2128,
        316, -316, 1053, -1053, 1895, -1895, 2947, -2947,
        422, -422, 1405, -1405, 2529, -2529, 3934, -3934,
        548, -548, 1828, -1828, 3290, -3290, 5117, -5117,
        696, -696, 2320, -2320, 4176, -4176, 6496, -6496,
        868, -868, 2893, -2893, 5207, -5207, 8099, -8099,
        1064, -1064, 3548, -3548, 6386, -6386, 9933, -9933,
        1286, -1286, 4288, -4288, 7718, -7718, 12005, -12005,
        1536, -1536, 5120, -5120, 9216, -9216, 14336, -14336
    ];

    /// <summary>Guesses each sample from the four before it, learning as it goes. Encoder and decoder step it alike.</summary>
    private struct Predictor
    {
        public int H0, H1, H2, H3;
        public int W0, W1, W2, W3;

        public readonly int Next => (W0 * H0 + W1 * H1 + W2 * H2 + W3 * H3) >> 13;

        /// <summary>How far the weights have run off, which the encoder steers away from.</summary>
        public readonly long Strain => Math.Max(0, (((long)W0 * W0 + (long)W1 * W1 + (long)W2 * W2 + (long)W3 * W3) >> 18) - 0x8ff);

        public void Learn(int sample, int residual)
        {
            var delta = residual >> 4;
            // The shift makes a mask of the sign: minus delta where that sample was negative.
            W0 += (delta ^ (H0 >> 31)) - (H0 >> 31);
            W1 += (delta ^ (H1 >> 31)) - (H1 >> 31);
            W2 += (delta ^ (H2 >> 31)) - (H2 >> 31);
            W3 += (delta ^ (H3 >> 31)) - (H3 >> 31);
            H0 = H1;
            H1 = H2;
            H2 = H3;
            H3 = sample;
        }

        public static Predictor Read(ReadOnlySpan<byte> bytes) => new()
        {
            H0 = BinaryPrimitives.ReadInt16BigEndian(bytes),
            H1 = BinaryPrimitives.ReadInt16BigEndian(bytes[2..]),
            H2 = BinaryPrimitives.ReadInt16BigEndian(bytes[4..]),
            H3 = BinaryPrimitives.ReadInt16BigEndian(bytes[6..]),
            W0 = BinaryPrimitives.ReadInt16BigEndian(bytes[8..]),
            W1 = BinaryPrimitives.ReadInt16BigEndian(bytes[10..]),
            W2 = BinaryPrimitives.ReadInt16BigEndian(bytes[12..]),
            W3 = BinaryPrimitives.ReadInt16BigEndian(bytes[14..])
        };

        /// <summary>Writes the state, and keeps the weights as a decoder will read them back.</summary>
        public void Write(Span<byte> bytes)
        {
            W0 = (short)W0;
            W1 = (short)W1;
            W2 = (short)W2;
            W3 = (short)W3;
            BinaryPrimitives.WriteInt16BigEndian(bytes, (short)H0);
            BinaryPrimitives.WriteInt16BigEndian(bytes[2..], (short)H1);
            BinaryPrimitives.WriteInt16BigEndian(bytes[4..], (short)H2);
            BinaryPrimitives.WriteInt16BigEndian(bytes[6..], (short)H3);
            BinaryPrimitives.WriteInt16BigEndian(bytes[8..], (short)W0);
            BinaryPrimitives.WriteInt16BigEndian(bytes[10..], (short)W1);
            BinaryPrimitives.WriteInt16BigEndian(bytes[12..], (short)W2);
            BinaryPrimitives.WriteInt16BigEndian(bytes[14..], (short)W3);
        }
    }

    public static bool IsQoa(ReadOnlySpan<byte> bytes) => bytes.Length >= HeaderBytes && bytes[..4].SequenceEqual("qoaf"u8);

    /// <summary>Reads a whole mono or stereo file. A damaged one throws.</summary>
    public static ManaAudioClip Decode(ReadOnlySpan<byte> bytes)
    {
        if (!IsQoa(bytes) || bytes.Length < 2 * HeaderBytes)
        {
            throw new InvalidDataException("Expected a QOA file.");
        }
        var frames = BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
        int channels = bytes[HeaderBytes];
        var rate = (int)(BinaryPrimitives.ReadUInt32BigEndian(bytes[HeaderBytes..]) & 0xffffff);
        if (channels is not (1 or 2) || rate < 8000 || rate > 192000)
        {
            throw new NotSupportedException("Supported QOA: mono/stereo, 8–192 kHz.");
        }
        // The size is checked against the file before anything is allocated for it.
        var slices = ((long)frames + SliceSamples - 1) / SliceSamples;
        if (frames == 0 || (long)frames * channels * 2 > MaxDecodedBytes || slices * channels * 8 > bytes.Length)
        {
            throw new InvalidDataException("Truncated QOA file, or clip exceeds 64 MiB.");
        }
        var pcm = new short[frames * channels];
        var at = HeaderBytes;
        for (var done = 0; done < frames; done += FrameSamples)
        {
            var count = (int)Math.Min(FrameSamples, frames - done);
            var size = FrameSize(channels, count);
            if (at + size > bytes.Length)
            {
                throw new InvalidDataException("Truncated QOA frame.");
            }
            var frame = bytes.Slice(at, size);
            if (BinaryPrimitives.ReadUInt64BigEndian(frame) != FrameHeader(channels, rate, count, size))
            {
                throw new InvalidDataException("Invalid QOA frame header.");
            }
            for (var channel = 0; channel < channels; channel++)
            {
                DecodeChannel(frame, pcm.AsSpan(done * channels, count * channels), channel, channels);
            }
            at += size;
        }
        return new ManaAudioClip(pcm, channels, rate);
    }

    private static void DecodeChannel(ReadOnlySpan<byte> frame, Span<short> pcm, int channel, int channels)
    {
        var predictor = Predictor.Read(frame[(HeaderBytes + channel * StateBytes)..]);
        var at = HeaderBytes + channels * StateBytes + channel * 8;
        for (var start = channel; start < pcm.Length; start += SliceSamples * channels)
        {
            var slice = BinaryPrimitives.ReadUInt64BigEndian(frame[at..]);
            var residuals = Residuals.Slice((int)(slice >> 60) * 8, 8);
            var end = Math.Min(start + SliceSamples * channels, pcm.Length);
            for (var i = start; i < end; i += channels)
            {
                var residual = residuals[(int)(slice >> 57) & 7];
                var sample = Math.Clamp(predictor.Next + residual, short.MinValue, short.MaxValue);
                pcm[i] = (short)sample;
                predictor.Learn(sample, residual);
                slice <<= 3;
            }
            at += 8 * channels;
        }
    }

    /// <summary>Packs a clip. Slow beside <see cref="Decode"/>, so it is done when building, not in a game.</summary>
    public static byte[] Encode(ManaAudioClip clip)
    {
        var channels = clip.Channels;
        var pcm = clip.Samples.Span;
        var frames = pcm.Length / channels;
        var bytes = new byte[HeaderBytes + Enumerable.Range(0, (frames + FrameSamples - 1) / FrameSamples)
            .Sum(frame => FrameSize(channels, Math.Min(FrameSamples, frames - frame * FrameSamples)))];
        "qoaf"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)frames);
        var predictors = new Predictor[channels];
        Array.Fill(predictors, new Predictor { W2 = -(1 << 13), W3 = 1 << 14 });
        var at = HeaderBytes;
        for (var done = 0; done < frames; done += FrameSamples)
        {
            var count = Math.Min(FrameSamples, frames - done);
            var size = FrameSize(channels, count);
            var frame = bytes.AsSpan(at, size);
            BinaryPrimitives.WriteUInt64BigEndian(frame, FrameHeader(channels, clip.SampleRate, count, size));
            for (var channel = 0; channel < channels; channel++)
            {
                EncodeChannel(frame, pcm.Slice(done * channels, count * channels), channel, channels, ref predictors[channel]);
            }
            at += size;
        }
        return bytes;
    }

    private static void EncodeChannel(Span<byte> frame, ReadOnlySpan<short> pcm, int channel, int channels, ref Predictor predictor)
    {
        predictor.Write(frame[(HeaderBytes + channel * StateBytes)..]);
        var at = HeaderBytes + channels * StateBytes + channel * 8;
        for (var start = channel; start < pcm.Length; start += SliceSamples * channels)
        {
            var end = Math.Min(start + SliceSamples * channels, pcm.Length);
            var best = long.MaxValue;
            var bestSlice = 0ul;
            var bestPredictor = predictor;
            for (var scale = 0; scale < 16; scale++)
            {
                var tried = predictor;
                var slice = (ulong)scale;
                var cost = 0L;
                var length = 0;
                for (var i = start; i < end && cost < best; i += channels)
                {
                    var next = tried.Next;
                    var code = Quantized[Math.Clamp(Divide(pcm[i] - next, scale), -8, 8) + 8];
                    var residual = Residuals[scale * 8 + code];
                    var sample = Math.Clamp(next + residual, short.MinValue, short.MaxValue);
                    long error = pcm[i] - sample;
                    var strain = tried.Strain;
                    cost += error * error + strain * strain;
                    tried.Learn(sample, residual);
                    slice = slice << 3 | code;
                    length++;
                }
                if (cost < best)
                {
                    best = cost;
                    bestSlice = slice << (SliceSamples - length) * 3;
                    bestPredictor = tried;
                }
            }
            predictor = bestPredictor;
            BinaryPrimitives.WriteUInt64BigEndian(frame[at..], bestSlice);
            at += 8 * channels;
        }
    }

    /// <summary>A residual over its scale factor, rounded, though never to zero unless it is zero.</summary>
    private static int Divide(int residual, int scale)
    {
        var rounded = (int)(((long)residual * Reciprocals[scale] + (1 << 15)) >> 16);
        return rounded + Math.Sign(residual) - Math.Sign(rounded);
    }

    private static int FrameSize(int channels, int count) =>
        HeaderBytes + channels * (StateBytes + 8 * ((count + SliceSamples - 1) / SliceSamples));

    private static ulong FrameHeader(int channels, int rate, int count, int size) =>
        (ulong)channels << 56 | (ulong)rate << 32 | (ulong)count << 16 | (uint)size;
}
