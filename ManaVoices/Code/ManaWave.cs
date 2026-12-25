using System.Text;

namespace ManaVoices
{
    /// <summary>Mono audio for the voices: reading a WAV (PCM 8/16/24/32 or float, any channels, mixed down),
    /// resampling and writing 16-bit with a note in its INFO chunk that the speech is synthesized.</summary>
    public static class ManaWave
    {
        public static (float[] Samples, int Rate) Read(string path)
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "RIFF")
            {
                throw new InvalidDataException($"{path} is not a WAV file.");
            }
            reader.ReadInt32();
            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "WAVE")
            {
                throw new InvalidDataException($"{path} is not a WAV file.");
            }
            int format = 0, channels = 0, rate = 0, bits = 0;
            byte[]? data = null;
            while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
            {
                var id = Encoding.ASCII.GetString(reader.ReadBytes(4));
                var size = reader.ReadInt32();
                var next = reader.BaseStream.Position + size + (size & 1);
                if (id == "fmt ")
                {
                    format = reader.ReadInt16();
                    channels = reader.ReadInt16();
                    rate = reader.ReadInt32();
                    reader.ReadInt32();
                    reader.ReadInt16();
                    bits = reader.ReadInt16();
                    if (format == 0xFFFE && size >= 26)
                    {
                        reader.ReadInt16();
                        reader.ReadInt16();
                        reader.ReadInt32();
                        format = reader.ReadInt16();
                    }
                }
                else if (id == "data")
                {
                    data = reader.ReadBytes((int)Math.Min(size, reader.BaseStream.Length - reader.BaseStream.Position));
                }
                reader.BaseStream.Position = Math.Min(next, reader.BaseStream.Length);
            }
            if (data == null || channels <= 0 || bits <= 0)
            {
                throw new InvalidDataException($"{path} has no audio in it.");
            }
            var width = bits / 8;
            var frames = data.Length / (width * channels);
            var samples = new float[frames];
            for (var frame = 0; frame < frames; frame++)
            {
                var sum = 0.0f;
                for (var channel = 0; channel < channels; channel++)
                {
                    sum += Sample(data, (frame * channels + channel) * width, format, bits);
                }
                samples[frame] = sum / channels;
            }
            return (samples, rate);
        }

        private static float Sample(byte[] data, int at, int format, int bits)
        {
            if (format == 3 && bits == 32)
            {
                return BitConverter.ToSingle(data, at);
            }
            switch (bits)
            {
                case 8:
                    return (data[at] - 128) / 128.0f;
                case 16:
                    return BitConverter.ToInt16(data, at) / 32768.0f;
                case 24:
                    return ((data[at] << 8 | data[at + 1] << 16 | data[at + 2] << 24) >> 8) / 8388608.0f;
                case 32:
                    return BitConverter.ToInt32(data, at) / 2147483648.0f;
                default:
                    throw new InvalidDataException($"{bits}-bit audio is not supported.");
            }
        }

        /// <summary>Windowed-sinc resampling (Blackman, 16 zero crossings each side, low-passed when going down).</summary>
        public static float[] Resample(float[] samples, int from, int to)
        {
            if (from == to || samples.Length == 0)
            {
                return samples;
            }
            var ratio = (double)to / from;
            var cutoff = Math.Min(1.0, ratio);
            const int zeros = 16;
            var half = zeros / cutoff;
            var output = new float[(int)Math.Round(samples.Length * ratio)];
            Parallel.For(0, output.Length, i =>
            {
                var centre = i / ratio;
                var first = (int)Math.Ceiling(centre - half);
                var last = (int)Math.Floor(centre + half);
                double sum = 0;
                for (var j = Math.Max(0, first); j <= Math.Min(samples.Length - 1, last); j++)
                {
                    var x = (j - centre) * cutoff;
                    var sinc = 1.0;
                    if (Math.Abs(x) > 1e-9)
                    {
                        sinc = Math.Sin(Math.PI * x) / (Math.PI * x);
                    }
                    var w = (j - centre) / half;
                    var window = 0.42 + 0.5 * Math.Cos(Math.PI * w) + 0.08 * Math.Cos(2 * Math.PI * w);
                    sum += samples[j] * sinc * window * cutoff;
                }
                output[i] = (float)sum;
            });
            return output;
        }

        public static void Write(string path, float[] samples, int rate, string? comment = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var info = Array.Empty<byte>();
            if (comment != null)
            {
                // LIST/INFO ICMT: a plain note any audio tool shows.
                var text = Encoding.ASCII.GetBytes(comment + "\0");
                var padded = text.Length + (text.Length & 1);
                using var chunk = new MemoryStream();
                using var w = new BinaryWriter(chunk);
                w.Write(Encoding.ASCII.GetBytes("LIST"));
                w.Write(4 + 8 + padded);
                w.Write(Encoding.ASCII.GetBytes("INFO"));
                w.Write(Encoding.ASCII.GetBytes("ICMT"));
                w.Write(text.Length);
                w.Write(text);
                if ((text.Length & 1) == 1)
                {
                    w.Write((byte)0);
                }
                w.Flush();
                info = chunk.ToArray();
            }
            using var writer = new BinaryWriter(File.Create(path));
            var dataBytes = samples.Length * 2;
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + info.Length + dataBytes);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(rate);
            writer.Write(rate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(info);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataBytes);
            foreach (var sample in samples)
            {
                writer.Write((short)Math.Round(Math.Clamp(sample, -1.0f, 1.0f) * 32767));
            }
        }
    }
}
