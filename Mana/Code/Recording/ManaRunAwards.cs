using System.Text.Json.Nodes;
using Mana.Code.Networking;

namespace Mana.Code.Recording
{
    /// <summary>How often a player finished a week first, second and third.</summary>
    public readonly record struct ManaRunMedals(int Gold, int Silver, int Bronze)
    {
        public int Total => Gold + Silver + Bronze;
    }

    /// <summary>
    /// The first three of every finished week, kept for good after the week's runs are gone. The server calls
    /// <see cref="Close"/> now and then: it settles the weeks that are over and clears away the old ones.
    /// </summary>
    public sealed class ManaRunAwards
    {
        // ---- Tuning ----
        private const int Places = 3;
        /// <summary>After a week ends, how long runs driven offline in it still count, seconds.</summary>
        public const long Grace = 24 * 3600;
        /// <summary>After a week ends, how long its runs can still be watched, seconds.</summary>
        public const long Keep = 14 * 24 * 3600;

        private readonly ManaRunStore _store;
        private readonly string _file;
        private readonly object _sync = new();
        private readonly List<Award> _awards = new();
        private readonly HashSet<string> _closed = new(StringComparer.Ordinal);

        private readonly record struct Award(string Board, int Place, string Player, string Name, float Seconds);

        /// <param name="store">Whose finished weeks are settled.</param>
        /// <param name="file">Where they are kept. A damaged one throws rather than being written over.</param>
        public ManaRunAwards(ManaRunStore store, string file)
        {
            _store = store;
            _file = Path.GetFullPath(file);
            if (!File.Exists(_file))
            {
                return;
            }
            var root = JsonNode.Parse(File.ReadAllText(_file))!;
            foreach (var award in root["awards"]!.AsArray())
            {
                _awards.Add(new Award(award!["board"]!.GetValue<string>(), award["place"]!.GetValue<int>(), award["player"]!.GetValue<string>(),
                    award["name"]!.GetValue<string>(), (float)award["seconds"]!.GetValue<double>()));
            }
            foreach (var board in root["closed"]!.AsArray())
            {
                _closed.Add(board!.GetValue<string>());
            }
        }

        /// <summary>Awards every week that is over and not settled yet, then drops the runs of weeks long gone.</summary>
        public void Close(long now)
        {
            lock (_sync)
            {
                var over = new List<string>();
                var changed = false;
                foreach (var board in _store.Boards())
                {
                    if (!ManaRunSeason.Read(board, out _, out var week) || now < ManaRunSeason.Ends(week) + Grace)
                    {
                        continue;
                    }
                    if (_closed.Add(board))
                    {
                        changed = true;
                        Give(board);
                    }
                    if (now >= ManaRunSeason.Ends(week) + Keep)
                    {
                        over.Add(board);
                    }
                }
                if (changed)
                {
                    Save();
                }
                // Only once the awards are safely on disk.
                foreach (var board in over)
                {
                    _store.Drop(board);
                }
            }
        }

        /// <summary>Awards a finished week again, after its runs were changed by hand. A week still on is left for <see cref="Close"/>.</summary>
        public void Settle(string board)
        {
            lock (_sync)
            {
                if (!_closed.Contains(board))
                {
                    return;
                }
                _awards.RemoveAll(award => award.Board == board);
                Give(board);
                Save();
            }
        }

        /// <summary>Gives a player's medals to another. For a week both won in, the better of the two is kept.</summary>
        public void Reassign(string from, string to)
        {
            lock (_sync)
            {
                if (!_awards.Any(award => award.Player == from))
                {
                    return;
                }
                foreach (var theirs in _awards.Where(award => award.Player == from).ToList())
                {
                    _awards.Remove(theirs);
                    var other = _awards.FindIndex(award => award.Player == to && award.Board == theirs.Board);
                    if (other < 0)
                    {
                        _awards.Add(theirs with { Player = to });
                    }
                    else if (theirs.Place < _awards[other].Place)
                    {
                        _awards[other] = theirs with { Player = to };
                    }
                }
                Save();
            }
        }

        private void Give(string board)
        {
            var place = 0;
            foreach (var run in _store.List(board).DistinctBy(run => run.Player).Take(Places))
            {
                place++;
                _awards.Add(new Award(board, place, run.Player, run.Name, run.Seconds));
            }
        }

        /// <summary>Every awarded player of a game's boards.</summary>
        public Dictionary<string, ManaRunMedals> Of(string game)
        {
            var medals = new Dictionary<string, ManaRunMedals>(StringComparer.Ordinal);
            lock (_sync)
            {
                foreach (var award in _awards)
                {
                    if (ManaRun.GameOf(award.Board) != game)
                    {
                        continue;
                    }
                    medals.TryGetValue(award.Player, out var won);
                    switch (award.Place)
                    {
                        case 1:
                            won = won with { Gold = won.Gold + 1 };
                            break;
                        case 2:
                            won = won with { Silver = won.Silver + 1 };
                            break;
                        default:
                            won = won with { Bronze = won.Bronze + 1 };
                            break;
                    }
                    medals[award.Player] = won;
                }
            }
            return medals;
        }

        private void Save()
        {
            var awards = new JsonArray();
            foreach (var award in _awards)
            {
                awards.Add((JsonNode)new JsonObject
                {
                    ["board"] = award.Board, ["place"] = award.Place, ["player"] = award.Player, ["name"] = award.Name, ["seconds"] = (double)award.Seconds
                });
            }
            var closed = new JsonArray();
            foreach (var board in _closed.Order(StringComparer.Ordinal))
            {
                closed.Add((JsonNode)board);
            }
            File.WriteAllText(_file + ".tmp", new JsonObject { ["awards"] = awards, ["closed"] = closed }.ToJsonString());
            File.Move(_file + ".tmp", _file, overwrite: true);
        }

        public static byte[] Write(IReadOnlyDictionary<string, ManaRunMedals> medals)
        {
            var writer = new ManaNetWriter(medals.Count * 40 + 16);
            writer.WriteInt(medals.Count);
            foreach (var (player, won) in medals)
            {
                writer.WriteString(player);
                writer.WriteInt(won.Gold);
                writer.WriteInt(won.Silver);
                writer.WriteInt(won.Bronze);
            }
            return writer.ToArray();
        }

        public static Dictionary<string, ManaRunMedals> Read(byte[] bytes)
        {
            var medals = new Dictionary<string, ManaRunMedals>(StringComparer.Ordinal);
            var reader = new ManaNetReader(bytes);
            try
            {
                var count = reader.ReadInt();
                for (var i = 0; i < count; i++)
                {
                    medals[reader.ReadString()] = new ManaRunMedals(reader.ReadInt(), reader.ReadInt(), reader.ReadInt());
                }
            }
            catch (EndOfStreamException error)
            {
                throw new InvalidDataException("Awards cut short.", error);
            }
            return medals;
        }
    }
}
