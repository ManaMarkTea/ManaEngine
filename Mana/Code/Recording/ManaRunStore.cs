using Mana.Code.Networking;

namespace Mana.Code.Recording
{
    /// <summary>
    /// Runs kept in a folder, one file each, ranked fastest first. The server keeps everyone's with it and a game keeps its
    /// player's own. Safe to use from several threads.
    /// </summary>
    public sealed class ManaRunStore
    {
        public const int MaxRunsPerBoard = 2000;
        public const int MaxBoards = 1000;
        /// <summary>One player's fastest are kept, so nobody crowds the others off a board.</summary>
        public const int MaxRunsPerPlayer = 50;

        private readonly string _folder;
        private readonly long _maxBytes;
        private readonly object _sync = new();
        private readonly Dictionary<string, List<ManaRun>> _boards = new(StringComparer.Ordinal);
        private long _bytes;

        /// <param name="folder">Made if it is not there.</param>
        /// <param name="maxBytes">The most the whole folder may hold; a run that would pass it is refused.</param>
        public ManaRunStore(string folder, long maxBytes = 4L * 1024 * 1024 * 1024)
        {
            _folder = Path.GetFullPath(folder);
            _maxBytes = maxBytes;
            Directory.CreateDirectory(_folder);
            _bytes = new DirectoryInfo(_folder).EnumerateFiles("*.run", SearchOption.AllDirectories).Sum(file => file.Length);
        }

        /// <summary>
        /// Keeps a run whose player is already a <see cref="ManaRun.PlayerKey"/>, and returns it with its id: null when there is
        /// no room. A full board, or a player with
        /// <see cref="MaxRunsPerPlayer"/> on it, makes room by letting go of the slowest.
        /// </summary>
        public ManaRun? Add(ManaRun run)
        {
            run = run.Identified();
            lock (_sync)
            {
                if (!_boards.ContainsKey(run.Board) && !Directory.Exists(FolderOf(run.Board))
                    && Directory.EnumerateDirectories(_folder).Count() >= MaxBoards)
                {
                    return null;
                }
                var board = Board(run.Board);
                if (board.Any(kept => kept.Id == run.Id))
                {
                    return run;
                }
                var bytes = run.ToBytes();
                var theirs = board.Where(kept => kept.Player == run.Player).ToList();
                if (theirs.Count >= MaxRunsPerPlayer || board.Count >= MaxRunsPerBoard)
                {
                    var slowest = board[^1];
                    if (theirs.Count >= MaxRunsPerPlayer)
                    {
                        slowest = theirs[^1];
                    }
                    if (slowest.Seconds <= run.Seconds)
                    {
                        return null;
                    }
                    var old = new FileInfo(FileOf(run.Board, slowest.Id));
                    if (old.Exists)
                    {
                        _bytes -= old.Length;
                        old.Delete();
                    }
                    board.Remove(slowest);
                }
                if (_bytes + bytes.Length > _maxBytes)
                {
                    return null;
                }
                Directory.CreateDirectory(FolderOf(run.Board));
                var path = FileOf(run.Board, run.Id);
                // Whole or not at all: a crash part way leaves no broken run behind.
                File.WriteAllBytes(path + ".tmp", bytes);
                File.Move(path + ".tmp", path, overwrite: true);
                _bytes += bytes.Length;
                board.Add(run.Summary());
                board.Sort(Rank);
                return run;
            }
        }

        /// <summary>Every run on a board, fastest first, without their recordings.</summary>
        public IReadOnlyList<ManaRun> List(string board)
        {
            if (!ManaRun.IsBoard(board))
            {
                return [];
            }
            lock (_sync)
            {
                if (!_boards.ContainsKey(board) && !Directory.Exists(FolderOf(board)))
                {
                    return [];
                }
                return Board(board).ToArray();
            }
        }

        /// <summary>Every board there is.</summary>
        public IReadOnlyList<string> Boards()
        {
            lock (_sync)
            {
                return Directory.EnumerateDirectories(_folder).Select(path => Path.GetFileName(path)).Where(ManaRun.IsBoard).ToArray();
            }
        }

        /// <summary>Deletes a board with all its runs.</summary>
        public void Drop(string board)
        {
            if (!ManaRun.IsBoard(board))
            {
                return;
            }
            lock (_sync)
            {
                _boards.Remove(board);
                var folder = new DirectoryInfo(FolderOf(board));
                if (!folder.Exists)
                {
                    return;
                }
                foreach (var file in folder.EnumerateFiles("*.run").ToList())
                {
                    _bytes -= file.Length;
                    file.Delete();
                }
                // Anything else in there is not ours to delete.
                if (!folder.EnumerateFileSystemInfos().Any())
                {
                    folder.Delete();
                }
            }
        }

        /// <summary>Drops the boards of weeks before this one.</summary>
        public void DropBefore(int week)
        {
            foreach (var board in Boards())
            {
                if (ManaRunSeason.Read(board, out _, out var its) && its < week)
                {
                    Drop(board);
                }
            }
        }

        /// <summary>One run with its recording, or null.</summary>
        public ManaRun? Get(string board, string id)
        {
            if (!ManaRun.IsBoard(board) || !ManaRun.IsId(id))
            {
                return null;
            }
            lock (_sync)
            {
                return ReadFile(FileOf(board, id));
            }
        }

        /// <summary>Faster first; of equal times the earlier, as whoever set it first holds it.</summary>
        public static int Rank(ManaRun a, ManaRun b)
        {
            var order = a.Seconds.CompareTo(b.Seconds);
            if (order == 0)
            {
                order = a.When.CompareTo(b.When);
            }
            if (order == 0)
            {
                order = string.CompareOrdinal(a.Id, b.Id);
            }
            return order;
        }

        private string FolderOf(string board) => Path.Combine(_folder, board);

        private string FileOf(string board, string id) => Path.Combine(_folder, board, id + ".run");

        private List<ManaRun> Board(string board)
        {
            if (_boards.TryGetValue(board, out var known))
            {
                return known;
            }
            var runs = new List<ManaRun>();
            if (Directory.Exists(FolderOf(board)))
            {
                foreach (var path in Directory.EnumerateFiles(FolderOf(board), "*.run"))
                {
                    if (ReadFile(path) is { } run)
                    {
                        runs.Add(run.Summary());
                    }
                }
            }
            runs.Sort(Rank);
            _boards[board] = runs;
            return runs;
        }

        // A damaged file is skipped, never deleted: it may be worth looking at.
        private static ManaRun? ReadFile(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }
                return ManaRun.Read(new ManaNetReader(File.ReadAllBytes(path))) with { Id = Path.GetFileNameWithoutExtension(path) };
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
