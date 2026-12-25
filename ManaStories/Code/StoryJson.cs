using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ManaStories
{
    /// <summary>Reading a story's loose JSON the way the format allows: numbers or not, keys there or not.</summary>
    public static class StoryJson
    {
        public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

        public static JsonNode? Get(this JsonNode? node, string key)
        {
            if (node is JsonObject obj && obj.TryGetPropertyValue(key, out var value))
            {
                return value;
            }
            return null;
        }

        public static bool Has(this JsonNode? node, string key) => node is JsonObject obj && obj.ContainsKey(key);

        public static bool IsNumber(JsonNode? node)
        {
            return node is JsonValue value && value.GetValueKind() == JsonValueKind.Number;
        }

        public static double Num(JsonNode? node, double fallback = 0)
        {
            if (node is JsonValue value)
            {
                if (value.GetValueKind() == JsonValueKind.Number)
                {
                    // Parsed numbers read as anything; ones made in code (an int volume) only as their own type.
                    if (value.TryGetValue<double>(out var d))
                    {
                        return d;
                    }
                    if (value.TryGetValue<long>(out var l))
                    {
                        return l;
                    }
                    if (value.TryGetValue<int>(out var i))
                    {
                        return i;
                    }
                    if (value.TryGetValue<float>(out var f))
                    {
                        return f;
                    }
                    if (value.TryGetValue<decimal>(out var m))
                    {
                        return (double)m;
                    }
                    return double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);
                }
                if (value.GetValueKind() == JsonValueKind.String
                    && double.TryParse(value.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                {
                    return parsed;
                }
                if (value.GetValueKind() == JsonValueKind.True)
                {
                    return 1;
                }
                if (value.GetValueKind() == JsonValueKind.False)
                {
                    return 0;
                }
            }
            return fallback;
        }

        public static string? Str(JsonNode? node)
        {
            if (node is JsonValue value && value.GetValueKind() == JsonValueKind.String)
            {
                return value.GetValue<string>();
            }
            return null;
        }

        /// <summary>Python's truth: missing, null, false, 0, "" and empty lists or objects are false.</summary>
        public static bool Truthy(JsonNode? node)
        {
            switch (node)
            {
                case null:
                    return false;
                case JsonArray array:
                    return array.Count > 0;
                case JsonObject obj:
                    return obj.Count > 0;
                case JsonValue value:
                    switch (value.GetValueKind())
                    {
                        case JsonValueKind.False:
                        case JsonValueKind.Null:
                            return false;
                        case JsonValueKind.Number:
                            return Num(value) != 0;
                        case JsonValueKind.String:
                            return value.GetValue<string>().Length > 0;
                        default:
                            return true;
                    }
                default:
                    return true;
            }
        }

        public static bool IsFalse(JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.False;

        public static bool IsPoint(JsonNode? node, int size = 3)
        {
            return node is JsonArray array && array.Count == size && array.All(IsNumber);
        }

        public static double[] Point(JsonNode? node)
        {
            if (node is not JsonArray array)
            {
                return [];
            }
            return array.Select(v => Num(v)).ToArray();
        }

        public static JsonArray Array(IEnumerable<double> values) => new(values.Select(v => (JsonNode?)v).ToArray());

        public static IEnumerable<JsonObject> Objects(JsonNode? node)
        {
            if (node is JsonArray array)
            {
                foreach (var item in array)
                {
                    if (item is JsonObject obj)
                    {
                        yield return obj;
                    }
                }
            }
        }

        public static JsonObject Clone(JsonObject obj) => (JsonObject)obj.DeepClone();

        /// <summary>[[seconds, value], ...] eased point to point (smoothstep), holding the ends.</summary>
        public static double SampleKeys(JsonArray points, double time)
        {
            var first = (JsonArray)points[0]!;
            if (time <= Num(first[0]))
            {
                return Num(first[1]);
            }
            for (var i = 0; i + 1 < points.Count; i++)
            {
                var a = (JsonArray)points[i]!;
                var b = (JsonArray)points[i + 1]!;
                var start = Num(a[0]);
                var end = Num(b[0]);
                if (time <= end)
                {
                    var t = (time - start) / (end - start);
                    return Math.Round(Num(a[1]) + (Num(b[1]) - Num(a[1])) * t * t * (3 - 2 * t), 4);
                }
            }
            return Num(((JsonArray)points[^1]!)[1]);
        }

        public static double Smooth(double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            return t * t * (3 - 2 * t);
        }

        /// <summary>Python's round(x): halves to even.</summary>
        public static int RoundInt(double value) => (int)Math.Round(value, MidpointRounding.ToEven);

        public static double Round(double value, int digits) => Math.Round(value, digits, MidpointRounding.ToEven);

        /// <summary>A number as ffmpeg reads it, invariant.</summary>
        public static string F(double value, int digits)
        {
            return value.ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        public static string F(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Python's random.Random (Mersenne Twister, seeded from an int as CPython seeds it), so idle life, blinks and the
    /// camera's sway come out the same as the stories filmed before the compiler moved to C#.
    /// </summary>
    public sealed class StoryRandom
    {
        private const int N = 624;
        private const int M = 397;
        private readonly uint[] _mt = new uint[N];
        private int _index = N + 1;

        public StoryRandom(uint seed)
        {
            // CPython seeds an int by init_by_array over its 32-bit words; one word here (zero is [0]).
            InitByArray([seed]);
        }

        /// <summary>A generator keyed as life.py's rng(*keys): CRC-32 of the keys joined by "/".</summary>
        public static StoryRandom For(params object[] keys)
        {
            var text = string.Join("/", keys.Select(Text));
            return new StoryRandom(Crc32(System.Text.Encoding.UTF8.GetBytes(text)));
        }

        /// <summary>zlib's CRC-32.</summary>
        public static uint Crc32(ReadOnlySpan<byte> bytes)
        {
            var crc = 0xffffffffu;
            foreach (var b in bytes)
            {
                crc ^= b;
                for (var bit = 0; bit < 8; bit++)
                {
                    var mask = (uint)-(int)(crc & 1);
                    crc = (crc >> 1) ^ (0xedb88320u & mask);
                }
            }
            return ~crc;
        }

        // str() of what life.py passes: names, floats (repr) and ints.
        private static string Text(object key)
        {
            switch (key)
            {
                case double d:
                    return PythonFloat(d);
                case float f:
                    return PythonFloat(f);
                case IFormattable formattable:
                    return formattable.ToString(null, CultureInfo.InvariantCulture);
                default:
                    return key.ToString() ?? "";
            }
        }

        /// <summary>repr() of a Python float: the shortest round trip, always with a point or exponent.</summary>
        public static string PythonFloat(double value)
        {
            if (double.IsPositiveInfinity(value))
            {
                return "inf";
            }
            if (double.IsNegativeInfinity(value))
            {
                return "-inf";
            }
            var text = value.ToString("R", CultureInfo.InvariantCulture);
            if (text.Contains('E'))
            {
                // Python writes 1e-05 and 1e+16 where .NET writes 1E-05 and 1E+16.
                var mantissa = text[..text.IndexOf('E')];
                var exponent = int.Parse(text[(text.IndexOf('E') + 1)..], CultureInfo.InvariantCulture);
                var sign = "+";
                if (exponent < 0)
                {
                    sign = "-";
                }
                return $"{mantissa}e{sign}{Math.Abs(exponent):00}";
            }
            if (!text.Contains('.'))
            {
                text += ".0";
            }
            return text;
        }

        private void InitGenrand(uint s)
        {
            _mt[0] = s;
            for (var i = 1; i < N; i++)
            {
                _mt[i] = (uint)(1812433253u * (_mt[i - 1] ^ (_mt[i - 1] >> 30)) + i);
            }
            _index = N;
        }

        private void InitByArray(uint[] key)
        {
            InitGenrand(19650218u);
            int i = 1;
            int j = 0;
            for (var k = Math.Max(N, key.Length); k > 0; k--)
            {
                _mt[i] = (uint)((_mt[i] ^ ((_mt[i - 1] ^ (_mt[i - 1] >> 30)) * 1664525u)) + key[j] + j);
                i++;
                j++;
                if (i >= N)
                {
                    _mt[0] = _mt[N - 1];
                    i = 1;
                }
                if (j >= key.Length)
                {
                    j = 0;
                }
            }
            for (var k = N - 1; k > 0; k--)
            {
                _mt[i] = (uint)((_mt[i] ^ ((_mt[i - 1] ^ (_mt[i - 1] >> 30)) * 1566083941u)) - i);
                i++;
                if (i >= N)
                {
                    _mt[0] = _mt[N - 1];
                    i = 1;
                }
            }
            _mt[0] = 0x80000000u;
        }

        private uint NextUInt()
        {
            if (_index >= N)
            {
                for (var k = 0; k < N; k++)
                {
                    var y = (_mt[k] & 0x80000000u) | (_mt[(k + 1) % N] & 0x7fffffffu);
                    var next = _mt[(k + M) % N] ^ (y >> 1);
                    if ((y & 1) != 0)
                    {
                        next ^= 0x9908b0dfu;
                    }
                    _mt[k] = next;
                }
                _index = 0;
            }
            var value = _mt[_index++];
            value ^= value >> 11;
            value ^= (value << 7) & 0x9d2c5680u;
            value ^= (value << 15) & 0xefc60000u;
            value ^= value >> 18;
            return value;
        }

        /// <summary>random.random(): 53 random bits in [0, 1).</summary>
        public double Random()
        {
            var a = NextUInt() >> 5;
            var b = NextUInt() >> 6;
            return (a * 67108864.0 + b) * (1.0 / 9007199254740992.0);
        }

        /// <summary>random.uniform(a, b).</summary>
        public double Uniform(double a, double b) => a + (b - a) * Random();
    }
}
