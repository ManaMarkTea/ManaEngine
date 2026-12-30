using System.Text.Json.Nodes;

namespace Mana.Code.Recording
{
    /// <summary>
    /// What whoever runs a run server has decided about it: runs taken down, drivers given another name, drivers turned away.
    /// Runs taken down stay in the store and can be put back until their week is cleared away. A decision about a driver goes
    /// by their key, so it outlasts a new name of theirs, but not a new profile. Safe to use from several threads.
    /// </summary>
    public sealed class ManaRunModeration
    {
        private readonly ManaRunStore _store;
        private readonly ManaRunAwards? _awards;
        private readonly string _file;
        private readonly object _sync = new();
        private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
        // The name they were last seen with, so that a list of them can be read.
        private readonly Dictionary<string, string> _blocked = new(StringComparer.Ordinal);

        /// <param name="store">The runs decided about.</param>
        /// <param name="awards">Settled again when a finished week's runs change; null when none are kept.</param>
        /// <param name="file">Where the decisions are kept. A damaged one throws rather than being written over.</param>
        public ManaRunModeration(ManaRunStore store, ManaRunAwards? awards, string file)
        {
            _store = store;
            _awards = awards;
            _file = Path.GetFullPath(file);
            if (!File.Exists(_file))
            {
                return;
            }
            var root = JsonNode.Parse(File.ReadAllText(_file))!;
            Read(root["names"]!.AsObject(), _names);
            Read(root["blocked"]!.AsObject(), _blocked);
        }

        /// <summary>Drivers whose name was chosen for them, by player.</summary>
        public IReadOnlyDictionary<string, string> Names
        {
            get
            {
                lock (_sync)
                {
                    return new Dictionary<string, string>(_names);
                }
            }
        }

        /// <summary>Drivers turned away, by player, with the name they had.</summary>
        public IReadOnlyDictionary<string, string> Blocked
        {
            get
            {
                lock (_sync)
                {
                    return new Dictionary<string, string>(_blocked);
                }
            }
        }

        public bool IsBlocked(string player)
        {
            lock (_sync)
            {
                return _blocked.ContainsKey(player);
            }
        }

        /// <summary>A player has become another: a name chosen for them follows, unless one was chosen for the other too.</summary>
        public void Reassign(string from, string to)
        {
            lock (_sync)
            {
                if (_names.Remove(from, out var name))
                {
                    _names.TryAdd(to, name);
                    Save();
                    _store.Rename(to, _names[to]);
                }
            }
        }

        /// <summary>
        /// Keeps a run as <see cref="ManaRunStore.Add"/> does, under the name chosen for its driver if there is one. Null for a
        /// driver who is turned away.
        /// </summary>
        public ManaRun? Add(ManaRun run)
        {
            lock (_sync)
            {
                if (_blocked.ContainsKey(run.Player))
                {
                    return null;
                }
                if (_names.TryGetValue(run.Player, out var name))
                {
                    run = run with { Name = name };
                }
                return _store.Add(run);
            }
        }

        /// <summary>Takes a run down; false when there is no such run.</summary>
        public bool Remove(string board, string id) => Settled(board, _store.Remove(board, id));

        /// <summary>Puts a run back; false when there is none to put back.</summary>
        public bool Restore(string board, string id) => Settled(board, _store.Restore(board, id));

        /// <summary>Gives a driver another name, on the runs they have and on every one to come; false when nothing is left of the name.</summary>
        public bool Rename(string player, string name)
        {
            name = ManaRun.Clean(name, ManaRun.MaxNameLength);
            if (name.Length == 0 || !ManaRun.IsId(player))
            {
                return false;
            }
            lock (_sync)
            {
                _names[player] = name;
                if (_blocked.ContainsKey(player))
                {
                    _blocked[player] = name;
                }
                Save();
                _store.Rename(player, name);
            }
            return true;
        }

        /// <summary>Lets a driver choose their own name again; the runs they have keep the one they were given.</summary>
        public void Unname(string player)
        {
            lock (_sync)
            {
                if (_names.Remove(player))
                {
                    Save();
                }
            }
        }

        /// <summary>Takes down everything a driver has and takes nothing more from them.</summary>
        public bool Block(string player)
        {
            if (!ManaRun.IsId(player))
            {
                return false;
            }
            lock (_sync)
            {
                var name = "";
                var theirs = _store.Boards().SelectMany(board => _store.List(board)).Where(run => run.Player == player).ToList();
                if (theirs.Count > 0)
                {
                    name = theirs.MaxBy(run => run.When)!.Name;
                }
                _blocked.TryAdd(player, name);
                Save();
                foreach (var run in theirs)
                {
                    Remove(run.Board, run.Id);
                }
            }
            return true;
        }

        /// <summary>Takes a driver's runs again. Those taken down stay down until each is put back.</summary>
        public void Unblock(string player)
        {
            lock (_sync)
            {
                if (_blocked.Remove(player))
                {
                    Save();
                }
            }
        }

        private bool Settled(string board, bool changed)
        {
            if (changed)
            {
                _awards?.Settle(board);
            }
            return changed;
        }

        private static void Read(JsonObject from, Dictionary<string, string> into)
        {
            foreach (var (player, name) in from)
            {
                into[player] = name!.GetValue<string>();
            }
        }

        private void Save()
        {
            static JsonObject Written(Dictionary<string, string> from)
            {
                var all = new JsonObject();
                foreach (var (player, name) in from.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                {
                    all[player] = name;
                }
                return all;
            }
            File.WriteAllText(_file + ".tmp", new JsonObject { ["names"] = Written(_names), ["blocked"] = Written(_blocked) }.ToJsonString());
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
    }
}
