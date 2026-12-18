using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Mana.Code.Networking
{
    /// <summary>Reads what <see cref="ManaNetWriter"/> wrote; running past the end throws <see cref="EndOfStreamException"/>.</summary>
    public sealed class ManaNetReader
    {
        private readonly byte[] _data;
        private readonly int _end;
        private int _offset;

        public ManaNetReader(byte[] data, int offset = 0, int count = -1)
        {
            _data = data;
            _offset = offset;
            if (count < 0)
            {
                count = data.Length - offset;
            }
            _end = offset + count;
        }

        public int Remaining => _end - _offset;

        public byte ReadByte() => Take(1)[0];

        public bool ReadBool() => ReadByte() != 0;

        public ushort ReadUShort() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

        public int ReadInt() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

        public uint ReadUInt() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

        public long ReadLong() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));

        public float ReadFloat()
        {
            var value = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
            if (!float.IsFinite(value))
            {
                throw new InvalidDataException("Non-finite net float.");
            }
            return value;
        }

        public double ReadDouble()
        {
            var value = BinaryPrimitives.ReadDoubleLittleEndian(Take(8));
            if (!double.IsFinite(value))
            {
                throw new InvalidDataException("Non-finite net double.");
            }
            return value;
        }

        public Quaternion ReadQuaternion() => new(ReadVector3(), ReadFloat());

        public Vector2 ReadVector2() => new(ReadFloat(), ReadFloat());

        public Vector3 ReadVector3() => new(ReadFloat(), ReadFloat(), ReadFloat());

        public float ReadUnit() => unchecked((sbyte)ReadByte()) / 127.0f;

        public string ReadString()
        {
            var count = ReadUShort();
            return Encoding.UTF8.GetString(Take(count));
        }

        /// <summary>The rest of the message, copied.</summary>
        public byte[] ReadRest() => Take(Remaining).ToArray();

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count > Remaining)
            {
                throw new EndOfStreamException($"Net message ends {count - Remaining} bytes short.");
            }
            var span = _data.AsSpan(_offset, count);
            _offset += count;
            return span;
        }
    }
}
