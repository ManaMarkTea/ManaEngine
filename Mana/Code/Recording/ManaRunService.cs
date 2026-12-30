using System.Net;
using Mana.Code.Networking;

namespace Mana.Code.Recording
{
    /// <summary>
    /// What a run server answers, apart from the web server carrying it (<c>ManaRelay</c> does; a test can without a port).
    /// <c>GET board</c> lists its runs, <c>GET board/id</c> is one with its recording, <c>POST board</c> keeps one
    /// and answers with its player's place (<see cref="ManaRunStanding"/>).
    /// <para>
    /// Given its courses, it takes runs only on those, only in the week that is on, and only when the recording is a possible
    /// drive in the time claimed (<see cref="ManaRunCourse"/>). Without them any time is believed.
    /// </para>
    /// </summary>
    /// <param name="store">Where the runs are kept.</param>
    /// <param name="courses">By the course part of a board's name, or null to take any board.</param>
    /// <param name="awards">The finished weeks' winners, if they are kept.</param>
    /// <param name="refused">Told why a run was turned away.</param>
    /// <param name="moderation">What was decided about runs and drivers by hand, if anything is.</param>
    /// <param name="current">The secret a player goes by now, given the game and the one sent: a linked device may not have heard yet.</param>
    public sealed class ManaRunService(ManaRunStore store, IReadOnlyDictionary<string, ManaRunCourse>? courses = null, ManaRunAwards? awards = null,
        Action<string>? refused = null, ManaRunModeration? moderation = null, Func<string, string, string>? current = null)
    {
        public const int MaxBodyBytes = ManaRun.MaxDataBytes + 8 * 1024;
        /// <summary>How far ahead of the server a player's clock may be.</summary>
        private const long ClockSlackSeconds = 24 * 3600;
        private const int MinSecretLength = 16;

        public (HttpStatusCode Status, byte[] Body) List(string board)
        {
            if (!ManaRun.IsBoard(board))
            {
                return (HttpStatusCode.BadRequest, []);
            }
            return (HttpStatusCode.OK, ManaRun.WriteList(store.List(board)));
        }

        public (HttpStatusCode Status, byte[] Body) Get(string board, string id)
        {
            if (store.Get(board, id) is not { } run)
            {
                return (HttpStatusCode.NotFound, []);
            }
            return (HttpStatusCode.OK, run.ToBytes());
        }

        public (HttpStatusCode Status, byte[] Body) Awards(string game)
        {
            if (awards == null)
            {
                return (HttpStatusCode.NotFound, []);
            }
            return (HttpStatusCode.OK, ManaRunAwards.Write(awards.Of(game)));
        }

        private string? Problem(ManaRun run, long now)
        {
            if (courses == null)
            {
                return null;
            }
            if (!ManaRunSeason.Read(run.Board, out var course, out var week) || !courses.TryGetValue(course, out var known))
            {
                return "no such course";
            }
            if (now + ClockSlackSeconds < ManaRunSeason.Starts(week) || now >= ManaRunSeason.Ends(week) + ManaRunAwards.Grace)
            {
                return "not this week's board";
            }
            // One at a time: unpacking a recording takes far more memory than sending it did.
            lock (courses)
            {
                return known.Problem(run);
            }
        }

        public (HttpStatusCode Status, byte[] Body) Add(string board, byte[] body)
        {
            if (body.Length > MaxBodyBytes)
            {
                return (HttpStatusCode.RequestEntityTooLarge, []);
            }
            ManaRun run;
            try
            {
                run = ManaRun.Read(new ManaNetReader(body));
            }
            catch (InvalidDataException)
            {
                return (HttpStatusCode.BadRequest, []);
            }
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (run.Board != board || run.Player.Length < MinSecretLength || run.When > now + ClockSlackSeconds)
            {
                return (HttpStatusCode.BadRequest, []);
            }
            if (Problem(run, now) is { } problem)
            {
                refused?.Invoke($"{board}: {run.Seconds:0.000} s refused, {problem}");
                return (HttpStatusCode.UnprocessableEntity, []);
            }
            // The secret goes no further than this line: only its key is kept or shown.
            var player = ManaRun.PlayerKey(current?.Invoke(ManaRun.GameOf(board), run.Player) ?? run.Player);
            // Anyone may download a run to race it. Nobody else drives the same one to the last digit at every split.
            if (run.Splits.Length > 0 && store.List(board).Any(kept => kept.Player != player && kept.Seconds == run.Seconds && kept.Splits.SequenceEqual(run.Splits)))
            {
                refused?.Invoke($"{board}: {run.Seconds:0.000} s refused, a copy of another driver's run");
                return (HttpStatusCode.UnprocessableEntity, []);
            }
            run = run with { Player = player };
            ManaRun? added;
            if (moderation != null)
            {
                added = moderation.Add(run);
            }
            else
            {
                added = store.Add(run);
            }
            if (added == null)
            {
                return (HttpStatusCode.Conflict, []);
            }
            return (HttpStatusCode.OK, ManaRunStanding.Of(store.List(board), player)?.ToBytes() ?? []);
        }
    }
}
