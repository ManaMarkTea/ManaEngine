using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mana.Code.Recording;

namespace Mana.Code.Saving
{
    /// <summary>
    /// Players' saves kept on a run server, so that one player can go on from any of their devices. There are no accounts: a
    /// device is its player's by the secret in its save (<see cref="ManaPlayerSave.Player"/>), and another device is given that
    /// secret for a code shown on the first. A second, longer code brings a player back who has lost every device.
    /// <para>
    /// Every call is a POST with a JSON body holding the caller's <c>secret</c>. <c>read</c> and <c>write</c> move the save,
    /// <c>code</c> asks for a code and <c>link</c> spends one. A secret is never stored as it is: it is sealed with the code, or
    /// with the older secret, that opens it. What the save holds is the game's own and is not believed for anything here.
    /// </para>
    /// </summary>
    [UnsupportedOSPlatform("browser")]
    public sealed class ManaProfileService
    {
        // ---- Tuning ----
        public const int MaxBodyBytes = 96 * 1024;
        public const int MaxDataLength = 64 * 1024;
        /// <summary>How long a link code can be used, seconds.</summary>
        public const int CodeSeconds = 600;
        public const int CodeLength = 8;
        public const int RecoveryLength = 20;
        private const int MaxCodes = 10000;
        private const int MinSecretLength = 16;
        private const int MaxSecretLength = 64;
        /// <summary>Links followed from an old secret to the one in use now.</summary>
        private const int MaxMoves = 16;
        // No vowels, so no words; nor anything read as something else.
        private const string Letters = "BCDFGHJKLMNPQRSTVWXYZ23456789";

        private readonly string _folder;
        private readonly long _maxBytes;
        private readonly ManaRunStore? _runs;
        private readonly ManaRunAwards? _awards;
        private readonly ManaRunModeration? _moderation;
        private readonly Func<long> _now;
        private readonly object _sync = new();
        // Only in memory: a restart just means asking for another.
        private readonly Dictionary<string, (string Game, string Secret, long Until)> _codes = new(StringComparer.Ordinal);
        private long _bytes;

        /// <param name="folder">Made if it is not there.</param>
        /// <param name="runs">Whose runs follow a player who links; null when none are kept. So too the next two.</param>
        /// <param name="maxBytes">The most the whole folder may hold; a new profile that would pass it is refused.</param>
        /// <param name="now">Seconds since 1970; a test gives its own.</param>
        public ManaProfileService(string folder, ManaRunStore? runs = null, ManaRunAwards? awards = null, ManaRunModeration? moderation = null,
            long maxBytes = 1024L * 1024 * 1024, Func<long>? now = null)
        {
            _folder = Path.GetFullPath(folder);
            _runs = runs;
            _awards = awards;
            _moderation = moderation;
            _maxBytes = maxBytes;
            _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Directory.CreateDirectory(_folder);
            _bytes = new DirectoryInfo(_folder).EnumerateFiles("*.json", SearchOption.AllDirectories).Sum(file => file.Length);
        }

        /// <summary>The secret a player goes by now: their own, or that of the player their device was linked to.</summary>
        public string Current(string game, string secret)
        {
            if (!IsGame(game))
            {
                return secret;
            }
            lock (_sync)
            {
                for (var i = 0; i < MaxMoves && Open(game, "moved", secret) is { } next; i++)
                {
                    secret = next;
                }
                return secret;
            }
        }

        public (HttpStatusCode Status, byte[] Body) Answer(string game, string call, byte[] body)
        {
            if (body.Length > MaxBodyBytes)
            {
                return (HttpStatusCode.RequestEntityTooLarge, []);
            }
            JsonObject asked;
            try
            {
                asked = JsonNode.Parse(body) as JsonObject ?? new JsonObject();
                // Two values of one name are only noticed when it is looked into.
                _ = asked.Count;
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
                return (HttpStatusCode.BadRequest, []);
            }
            if (!IsGame(game) || Text(asked, "secret") is not { Length: >= MinSecretLength and <= MaxSecretLength } secret)
            {
                return (HttpStatusCode.BadRequest, []);
            }
            lock (_sync)
            {
                var current = Current(game, secret);
                if (current != secret)
                {
                    // Linked from another of its player's devices. This one proved who it was, so it may follow.
                    return Said(HttpStatusCode.OK, new JsonObject { ["moved"] = current });
                }
                return call switch
                {
                    "read" => Read(game, secret),
                    "write" => Write(game, secret, asked),
                    "code" => MakeCode(game, secret, asked["recovery"] is JsonValue value && value.TryGetValue<bool>(out var recovery) && recovery),
                    "link" => Link(game, secret, Tidy(Text(asked, "code"))),
                    _ => (HttpStatusCode.NotFound, [])
                };
            }
        }

        private (HttpStatusCode, byte[]) Read(string game, string secret)
        {
            if (Load(game, secret) is not { } profile)
            {
                return (HttpStatusCode.NotFound, []);
            }
            return Said(HttpStatusCode.OK, Shown(profile));
        }

        // The writer says which version it began from: if that is no longer the one here, it is shown what is and joins the two.
        private (HttpStatusCode, byte[]) Write(string game, string secret, JsonObject asked)
        {
            if (Text(asked, "data") is not { Length: > 0 and <= MaxDataLength } data)
            {
                return (HttpStatusCode.BadRequest, []);
            }
            if (_moderation?.IsBlocked(ManaRun.PlayerKey(secret)) == true)
            {
                return (HttpStatusCode.Forbidden, []);
            }
            var profile = Load(game, secret);
            var version = Whole(profile, "version");
            if (Whole(asked, "version") != version)
            {
                return Said(HttpStatusCode.Conflict, Shown(profile ?? new JsonObject()));
            }
            profile ??= new JsonObject();
            profile["version"] = version + 1;
            profile["data"] = data;
            if (!Keep(ProfileFile(game, secret), profile))
            {
                return (HttpStatusCode.InsufficientStorage, []);
            }
            return Said(HttpStatusCode.OK, new JsonObject { ["version"] = version + 1 });
        }

        private (HttpStatusCode, byte[]) MakeCode(string game, string secret, bool recovery)
        {
            if (!recovery)
            {
                var now = _now();
                foreach (var old in _codes.Where(entry => entry.Value.Until <= now || (entry.Value.Game == game && entry.Value.Secret == secret)).Select(entry => entry.Key).ToList())
                {
                    _codes.Remove(old);
                }
                if (_codes.Count >= MaxCodes)
                {
                    return (HttpStatusCode.ServiceUnavailable, []);
                }
                var code = RandomNumberGenerator.GetString(Letters, CodeLength);
                _codes[code] = (game, secret, now + CodeSeconds);
                return Said(HttpStatusCode.OK, new JsonObject { ["code"] = code, ["seconds"] = CodeSeconds });
            }
            // It is of no use without something to bring back.
            if (Load(game, secret) is not { } profile)
            {
                return (HttpStatusCode.NotFound, []);
            }
            var made = RandomNumberGenerator.GetString(Letters, RecoveryLength);
            var before = Text(profile, "recovery");
            if (!Seal(game, "recovery", made, secret))
            {
                return (HttpStatusCode.InsufficientStorage, []);
            }
            profile["recovery"] = NameOf(made);
            Keep(ProfileFile(game, secret), profile);
            // The one before it no longer works: it may have been asked for because that one was seen.
            if (before != null && ManaRun.IsId(before))
            {
                Delete(Path.Combine(_folder, game, "recovery", before + ".json"));
            }
            return Said(HttpStatusCode.OK, new JsonObject { ["code"] = made });
        }

        // The caller becomes the player who was shown the code, and brings along what it had.
        private (HttpStatusCode, byte[]) Link(string game, string secret, string code)
        {
            string? found = null;
            if (code.Length == CodeLength)
            {
                if (_codes.TryGetValue(code, out var waiting) && waiting.Game == game && waiting.Until > _now())
                {
                    found = waiting.Secret;
                }
            }
            else if (code.Length == RecoveryLength)
            {
                found = Open(game, "recovery", code);
            }
            if (found == null)
            {
                return (HttpStatusCode.NotFound, []);
            }
            found = Current(game, found);
            var from = ManaRun.PlayerKey(secret);
            var to = ManaRun.PlayerKey(found);
            if (_moderation != null && (_moderation.IsBlocked(from) || _moderation.IsBlocked(to)))
            {
                return (HttpStatusCode.Forbidden, []);
            }
            var answer = new JsonObject { ["secret"] = found };
            if (found != secret)
            {
                if (Text(Load(game, secret), "data") is { } data)
                {
                    // Another of the caller's devices may have put something here that the caller has not seen.
                    answer["data"] = data;
                }
                if (!Seal(game, "moved", secret, found))
                {
                    return (HttpStatusCode.InsufficientStorage, []);
                }
                _runs?.Reassign(from, to);
                _awards?.Reassign(from, to);
                _moderation?.Reassign(from, to);
                Delete(ProfileFile(game, secret));
            }
            // Once only.
            _codes.Remove(code);
            return Said(HttpStatusCode.OK, answer);
        }

        /// <summary>As typed: in either case, with or without its dashes.</summary>
        private static string Tidy(string? code) => new((code ?? "").Take(64).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

        private static bool IsGame(string game) => game.Length is > 0 and <= 32 && game.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

        private string ProfileFile(string game, string secret) => Path.Combine(_folder, game, "players", ManaRun.PlayerKey(secret) + ".json");

        private static JsonObject Shown(JsonObject profile) => new() { ["version"] = Whole(profile, "version"), ["data"] = Text(profile, "data") };

        private JsonObject? Load(string game, string secret) => ReadFile(ProfileFile(game, secret));

        private static JsonObject? ReadFile(string file)
        {
            if (!File.Exists(file))
            {
                return null;
            }
            return JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
        }

        /// <summary>What a sealed secret is filed under: tells nothing about what opens it.</summary>
        private static string NameOf(string opener) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("mana-profile-name:" + opener)))[..32];

        private static byte[] KeyOf(string opener) => SHA256.HashData(Encoding.UTF8.GetBytes("mana-profile-key:" + opener));

        private bool Seal(string game, string kind, string opener, string secret)
        {
            var plain = Encoding.UTF8.GetBytes(secret);
            var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
            var tag = new byte[AesGcm.TagByteSizes.MaxSize];
            var sealed_ = new byte[plain.Length];
            using var cipher = new AesGcm(KeyOf(opener), tag.Length);
            cipher.Encrypt(nonce, plain, sealed_, tag);
            return Keep(Path.Combine(_folder, game, kind, NameOf(opener) + ".json"), new JsonObject
            {
                ["nonce"] = Convert.ToBase64String(nonce), ["tag"] = Convert.ToBase64String(tag), ["sealed"] = Convert.ToBase64String(sealed_)
            });
        }

        private string? Open(string game, string kind, string opener)
        {
            if (ReadFile(Path.Combine(_folder, game, kind, NameOf(opener) + ".json")) is not { } box)
            {
                return null;
            }
            var sealed_ = Convert.FromBase64String(Text(box, "sealed")!);
            var tag = Convert.FromBase64String(Text(box, "tag")!);
            var plain = new byte[sealed_.Length];
            using var cipher = new AesGcm(KeyOf(opener), tag.Length);
            cipher.Decrypt(Convert.FromBase64String(Text(box, "nonce")!), sealed_, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }

        private bool Keep(string file, JsonObject what)
        {
            var bytes = Encoding.UTF8.GetBytes(what.ToJsonString());
            long before = 0;
            if (File.Exists(file))
            {
                before = new FileInfo(file).Length;
            }
            if (_bytes + bytes.Length - before > _maxBytes)
            {
                return false;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // Whole or not at all: a crash part way must not lose somebody's progress.
            File.WriteAllBytes(file + ".tmp", bytes);
            File.Move(file + ".tmp", file, overwrite: true);
            _bytes += bytes.Length - before;
            return true;
        }

        private void Delete(string file)
        {
            if (File.Exists(file))
            {
                _bytes -= new FileInfo(file).Length;
                File.Delete(file);
            }
        }

        private static (HttpStatusCode, byte[]) Said(HttpStatusCode status, JsonObject what) => (status, Encoding.UTF8.GetBytes(what.ToJsonString()));

        private static string? Text(JsonObject? from, string key)
        {
            if (from?[key] is JsonValue value && value.TryGetValue<string>(out var text))
            {
                return text;
            }
            return null;
        }

        private static int Whole(JsonObject? from, string key)
        {
            if (from?[key] is JsonValue value && value.TryGetValue<int>(out var number))
            {
                return number;
            }
            return 0;
        }
    }
}
