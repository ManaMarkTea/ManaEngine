using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mana.Code.Recording;
using ManaCore.Diagnostics;

namespace Mana.Code.Saving
{
    /// <summary>Whose word counts where this device's save and the one on the server differ. What only ever grows is joined whichever it is.</summary>
    public enum ManaProfileSide
    {
        /// <summary>Something changed here since they were last alike.</summary>
        Here,
        /// <summary>Only the server's did: another device was played on.</summary>
        There,
        /// <summary>Two players are becoming one, the server's: keep the best of both.</summary>
        Both,
    }

    public enum ManaProfileNews
    {
        None,
        /// <summary>A code was typed and this device is that player now.</summary>
        Linked,
        /// <summary>It already was.</summary>
        SamePlayer,
        /// <summary>No such code: mistyped, used already or too old.</summary>
        WrongCode,
        Unreachable,
    }

    /// <summary>
    /// Keeps a <see cref="ManaPlayerSave"/> alike on all of a player's devices through a server's <see cref="ManaProfileService"/>.
    /// The game plays on without one, and what changed meanwhile is sent when it answers again. Call <see cref="Tick"/> each frame:
    /// only there does the save change. The game says how two saves are joined.
    /// </summary>
    public sealed class ManaProfileSync
    {
        // ---- Tuning ----
        /// <summary>Seconds without a change before one is sent.</summary>
        private const float Settle = 3.0f;
        private const float RetrySeconds = 30.0f;
        private const int MaxTries = 4;

        private const string PlayerKey = "player";
        private const string SyncedKey = "synced";
        private const string SentKey = "sent";

        private readonly ManaPlayerSave _save;
        private readonly HttpClient _http;
        private readonly string _address;
        private readonly Func<JsonObject, JsonObject, ManaProfileSide, JsonObject> _join;
        private readonly HashSet<string> _here;
        private readonly Queue<(string Call, JsonObject Body, Action<HttpStatusCode, JsonObject> Then)> _waiting = new();
        private Task<(HttpStatusCode Status, JsonObject Body)>? _call;
        private Action<HttpStatusCode, JsonObject>? _then;
        private int _seen;
        private float _quiet;
        private float _retry;
        private bool _unsent;
        private int _tries;

        /// <param name="address">The run server's, as <see cref="ManaRunClient"/> is given it.</param>
        /// <param name="join">
        /// Makes one save of this device's and the server's. It is given copies, and the server's may hold anything at all.
        /// </param>
        /// <param name="here">Names in the save that stay on this device.</param>
        /// <param name="http">Null makes its own, giving up after ten seconds.</param>
        public ManaProfileSync(ManaPlayerSave save, string address, Func<JsonObject, JsonObject, ManaProfileSide, JsonObject> join, IEnumerable<string>? here = null,
            HttpClient? http = null)
        {
            _save = save;
            _address = $"{address.TrimEnd('/')}/{save.Game}/profile";
            _join = join;
            _here = [PlayerKey, SyncedKey, SentKey, .. here ?? []];
            _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            _seen = save.Changes;
            Refresh();
        }

        /// <summary>The save was changed from elsewhere: read it again.</summary>
        public event Action? Changed;

        /// <summary>This device goes by another player's key from now on: the old one, then the new.</summary>
        public event Action<string, string>? Moved;

        /// <summary>The last call was answered.</summary>
        public bool Connected { get; private set; }

        /// <summary>A code is being asked for or tried.</summary>
        public bool Busy { get; private set; }

        /// <summary>To type on another device, until it runs out; null when none is asked for.</summary>
        public string? Code { get; private set; }

        public float CodeSeconds { get; private set; }

        /// <summary>To write down; shown this once.</summary>
        public string? Recovery { get; private set; }

        /// <summary>What came of the last thing asked for.</summary>
        public ManaProfileNews News { get; private set; }

        /// <summary>Asks the server for what other devices have done.</summary>
        public void Refresh()
        {
            _tries = 0;
            Send("read", new JsonObject(), Heard);
        }

        /// <summary>Asks for a code to link another device by, or for one to keep in case every device is lost.</summary>
        public void AskCode(bool recovery = false)
        {
            if (Busy)
            {
                return;
            }
            Forget();
            Busy = true;
            if (recovery && Whole(_save.Data, SyncedKey) == 0)
            {
                // Something must be there to bring back, even for a player who has done nothing yet.
                Write();
            }
            Send("code", new JsonObject { ["recovery"] = recovery }, (status, answer) =>
            {
                Busy = false;
                if (status != HttpStatusCode.OK || Text(answer, "code") is not { } code)
                {
                    News = ManaProfileNews.Unreachable;
                    return;
                }
                if (recovery)
                {
                    Recovery = Grouped(code);
                    return;
                }
                Code = Grouped(code);
                CodeSeconds = Whole(answer, "seconds");
            });
        }

        /// <summary>Becomes the player who was shown this code, of either kind. What this device has done comes along.</summary>
        public void Enter(string code)
        {
            if (Busy)
            {
                return;
            }
            Forget();
            Busy = true;
            Send("link", new JsonObject { ["code"] = code }, (status, answer) =>
            {
                Busy = false;
                if (status == HttpStatusCode.OK && Text(answer, "secret") is { } secret)
                {
                    News = ManaProfileNews.Linked;
                    if (secret == _save.Player)
                    {
                        News = ManaProfileNews.SamePlayer;
                    }
                    Become(secret, Text(answer, "data"));
                    return;
                }
                News = ManaProfileNews.Unreachable;
                if (status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                {
                    News = ManaProfileNews.WrongCode;
                }
            });
        }

        /// <summary>Puts away the codes and the news, as when their page is closed.</summary>
        public void Forget()
        {
            Code = null;
            Recovery = null;
            News = ManaProfileNews.None;
        }

        public void Tick(float dt)
        {
            if (Code != null)
            {
                CodeSeconds -= dt;
                if (CodeSeconds <= 0.0f)
                {
                    Code = null;
                }
            }
            if (_call is { IsCompleted: true } done)
            {
                _call = null;
                var then = _then!;
                var (status, body) = done.Result;
                Connected = status != 0;
                if (Text(body, "moved") is { } moved)
                {
                    // Linked from another device of the same player. Whatever was asked, it was asked as somebody who is no more.
                    _waiting.Clear();
                    Busy = false;
                    Become(moved, null);
                }
                else
                {
                    then(status, body);
                }
            }
            if (_call == null && _waiting.TryDequeue(out var next))
            {
                next.Body["secret"] = _save.Player;
                _then = next.Then;
                _call = Post(next.Call, next.Body.ToJsonString());
                return;
            }
            _quiet += dt;
            _retry -= dt;
            if (_save.Changes != _seen)
            {
                _seen = _save.Changes;
                _quiet = 0.0f;
                _unsent = true;
            }
            if (_unsent && _call == null && _quiet > Settle && _retry <= 0.0f)
            {
                _unsent = false;
                _tries = 0;
                if (Differs)
                {
                    Write();
                }
            }
        }

        private void Send(string call, JsonObject body, Action<HttpStatusCode, JsonObject> then) => _waiting.Enqueue((call, body, then));

        private async Task<(HttpStatusCode, JsonObject)> Post(string call, string body)
        {
            try
            {
                // Plain text, which a browser sends to another site without asking it first.
                using var content = new StringContent(body, Encoding.UTF8, "text/plain");
                using var answer = await _http.PostAsync($"{_address}/{call}", content);
                var text = await answer.Content.ReadAsStringAsync();
                if (text.Length > 0 && JsonNode.Parse(text) is JsonObject said)
                {
                    return (answer.StatusCode, said);
                }
                return (answer.StatusCode, new JsonObject());
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or JsonException)
            {
                ManaLog.WriteDiagnostic($"[Profile] The server did not answer: {error.Message}");
                return (0, new JsonObject());
            }
        }

        // The answer to a read, or to a write that another device got in before.
        private void Heard(HttpStatusCode status, JsonObject answer)
        {
            if (status == HttpStatusCode.NotFound)
            {
                // Nothing there yet; a player who has done nothing leaves it so.
                Remember(0, "");
                if (Payload() != "{}")
                {
                    Write();
                }
                return;
            }
            if (status is not (HttpStatusCode.OK or HttpStatusCode.Conflict) || Text(answer, "data") == null)
            {
                Later();
                return;
            }
            var version = Whole(answer, "version");
            var theirs = Read(Text(answer, "data"));
            var known = Whole(_save.Data, SyncedKey);
            if (version == known && version > 0)
            {
                if (Differs)
                {
                    Write();
                }
                return;
            }
            var side = ManaProfileSide.There;
            if (known == 0)
            {
                side = ManaProfileSide.Both;
            }
            else if (Differs)
            {
                side = ManaProfileSide.Here;
            }
            Take(theirs, side);
            Remember(version, Hash(Canonical(theirs)));
            ManaLog.WriteDiagnostic($"[Profile] Version {version} from the server, {side}");
            Changed?.Invoke();
            if (Differs)
            {
                Write();
            }
        }

        private void Write()
        {
            if (++_tries > MaxTries)
            {
                Later();
                return;
            }
            var data = Payload();
            Send("write", new JsonObject { ["version"] = Whole(_save.Data, SyncedKey), ["data"] = data }, (status, answer) =>
            {
                switch (status)
                {
                    case HttpStatusCode.OK:
                        Remember(Whole(answer, "version"), Hash(data));
                        ManaLog.WriteDiagnostic($"[Profile] Kept on the server, version {Whole(answer, "version")}");
                        break;
                    case HttpStatusCode.Conflict when Text(answer, "data") == null:
                        // It is gone from there: begin again.
                        Heard(HttpStatusCode.NotFound, answer);
                        break;
                    case HttpStatusCode.Conflict:
                        Heard(status, answer);
                        break;
                    // Turned away for good; asking again would not help.
                    case HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.RequestEntityTooLarge:
                        ManaLog.WriteDiagnostic($"[Profile] The server would not take it: {status}");
                        break;
                    default:
                        Later();
                        break;
                }
            });
        }

        private void Later()
        {
            _unsent = true;
            _retry = RetrySeconds;
        }

        private void Become(string secret, string? brought)
        {
            var from = ManaRun.PlayerKey(_save.Player);
            var to = ManaRun.PlayerKey(secret);
            if (brought != null)
            {
                Take(Read(brought), ManaProfileSide.Both);
            }
            _save.Data[PlayerKey] = secret;
            Remember(0, "");
            if (from != to)
            {
                ManaLog.WriteDiagnostic("[Profile] This device is another player now");
                Moved?.Invoke(from, to);
            }
            Changed?.Invoke();
            Refresh();
        }

        private void Take(JsonObject theirs, ManaProfileSide side)
        {
            var joined = _join(Shared(), theirs, side);
            foreach (var key in _save.Data.Select(entry => entry.Key).Where(key => !_here.Contains(key)).ToList())
            {
                _save.Data.Remove(key);
            }
            foreach (var (key, value) in joined)
            {
                if (!_here.Contains(key))
                {
                    _save.Data[key] = value?.DeepClone();
                }
            }
        }

        // Which version of the server's this save last agreed with, and what it held then.
        private void Remember(int version, string sent)
        {
            _save.Data[SyncedKey] = version;
            _save.Data[SentKey] = sent;
            var settled = _seen == _save.Changes;
            _save.Save();
            // Otherwise something changed while the server was answering, and is still to be sent.
            if (settled)
            {
                _seen = _save.Changes;
            }
        }

        private bool Differs => Hash(Payload()) != _save.Text(SentKey);

        private JsonObject Shared()
        {
            var shared = new JsonObject();
            foreach (var (key, value) in _save.Data)
            {
                if (!_here.Contains(key))
                {
                    shared[key] = value?.DeepClone();
                }
            }
            return shared;
        }

        private string Payload() => Canonical(Shared());

        private static JsonObject Read(string? data)
        {
            try
            {
                if (data != null && JsonNode.Parse(data) is JsonObject read)
                {
                    // Reads it whole now, so that a name given twice is found here and not in the game.
                    return (JsonObject)Sorted(read)!;
                }
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
                ManaLog.WriteDiagnostic($"[Profile] The server's copy is damaged: {error.Message}");
            }
            return new JsonObject();
        }

        private static string Canonical(JsonObject data) => Sorted(data)!.ToJsonString();

        // One way to write the same thing, whichever device writes it: names in order, and nothing empty.
        private static JsonNode? Sorted(JsonNode? node)
        {
            if (node is not JsonObject all)
            {
                return node?.DeepClone();
            }
            var sorted = new JsonObject();
            foreach (var (key, value) in all.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                var kept = Sorted(value);
                if (kept is not (null or JsonObject { Count: 0 }))
                {
                    sorted[key] = kept;
                }
            }
            return sorted;
        }

        private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        private static string Grouped(string code) => string.Join("-", code.Chunk(4).Select(four => new string(four)));

        private static string? Text(JsonObject from, string key)
        {
            if (from[key] is JsonValue value && value.TryGetValue<string>(out var text))
            {
                return text;
            }
            return null;
        }

        private static int Whole(JsonObject from, string key)
        {
            if (from[key] is JsonValue value && value.TryGetValue<int>(out var number))
            {
                return number;
            }
            return 0;
        }
    }
}
