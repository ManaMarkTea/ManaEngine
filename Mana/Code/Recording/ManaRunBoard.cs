namespace Mana.Code.Recording
{
    /// <summary>
    /// One board as a game shows it: the player's own runs kept here and, with a server, everyone's, ranked together. It
    /// works without a server or a connection, and sends what was driven offline the next time the board is opened.
    /// Everything slow happens in the background; read <see cref="Runs"/> each frame.
    /// </summary>
    public sealed class ManaRunBoard
    {
        /// <summary>The most of the player's own runs sent when a board opens, fastest first.</summary>
        private const int MaxCatchUp = 20;

        private readonly ManaRunStore? _own;
        private readonly ManaRunClient? _server;
        private readonly string _secret;
        private readonly object _sync = new();
        private readonly Dictionary<string, ManaRun> _known = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ManaRun> _loaded = new(StringComparer.Ordinal);
        private readonly HashSet<string> _loading = new(StringComparer.Ordinal);
        private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
        private IReadOnlyList<ManaRun> _runs = [];
        private string? _submitted;

        /// <param name="board">What is ranked; see <see cref="ManaRun.BoardKey"/>.</param>
        /// <param name="own">Where the player's runs are kept, or null to keep them only while this board is open.</param>
        /// <param name="server">Null plays offline.</param>
        /// <param name="secret">The player's own, from their save: it proves later runs are the same player's.</param>
        public ManaRunBoard(string board, string secret, ManaRunStore? own = null, ManaRunClient? server = null)
        {
            if (!ManaRun.IsBoard(board))
            {
                throw new ArgumentException($"'{board}' cannot name a board.", nameof(board));
            }
            Board = board;
            _secret = secret;
            Player = ManaRun.PlayerKey(secret);
            _own = own;
            _server = server;
            foreach (var run in own?.List(board) ?? [])
            {
                _known[run.Id] = run;
            }
            Rank();
        }

        public string Board { get; }

        /// <summary>This player's key: the runs with it are theirs.</summary>
        public string Player { get; }

        public bool Online => _server != null;

        /// <summary>The last call reached the server; false offline or before the first answer.</summary>
        public bool Connected { get; private set; }

        /// <summary>Every known run, fastest first, without recordings. A new list each time something changes.</summary>
        public IReadOnlyList<ManaRun> Runs => _runs;

        /// <summary>Each player's fastest run, in order: what a leaderboard shows.</summary>
        public IReadOnlyList<ManaRun> Best => _runs.DistinctBy(run => run.Player).ToArray();

        /// <summary>Where the player stood when the server took the run submitted last; null until it has, and when it did not.</summary>
        public ManaRunStanding? Standing { get; private set; }

        /// <summary>Everyone's medals from finished weeks, by player; null until the server has said. A new one each time.</summary>
        public IReadOnlyDictionary<string, ManaRunMedals>? Medals { get; private set; }

        /// <summary>Asks the server for everyone's runs and sends it the player's own that it is missing.</summary>
        public async Task Refresh()
        {
            if (_server == null)
            {
                return;
            }
            try
            {
                var theirs = await _server.List(Board);
                // Those of the player's own that it has already, perhaps by another name, since drivers may be renamed or joined.
                var mine = theirs.Where(run => run.Player == Player).ToList();
                bool Has(ManaRun run) => mine.Any(kept => ManaRunStore.Same(kept, run));
                lock (_sync)
                {
                    foreach (var known in _known.Values.Where(run => run.Player == Player && Has(run)).ToList())
                    {
                        _known.Remove(known.Id);
                    }
                    foreach (var run in theirs)
                    {
                        _known[run.Id] = run;
                    }
                }
                Rank();
                Connected = true;
                Medals = await _server.Awards(ManaRun.GameOf(Board));
                foreach (var missing in (_own?.List(Board) ?? []).Where(run => run.Player == Player && !Has(run)).Take(MaxCatchUp))
                {
                    if (_own!.Get(Board, missing.Id) is { } run)
                    {
                        await _server.Send(run, _secret);
                    }
                }
            }
            catch (Exception error) when (Unreachable(error))
            {
                Lost(error);
            }
        }

        /// <summary>Keeps a finished run and shows it at once; the returned task also sends it.</summary>
        public Task Submit(ManaRun run)
        {
            run = (run with { Board = Board, Player = Player, Name = ManaRun.Clean(run.Name, ManaRun.MaxNameLength) }).Identified();
            lock (_sync)
            {
                _known[run.Id] = run.Summary();
                _loaded[run.Id] = run;
                _submitted = run.Id;
                Standing = null;
            }
            Rank();
            try
            {
                _own?.Add(run);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"[Runs] Cannot keep a run: {error.Message}");
            }
            return Send(run);
        }

        /// <summary>For scripts and tests: another player's run, shown only while this board is open and never kept or sent.</summary>
        public void Pretend(ManaRun run)
        {
            run = (run with { Board = Board }).Identified();
            lock (_sync)
            {
                _known[run.Id] = run.Summary();
                _loaded[run.Id] = run;
            }
            Rank();
        }

        private async Task Send(ManaRun run)
        {
            if (_server == null)
            {
                return;
            }
            try
            {
                var (taken, standing) = await _server.Send(run, _secret);
                Connected = true;
                if (!taken)
                {
                    ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"[Runs] The server did not take the run of {run.Seconds:0.000} s");
                }
                if (standing == null)
                {
                    return;
                }
                ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"[Runs] Place {standing.Place} of {standing.Players}");
                lock (_sync)
                {
                    foreach (var best in standing.Top)
                    {
                        _known[best.Id] = best;
                    }
                    // An answer that comes after the next run was finished is about the one before.
                    if (_submitted == run.Id)
                    {
                        Standing = standing;
                    }
                }
                Rank();
            }
            catch (Exception error) when (Unreachable(error))
            {
                Lost(error);
            }
        }

        /// <summary>The run with its recording if it is here; otherwise null, and it is fetched for a later ask.</summary>
        public ManaRun? Load(string id)
        {
            lock (_sync)
            {
                if (_loaded.TryGetValue(id, out var run))
                {
                    return run;
                }
                if (!_loading.Add(id))
                {
                    return null;
                }
            }
            _ = Fetch(id);
            return null;
        }

        /// <summary>Still on its way; false once loaded, or when it could not be had.</summary>
        public bool Loading(string id)
        {
            lock (_sync)
            {
                return _loading.Contains(id) && !_loaded.ContainsKey(id) && !_failed.Contains(id);
            }
        }

        private async Task Fetch(string id)
        {
            ManaRun? run = null;
            try
            {
                run = _own?.Get(Board, id);
                if (run == null && _server != null)
                {
                    run = await _server.Get(Board, id);
                    Connected = true;
                }
            }
            catch (Exception error) when (Unreachable(error))
            {
                Lost(error);
            }
            lock (_sync)
            {
                if (run != null)
                {
                    _loaded[id] = run;
                }
                else
                {
                    _failed.Add(id);
                }
            }
        }

        private void Rank()
        {
            lock (_sync)
            {
                var runs = _known.Values.ToList();
                runs.Sort(ManaRunStore.Rank);
                _runs = runs;
            }
        }

        private static bool Unreachable(Exception error) =>
            error is HttpRequestException or TaskCanceledException or InvalidDataException or IOException;

        private void Lost(Exception error)
        {
            Connected = false;
            ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"[Runs] The run server did not answer: {error.Message}");
        }
    }
}
