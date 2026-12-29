using System.Globalization;
using System.Security.Cryptography;

namespace Mana.Code.Networking
{
    /// <summary>
    /// One password for whoever runs a server, and the sessions it opens. Only the password's salted hash is ever kept, and
    /// only a session's hash: neither can be used by someone who reads them. Wrong guesses run out, for each address and for
    /// everyone together. Safe to use from several threads.
    /// </summary>
    public sealed class ManaAdminLogin
    {
        public enum Answer
        {
            Open,
            Wrong,
            /// <summary>Too many wrong guesses; the password was not looked at.</summary>
            Wait
        }

        // ---- Tuning ----
        public const int MinPasswordLength = 12;
        private const int MaxPasswordLength = 256;
        private const int Rounds = 600_000;
        /// <summary>Wrong guesses allowed in a stretch of <see cref="Stretch"/> seconds.</summary>
        public const int GuessesEach = 5;
        public const int GuessesAll = 40;
        public const long Stretch = 15 * 60;
        /// <summary>How long a session lasts, seconds.</summary>
        public const long Lasts = 14 * 24 * 3600;
        private const int MaxSessions = 20;

        private readonly byte[] _salt;
        private readonly byte[] _hash;
        private readonly int _rounds;
        private readonly object _sync = new();
        private readonly Dictionary<string, long> _sessions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _guesses = new(StringComparer.Ordinal);
        private int _allGuesses;
        private long _stretchStarted;

        /// <param name="line">What <see cref="Hash"/> made. Throws <see cref="InvalidDataException"/> for anything else.</param>
        public ManaAdminLogin(string line)
        {
            var parts = line.Trim().Split('$');
            try
            {
                if (parts is not ["pbkdf2-sha256", _, _, _])
                {
                    throw new FormatException();
                }
                _rounds = int.Parse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture);
                _salt = Convert.FromBase64String(parts[2]);
                _hash = Convert.FromBase64String(parts[3]);
            }
            catch (Exception error) when (error is FormatException or OverflowException)
            {
                throw new InvalidDataException("Not an admin password file.", error);
            }
            if (_rounds < 100_000 || _salt.Length < 16 || _hash.Length != 32)
            {
                throw new InvalidDataException("Not an admin password file.");
            }
        }

        /// <summary>What to keep of a password. Throws <see cref="ArgumentException"/> for one too short to be worth having.</summary>
        public static string Hash(string password)
        {
            if (password.Length is < MinPasswordLength or > MaxPasswordLength)
            {
                throw new ArgumentException($"The password must have at least {MinPasswordLength} characters.", nameof(password));
            }
            var salt = RandomNumberGenerator.GetBytes(16);
            return $"pbkdf2-sha256${Rounds}${Convert.ToBase64String(salt)}${Convert.ToBase64String(Derive(password, salt, Rounds))}";
        }

        /// <summary>Tries a password; opened, <paramref name="session"/> is what to show <see cref="IsOpen"/> from then on.</summary>
        /// <param name="from">The address asking.</param>
        /// <param name="now">Seconds since 1970.</param>
        public Answer Open(string password, string from, long now, out string session)
        {
            session = "";
            // One at a time: each try is made slow on purpose, and must not take every core.
            lock (_sync)
            {
                if (now >= _stretchStarted + Stretch)
                {
                    _stretchStarted = now;
                    _guesses.Clear();
                    _allGuesses = 0;
                }
                var guesses = _guesses.GetValueOrDefault(from);
                if (guesses >= GuessesEach || _allGuesses >= GuessesAll)
                {
                    return Answer.Wait;
                }
                if (password.Length > MaxPasswordLength || !CryptographicOperations.FixedTimeEquals(Derive(password, _salt, _rounds), _hash))
                {
                    _guesses[from] = guesses + 1;
                    _allGuesses++;
                    return Answer.Wrong;
                }
                _guesses.Remove(from);
                foreach (var old in _sessions.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToList())
                {
                    _sessions.Remove(old);
                }
                if (_sessions.Count >= MaxSessions)
                {
                    _sessions.Remove(_sessions.MinBy(entry => entry.Value).Key);
                }
                session = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                _sessions[KeyOf(session)] = now + Lasts;
                return Answer.Open;
            }
        }

        public bool IsOpen(string? session, long now)
        {
            if (session is not { Length: 64 })
            {
                return false;
            }
            lock (_sync)
            {
                return _sessions.TryGetValue(KeyOf(session), out var until) && now < until;
            }
        }

        public void Close(string? session)
        {
            if (session == null)
            {
                return;
            }
            lock (_sync)
            {
                _sessions.Remove(KeyOf(session));
            }
        }

        private static byte[] Derive(string password, byte[] salt, int rounds) => Rfc2898DeriveBytes.Pbkdf2(password, salt, rounds, HashAlgorithmName.SHA256, 32);

        private static string KeyOf(string session) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(session)));
    }
}
