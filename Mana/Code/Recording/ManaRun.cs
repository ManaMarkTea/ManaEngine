using System.Security.Cryptography;
using System.Text;
using Mana.Code.Networking;

namespace Mana.Code.Recording
{
    /// <summary>
    /// One finished attempt at something timed: who, how long, and the recording to play it back. Runs on the same
    /// <see cref="Board"/> are ranked together. The engine keeps and sends them; what <see cref="Data"/> holds is the game's.
    /// </summary>
    public sealed record ManaRun
    {
        public const int MaxDataBytes = 512 * 1024;
        public const int MaxNameLength = 24;
        public const int MaxTagLength = 64;
        public const int MaxSplits = 256;
        public const float MaxSeconds = 6 * 3600.0f;
        private const uint Magic = 0x4E55524D;
        private const byte Version = 1;

        /// <summary>What was attempted: letters, digits, hyphens and underscores, up to 64.</summary>
        public string Board { get; init; } = "";

        /// <summary>Who ran it: <see cref="PlayerKey"/> of their secret. Only on its way to the server is it the secret itself.</summary>
        public string Player { get; init; } = "";

        public string Name { get; init; } = "";

        public float Seconds { get; init; }

        /// <summary>When it finished, in seconds since 1970.</summary>
        public long When { get; init; }

        /// <summary>The game's own note, such as the car driven.</summary>
        public string Tag { get; init; } = "";

        public float[] Splits { get; init; } = [];

        /// <summary>The recording; empty in a list of runs, which is fetched without them.</summary>
        public byte[] Data { get; init; } = [];

        /// <summary>Set by <see cref="Identified"/>: the same run has the same id here and on the server.</summary>
        public string Id { get; init; } = "";

        /// <summary>What others may see of a player's secret: enough to tell players apart, not to pose as one.</summary>
        public static string PlayerKey(string secret) => Hex(SHA256.HashData(Encoding.UTF8.GetBytes("mana-player:" + secret)));

        /// <summary>A board name for a game's own, longer description of what is being timed.</summary>
        public static string BoardKey(string game, string description) => $"{game}-{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(description)))}";

        /// <summary>The game a board was named for by <see cref="BoardKey"/>.</summary>
        public static string GameOf(string board) => board.Split('-')[0];

        public static bool IsBoard(string? board) => board is { Length: > 0 and <= 64 } && board.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

        public static bool IsId(string? id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigitLower);

        /// <summary>With its id worked out from everything in it.</summary>
        public ManaRun Identified()
        {
            var writer = new ManaNetWriter(Data.Length + 256);
            Write(writer);
            return this with { Id = Hex(SHA256.HashData(writer.Written)) };
        }

        /// <summary>Without its recording, as lists hold it.</summary>
        public ManaRun Summary() => this with { Data = [] };

        public byte[] ToBytes()
        {
            var writer = new ManaNetWriter(Data.Length + 256);
            Write(writer);
            return writer.ToArray();
        }

        public void Write(ManaNetWriter writer)
        {
            writer.WriteUInt(Magic);
            writer.WriteByte(Version);
            writer.WriteString(Board);
            writer.WriteString(Player);
            writer.WriteString(Name);
            writer.WriteFloat(Seconds);
            writer.WriteLong(When);
            writer.WriteString(Tag);
            writer.WriteUShort((ushort)Splits.Length);
            foreach (var split in Splits)
            {
                writer.WriteFloat(split);
            }
            writer.WriteInt(Data.Length);
            writer.WriteBytes(Data);
        }

        /// <summary>Reads and checks a run. Throws <see cref="InvalidDataException"/> for anything damaged or out of bounds.</summary>
        public static ManaRun Read(ManaNetReader reader)
        {
            try
            {
                if (reader.ReadUInt() != Magic || reader.ReadByte() != Version)
                {
                    throw new InvalidDataException("Not a run this version can read.");
                }
                var board = reader.ReadString();
                var player = reader.ReadString();
                var name = Clean(reader.ReadString(), MaxNameLength);
                var seconds = reader.ReadFloat();
                var when = reader.ReadLong();
                var tag = Clean(reader.ReadString(), MaxTagLength);
                var splits = new float[reader.ReadUShort()];
                if (!IsBoard(board) || player.Length is 0 or > 64 || seconds is <= 0.0f or > MaxSeconds || splits.Length > MaxSplits)
                {
                    throw new InvalidDataException("A run with values out of bounds.");
                }
                for (var i = 0; i < splits.Length; i++)
                {
                    splits[i] = reader.ReadFloat();
                }
                var length = reader.ReadInt();
                if (length < 0 || length > MaxDataBytes || length > reader.Remaining)
                {
                    throw new InvalidDataException("A run with too much data.");
                }
                var data = new byte[length];
                for (var i = 0; i < length; i++)
                {
                    data[i] = reader.ReadByte();
                }
                return new ManaRun { Board = board, Player = player, Name = name, Seconds = seconds, When = when, Tag = tag, Splits = splits, Data = data };
            }
            catch (EndOfStreamException error)
            {
                throw new InvalidDataException("A run cut short.", error);
            }
        }

        /// <summary>A list of runs without their recordings, each with its id.</summary>
        public static byte[] WriteList(IReadOnlyList<ManaRun> runs)
        {
            var writer = new ManaNetWriter(runs.Count * 200 + 16);
            writer.WriteInt(runs.Count);
            foreach (var run in runs)
            {
                writer.WriteString(run.Id);
                run.Summary().Write(writer);
            }
            return writer.ToArray();
        }

        public static List<ManaRun> ReadList(byte[] bytes)
        {
            var reader = new ManaNetReader(bytes);
            var runs = new List<ManaRun>();
            try
            {
                var count = reader.ReadInt();
                for (var i = 0; i < count; i++)
                {
                    var id = reader.ReadString();
                    if (!IsId(id))
                    {
                        throw new InvalidDataException("A run without an id.");
                    }
                    runs.Add(Read(reader) with { Id = id });
                }
            }
            catch (EndOfStreamException error)
            {
                throw new InvalidDataException("A list of runs cut short.", error);
            }
            return runs;
        }

        /// <summary>Printable, trimmed and no longer than <paramref name="length"/>: names come from strangers.</summary>
        public static string Clean(string text, int length)
        {
            var kept = new string(text.Where(c => !char.IsControl(c) && !char.IsSurrogate(c)).ToArray()).Trim();
            return kept[..Math.Min(kept.Length, length)];
        }

        private static string Hex(byte[] hash) => Convert.ToHexStringLower(hash.AsSpan(0, 16));
    }
}
