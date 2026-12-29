using Mana.Code.Networking;

namespace Mana.Code.Recording
{
    /// <summary>
    /// Where a player stands on a board, as the server answers when it takes a run: each player counts once, by their fastest.
    /// </summary>
    /// <param name="Place">1 is the fastest.</param>
    /// <param name="Players">Everyone on the board.</param>
    /// <param name="Top">The fastest players' best runs in order, without recordings.</param>
    public sealed record ManaRunStanding(int Place, int Players, IReadOnlyList<ManaRun> Top)
    {
        public const int TopCount = 10;

        /// <summary>The standing of a player in a list of runs, fastest first; null when they have none there.</summary>
        public static ManaRunStanding? Of(IReadOnlyList<ManaRun> ranked, string player)
        {
            var best = ranked.DistinctBy(run => run.Player).ToList();
            var place = best.FindIndex(run => run.Player == player) + 1;
            if (place == 0)
            {
                return null;
            }
            return new ManaRunStanding(place, best.Count, best.Take(TopCount).ToArray());
        }

        public byte[] ToBytes()
        {
            var writer = new ManaNetWriter(8);
            writer.WriteInt(Place);
            writer.WriteInt(Players);
            return [.. writer.ToArray(), .. ManaRun.WriteList(Top)];
        }

        /// <summary>Null when there is none in the answer, as from a server older than this.</summary>
        public static ManaRunStanding? Read(byte[] bytes)
        {
            if (bytes.Length < 8)
            {
                return null;
            }
            var reader = new ManaNetReader(bytes);
            var place = reader.ReadInt();
            var players = reader.ReadInt();
            if (place < 1 || players < place)
            {
                throw new InvalidDataException("A place that is not on the board.");
            }
            return new ManaRunStanding(place, players, ManaRun.ReadList(bytes[8..]));
        }
    }
}
