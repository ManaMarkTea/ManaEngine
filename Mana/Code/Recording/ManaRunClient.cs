using System.Net;
using Mana.Code.Networking;

namespace Mana.Code.Recording
{
    /// <summary>Talks to a run server (<c>ManaRelay --runs &lt;folder&gt;</c>). Every call throws <see cref="HttpRequestException"/> when it cannot be reached.</summary>
    public sealed class ManaRunClient
    {
        private readonly HttpClient _http;
        private readonly string _address;

        /// <param name="address">Such as <c>http://localhost:5080/runs</c>.</param>
        /// <param name="http">Null makes its own, giving up after ten seconds.</param>
        public ManaRunClient(string address, HttpClient? http = null)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                throw new ArgumentException($"'{address}' is not an http address.", nameof(address));
            }
            _address = address.TrimEnd('/');
            _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        }

        public async Task<List<ManaRun>> List(string board, CancellationToken stop = default) =>
            ManaRun.ReadList(await _http.GetByteArrayAsync($"{_address}/{board}", stop));

        public async Task<ManaRun?> Get(string board, string id, CancellationToken stop = default)
        {
            using var answer = await _http.GetAsync($"{_address}/{board}/{id}", stop);
            if (answer.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
            answer.EnsureSuccessStatusCode();
            var run = ManaRun.Read(new ManaNetReader(await answer.Content.ReadAsByteArrayAsync(stop))).Identified();
            if (run.Id != id)
            {
                throw new InvalidDataException("The server sent another run.");
            }
            return run;
        }

        /// <summary>Who has won medals in a game, by player; empty when the server keeps none.</summary>
        public async Task<Dictionary<string, ManaRunMedals>> Awards(string game, CancellationToken stop = default)
        {
            using var answer = await _http.GetAsync($"{_address}/{game}/awards", stop);
            if (answer.StatusCode == HttpStatusCode.NotFound)
            {
                return new Dictionary<string, ManaRunMedals>();
            }
            answer.EnsureSuccessStatusCode();
            return ManaRunAwards.Read(await answer.Content.ReadAsByteArrayAsync(stop));
        }

        /// <summary>
        /// Sends a run with its player's secret, which the server keeps only as a key. Not taken when the server will not have
        /// it: no room, or it does not add up. Taken, it says where the player stands now, unless the server is too old to.
        /// </summary>
        public async Task<(bool Taken, ManaRunStanding? Standing)> Send(ManaRun run, string secret, CancellationToken stop = default)
        {
            using var body = new ByteArrayContent((run with { Player = secret }).ToBytes());
            using var answer = await _http.PostAsync($"{_address}/{run.Board}", body, stop);
            if (answer.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge
                or HttpStatusCode.UnprocessableEntity)
            {
                return (false, null);
            }
            answer.EnsureSuccessStatusCode();
            return (true, ManaRunStanding.Read(await answer.Content.ReadAsByteArrayAsync(stop)));
        }
    }
}
