using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Mana.Code.Networking
{
    /// <summary>Little-endian binary message builder; reuse one per sender, <see cref="Clear"/> between messages.</summary>
    public sealed class ManaNetWriter
    {
        private byte[] _buffer;

        public ManaNetWriter(int capacity = 256)
        {
            _buffer = new byte[Math.Max(16, capacity)];
        }

        public int Length { get; private set; }

        public ReadOnlySpan<byte> Written => _buffer.AsSpan(0, Length);

        public void Clear() => Length = 0;

        public byte[] ToArray() => Written.ToArray();

        public void WriteByte(byte value) => Take(1)[0] = value;

        public void WriteBool(bool value) => WriteByte(value ? (byte)1 : (byte)0);

        public void WriteUShort(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Take(2), value);

        public void WriteInt(int value) => BinaryPrimitives.WriteInt32LittleEndian(Take(4), value);

        public void WriteUInt(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Take(4), value);

        public void WriteLong(long value) => BinaryPrimitives.WriteInt64LittleEndian(Take(8), value);

        public void WriteFloat(float value) => BinaryPrimitives.WriteSingleLittleEndian(Take(4), value);

        public void WriteDouble(double value) => BinaryPrimitives.WriteDoubleLittleEndian(Take(8), value);

        public void WriteQuaternion(Quaternion value)
        {
            WriteVector3(new Vector3(value.X, value.Y, value.Z));
            WriteFloat(value.W);
        }

        public void WriteVector2(Vector2 value)
        {
            WriteFloat(value.X);
            WriteFloat(value.Y);
        }

        public void WriteVector3(Vector3 value)
        {
            WriteFloat(value.X);
            WriteFloat(value.Y);
            WriteFloat(value.Z);
        }

        /// <summary>A value in -1..1 as one signed byte (steering, pedals): plenty for what is only drawn.</summary>
        public void WriteUnit(float value) => WriteByte(unchecked((byte)(sbyte)MathF.Round(Math.Clamp(value, -1.0f, 1.0f) * 127.0f)));

        /// <summary>UTF-8 with a ushort byte count.</summary>
        public void WriteString(string? value)
        {
            value ??= "";
            var count = Encoding.UTF8.GetByteCount(value);
            if (count > ushort.MaxValue)
            {
                throw new ArgumentException("String too long for a net message.", nameof(value));
            }
            WriteUShort((ushort)count);
            Encoding.UTF8.GetBytes(value, Take(count));
        }

        public void WriteBytes(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Take(bytes.Length));

        private Span<byte> Take(int count)
        {
            if (Length + count > _buffer.Length)
            {
                Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, Length + count));
            }
            var span = _buffer.AsSpan(Length, count);
            Length += count;
            return span;
        }
    }
}
