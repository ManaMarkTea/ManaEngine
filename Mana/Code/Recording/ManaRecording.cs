using System.IO.Compression;
using System.Numerics;
using Mana.Code.Networking;

namespace Mana.Code.Recording
{
    /// <summary>
    /// Anything's states over time, to play back at any moment: a racing ghost, a replay, a kill camera. Add states as they
    /// happen, <see cref="Sample"/> between them later, and <see cref="Pack"/> them small enough to keep or send.
    /// </summary>
    /// <param name="blend">Between two states, by the share of the way from the first.</param>
    /// <param name="cut">Whether the second state is a jump from the first (a reset, a teleport), to cut to rather than blend.</param>
    public sealed class ManaRecording<T>(Func<T, T, float, T> blend, Func<T, T, bool>? cut = null)
    {
        /// <summary>A packed recording claiming more than this many bytes of states is refused.</summary>
        public const int MaxBytes = 32 * 1024 * 1024;
        private const byte Version = 1;

        private readonly List<(float Time, T State)> _frames = new();

        public int Count => _frames.Count;

        public float Duration
        {
            get
            {
                if (_frames.Count == 0)
                {
                    return 0.0f;
                }
                return _frames[^1].Time;
            }
        }

        public IReadOnlyList<(float Time, T State)> Frames => _frames;

        public void Clear() => _frames.Clear();

        /// <summary>Adds a state; one no later than the last is dropped.</summary>
        public void Add(float seconds, T state)
        {
            if (_frames.Count == 0 || seconds > _frames[^1].Time)
            {
                _frames.Add((seconds, state));
            }
        }

        /// <summary>The state at a moment; before the first or after the last, that one. False when nothing was recorded.</summary>
        public bool Sample(float seconds, out T state)
        {
            state = default!;
            if (_frames.Count == 0)
            {
                return false;
            }
            var next = IndexAfter(seconds);
            if (next == 0)
            {
                state = _frames[0].State;
                return true;
            }
            var a = _frames[next - 1];
            if (next == _frames.Count)
            {
                state = a.State;
                return true;
            }
            var b = _frames[next];
            if (cut?.Invoke(a.State, b.State) == true)
            {
                state = a.State;
                return true;
            }
            state = blend(a.State, b.State, (seconds - a.Time) / (b.Time - a.Time));
            return true;
        }

        // The first frame later than the moment, or the count.
        private int IndexAfter(float seconds)
        {
            var low = 0;
            var high = _frames.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_frames[middle].Time > seconds)
                {
                    high = middle;
                }
                else
                {
                    low = middle + 1;
                }
            }
            return low;
        }

        /// <summary>
        /// The recording as bytes. <paramref name="write"/> must write the same number of bytes for every state; whole
        /// numbers (centimetres rather than metres) pack several times smaller than floats.
        /// </summary>
        public byte[] Pack(Action<ManaNetWriter, T> write)
        {
            var rows = new ManaNetWriter(_frames.Count * 48 + 16);
            var size = 0;
            foreach (var (time, state) in _frames)
            {
                var start = rows.Length;
                rows.WriteUInt((uint)MathF.Round(time * 1000.0f));
                write(rows, state);
                if (size == 0)
                {
                    size = rows.Length - start;
                }
                else if (rows.Length - start != size)
                {
                    throw new InvalidOperationException("Every recorded state must be the same number of bytes.");
                }
            }
            // Each byte as its change since the frame before, all the first bytes together, then all the second: a steady
            // drive becomes long runs of nearly the same value, which deflate well.
            var columns = new byte[rows.Length];
            var source = rows.Written;
            var at = 0;
            for (var column = 0; column < size; column++)
            {
                byte before = 0;
                for (var row = 0; row < _frames.Count; row++)
                {
                    var value = source[row * size + column];
                    columns[at++] = unchecked((byte)(value - before));
                    before = value;
                }
            }
            using var output = new MemoryStream();
            var header = new ManaNetWriter(16);
            header.WriteByte(Version);
            header.WriteInt(_frames.Count);
            header.WriteInt(size);
            output.Write(header.Written);
            using (var deflate = new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                deflate.Write(columns);
            }
            return output.ToArray();
        }

        /// <summary>Replaces what is here with a packed recording. Throws <see cref="InvalidDataException"/> on a damaged one, leaving this empty.</summary>
        public void Unpack(byte[] packed, Func<ManaNetReader, T> read, int maxBytes = MaxBytes)
        {
            _frames.Clear();
            try
            {
                var header = new ManaNetReader(packed);
                if (header.ReadByte() != Version)
                {
                    throw new InvalidDataException("A recording from another version.");
                }
                var count = header.ReadInt();
                var size = header.ReadInt();
                if (count < 0 || size < 0 || (long)count * size > maxBytes || (count > 0 && size < 4))
                {
                    throw new InvalidDataException("A damaged recording.");
                }
                var columns = new byte[count * size];
                using (var inflate = new DeflateStream(new MemoryStream(packed, packed.Length - header.Remaining, header.Remaining), CompressionMode.Decompress))
                {
                    inflate.ReadExactly(columns);
                }
                var rows = new byte[columns.Length];
                var at = 0;
                for (var column = 0; column < size; column++)
                {
                    byte before = 0;
                    for (var row = 0; row < count; row++)
                    {
                        before = unchecked((byte)(before + columns[at++]));
                        rows[row * size + column] = before;
                    }
                }
                for (var row = 0; row < count; row++)
                {
                    var reader = new ManaNetReader(rows, row * size, size);
                    var time = reader.ReadUInt() / 1000.0f;
                    Add(time, read(reader));
                }
            }
            catch (EndOfStreamException error)
            {
                _frames.Clear();
                throw new InvalidDataException("A recording cut short.", error);
            }
            catch (InvalidDataException)
            {
                _frames.Clear();
                throw;
            }
        }
    }
}
