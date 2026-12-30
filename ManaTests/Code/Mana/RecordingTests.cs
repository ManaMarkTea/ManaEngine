using System.Net;
using System.Numerics;
using System.Text.Json.Nodes;
using Mana.Code.Networking;
using Mana.Code.Recording;
using Mana.Code.Saving;
using ManaUI;

namespace ManaTests;

/// <summary>Recordings and their playback clock, runs kept and ranked in a folder and by a server, and a player's saved progress.</summary>
public static class RecordingChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        var folder = Path.Combine(Path.GetTempPath(), "mana-recording-" + Guid.NewGuid().ToString("N"));
        try
        {
            Recording(check);
            Playback(check);
            Store(Path.Combine(folder, "store"), check);
            Moderation(Path.Combine(folder, "moderation"), check);
            AdminLogin(check);
            Filter(check);
            Standings(check);
            Server(folder, check).GetAwaiter().GetResult();
            Seasons(Path.Combine(folder, "seasons"), check);
            Course(check);
            Saves(Path.Combine(folder, "saves"), check);
            Profiles(Path.Combine(folder, "profiles"), check);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }

    private static ManaRecording<Vector3> Path3() => new(Vector3.Lerp, (a, b) => Vector3.Distance(a, b) > 50);

    private static void Write(ManaNetWriter writer, Vector3 value)
    {
        writer.WriteInt((int)MathF.Round(value.X * 100));
        writer.WriteInt((int)MathF.Round(value.Y * 100));
        writer.WriteInt((int)MathF.Round(value.Z * 100));
    }

    private static Vector3 Read(ManaNetReader reader) => new Vector3(reader.ReadInt(), reader.ReadInt(), reader.ReadInt()) / 100;

    private static void Recording(Action<string, bool, string> check)
    {
        var path = Path3();
        check("an empty recording has nothing to show", !path.Sample(1, out _) && path.Duration == 0, "");
        for (var i = 0; i < 1800; i++)
        {
            var t = i / 15f;
            path.Add(t, new Vector3(t * 20, MathF.Sin(t), 200 * MathF.Sin(t * 0.1f)));
        }
        path.Add(3, Vector3.One);
        check("a state no later than the last is dropped", path.Count == 1800, $"{path.Count}");
        path.Sample(10.02f, out var between);
        check("states blend between recorded moments", MathF.Abs(between.X - 200.4f) < 0.01f, $"{between}");
        path.Sample(-5, out var before);
        path.Sample(9999, out var after);
        check("before the start and after the end it holds still", before == path.Frames[0].State && after == path.Frames[^1].State, "");

        var packed = path.Pack(Write);
        var copy = Path3();
        copy.Unpack(packed, Read);
        var worst = 0f;
        for (var t = 0f; t < path.Duration; t += 0.37f)
        {
            path.Sample(t, out var a);
            copy.Sample(t, out var b);
            worst = MathF.Max(worst, Vector3.Distance(a, b));
        }
        check("two minutes pack small and come back the same", packed.Length < 16000 && worst < 0.03f, $"{packed.Length} bytes, {worst:0.000} m off");

        var jump = Path3();
        jump.Add(0, Vector3.Zero);
        jump.Add(1, new Vector3(100, 0, 0));
        jump.Sample(0.9f, out var held);
        check("a jump is cut to, not slid through", held == Vector3.Zero, $"{held}");

        var refused = 0;
        var damaged = new[] { [], new byte[] { 9, 1, 2 }, packed[..(packed.Length / 2)], [1, 255, 255, 255, 127, 255, 255, 255, 127, 0] };
        foreach (var bad in damaged)
        {
            try
            {
                copy.Unpack(bad, Read);
            }
            catch (InvalidDataException)
            {
                refused++;
            }
        }
        check("damaged recordings are refused, and leave nothing half read", refused == damaged.Length && copy.Count == 0, $"{refused}/{damaged.Length}");
    }

    private static void Playback(Action<string, bool, string> check)
    {
        var clock = new ManaPlayback();
        clock.Reset(10);
        clock.Tick(2);
        clock.Speed = 4;
        clock.Tick(1);
        check("playback runs at any speed", clock.Time == 6, $"{clock.Time}");
        clock.Seek(3);
        clock.Playing = false;
        clock.Tick(5);
        check("a paused scrubber stays where it is put", clock.Time == 3, $"{clock.Time}");
        clock.Seek(99);
        clock.Resize(8);
        check("the scrubber stays within a shorter replay", clock.Time == 8 && clock.AtEnd, $"{clock.Time}");
        clock.Toggle();
        check("play from the end starts again", clock.Time == 0 && clock.Playing, "");
        clock.Tick(100);
        check("playback stops at the end", clock.Time == 8 && !clock.Playing, "");
        clock.Reset(0);
        clock.Tick(1);
        clock.Resize(8);
        clock.Speed = 1;
        clock.Tick(2);
        check("opened with nothing to play, it plays from the start once a recording arrives", clock.Time == 2 && clock.Playing, $"{clock.Time}");
    }

    private static ManaRun Finished(string player, float seconds, long when = 1000, string board = "test-stage") => new()
    {
        Board = board, Player = player, Name = player, Seconds = seconds, When = when, Tag = "car", Splits = [1, 2], Data = [1, 2, 3, (byte)seconds]
    };

    private static void Store(string folder, Action<string, bool, string> check)
    {
        var store = new ManaRunStore(folder);
        store.Add(Finished("slow", 90));
        var fast = store.Add(Finished("fast", 60))!;
        store.Add(Finished("later", 60, when: 2000));
        store.Add(Finished("fast", 60));
        store.Add(Finished("other", 5, board: "elsewhere"));
        var names = string.Join(",", store.List("test-stage").Select(run => run.Name));
        check("runs rank by time, then by who was first, each kept once", names == "fast,later,slow", names);
        check("lists come without recordings, one run with its own", store.List("test-stage")[0].Data.Length == 0 && store.Get("test-stage", fast.Id)?.Data.Length == 4, "");
        File.WriteAllText(Path.Combine(folder, "test-stage", new string('a', 32) + ".run"), "damaged");
        var again = new ManaRunStore(folder);
        check("runs are still there after a restart, and a damaged file is skipped", again.List("test-stage").Count == 3, $"{again.List("test-stage").Count}");
        check("a board or id cannot name a path outside the folder",
            again.List("../test-stage").Count == 0 && again.Get("..", fast.Id) == null && again.Get("test-stage", "../" + fast.Id) == null, "");
        for (var i = 0; i < ManaRunStore.MaxRunsPerPlayer + 5; i++)
        {
            again.Add(Finished("busy", 200 - i, board: "busy"));
        }
        again.Add(Finished("quiet", 500, board: "busy"));
        var busy = again.List("busy");
        check("one player's many runs keep only their fastest, and push nobody else off",
            busy.Count == ManaRunStore.MaxRunsPerPlayer + 1 && busy[^1].Name == "quiet" && busy[^2].Seconds == 195, $"{busy.Count}, slowest of theirs {busy[^2].Seconds}");
        var full = new ManaRunStore(Path.Combine(folder, "small"), maxBytes: 100);
        check("a full folder refuses more", full.Add(Finished("a", 5)) != null && full.Add(Finished("b", 6)) == null, "");
    }

    private static void Moderation(string folder, Action<string, bool, string> check)
    {
        const string stage = "test-stage-w1";
        var store = new ManaRunStore(folder);
        var awards = new ManaRunAwards(store, Path.Combine(folder, "awards.json"));
        var file = Path.Combine(folder, "moderation.json");
        var moderation = new ManaRunModeration(store, awards, file);
        var service = new ManaRunService(store, awards: awards, moderation: moderation);
        var rude = new string('r', 32);
        var fair = new string('f', 32);
        byte[] Sent(string secret, float seconds, string name) => (Finished(secret, seconds, board: stage) with { Name = name }).ToBytes();
        service.Add(stage, Sent(rude, 50, "Rude"));
        service.Add(stage, Sent(rude, 55, "Rude"));
        service.Add(stage, Sent(fair, 60, "Fair"));
        awards.Close(ManaRunSeason.Ends(1) + ManaRunAwards.Grace);
        var rudeKey = ManaRun.PlayerKey(rude);
        var fairKey = ManaRun.PlayerKey(fair);
        string Names() => string.Join(",", store.List(stage).Select(run => $"{run.Name} {run.Seconds:0}"));

        var fastest = store.List(stage)[0].Id;
        check("a run is taken down, and the medals of its finished week with it", moderation.Remove(stage, fastest) && Names() == "Rude 55,Fair 60"
            && store.Get(stage, fastest) == null && awards.Of("test")[rudeKey].Gold == 1 && store.ListRemoved(stage).Count == 1, Names());
        check("its driver's game cannot send it back, even under a new name", service.Add(stage, Sent(rude, 50, "Rude")).Status == HttpStatusCode.Conflict
            && service.Add(stage, Sent(rude, 50, "Another")).Status == HttpStatusCode.Conflict && Names() == "Rude 55,Fair 60", Names());
        var again = new ManaRunStore(folder);
        check("it stays down after a restart", again.List(stage).Count == 2 && again.ListRemoved(stage).Count == 1, "");

        check("a renamed driver's runs all change", moderation.Rename(rudeKey, " Nice\n") && Names() == "Nice 55,Fair 60" && store.ListRemoved(stage)[0].Name == "Nice", Names());
        var renamed = store.Get(stage, store.List(stage)[0].Id)!;
        check("and still are what their ids say", renamed.Identified().Id == store.List(stage)[0].Id && renamed.Data.Length == 4, "");
        service.Add(stage, Sent(rude, 55, "Rude"));
        service.Add(stage, Sent(rude, 52, "Rude"));
        check("later runs get the name too, and one sent again is not kept twice", Names() == "Nice 52,Nice 55,Fair 60", Names());
        check("a name with nothing in it is refused", !moderation.Rename(rudeKey, " \n "), "");

        check("a run can be put back", moderation.Restore(stage, store.ListRemoved(stage)[0].Id) && Names() == "Nice 50,Nice 52,Nice 55,Fair 60" && store.ListRemoved(stage).Count == 0, Names());
        moderation.Block(rudeKey);
        check("a blocked driver has no runs, no medals and no way to send more", Names() == "Fair 60" && service.Add(stage, Sent(rude, 40, "Rude")).Status == HttpStatusCode.Conflict
            && !awards.Of("test").ContainsKey(rudeKey) && awards.Of("test")[fairKey].Gold == 1, Names());
        var kept = new ManaRunModeration(new ManaRunStore(folder), null, file);
        check("decisions outlast a restart", kept.Names[rudeKey] == "Nice" && kept.Blocked[rudeKey] == "Nice", "");
        moderation.Unblock(rudeKey);
        moderation.Unname(rudeKey);
        service.Add(stage, Sent(rude, 40, "Rude"));
        check("and can be taken back", Names() == "Rude 40,Fair 60" && store.ListRemoved(stage).Count == 3, Names());
        check("a board, run or driver that is not one changes nothing", !moderation.Remove("../x", fastest) && !moderation.Remove(stage, "../" + fastest)
            && !moderation.Restore(stage, new string('a', 32)) && !moderation.Block("nobody") && !moderation.Rename("nobody", "x"), "");
        store.Drop(stage);
        check("a week cleared away takes its removed runs with it", !Directory.Exists(Path.Combine(folder, stage)), "");
    }

    private static void AdminLogin(Action<string, bool, string> check)
    {
        const string password = "a long test password";
        var line = ManaAdminLogin.Hash(password);
        var login = new ManaAdminLogin(line);
        check("only a salted hash of the password is kept", !line.Contains(password) && line != ManaAdminLogin.Hash(password), line);
        check("the right password opens a session, which ends", login.Open(password, "home", 1000, out var session) == ManaAdminLogin.Answer.Open && login.IsOpen(session, 1000)
            && !login.IsOpen(session, 1000 + ManaAdminLogin.Lasts), "");
        check("nothing else is a session", !login.IsOpen(null, 1000) && !login.IsOpen("", 1000) && !login.IsOpen(new string('0', 64), 1000), "");
        login.Close(session);
        check("signing out ends it at once", !login.IsOpen(session, 1000), "");
        var wrong = Enumerable.Range(0, ManaAdminLogin.GuessesEach).All(_ => login.Open("not it", "away", 1000, out var none) == ManaAdminLogin.Answer.Wrong && none == "");
        check("wrong guesses run out, for the right password too", wrong && login.Open(password, "away", 1000, out _) == ManaAdminLogin.Answer.Wait, "");
        check("but not for someone elsewhere, nor for ever", login.Open(password, "home", 1000, out _) == ManaAdminLogin.Answer.Open
            && login.Open(password, "away", 1000 + ManaAdminLogin.Stretch, out _) == ManaAdminLogin.Answer.Open, "");
        var refused = 0;
        foreach (var bad in new[] { "", "hello", "pbkdf2-sha256$1$AAAA$AAAA", line[..^8] })
        {
            try
            {
                _ = new ManaAdminLogin(bad);
            }
            catch (InvalidDataException)
            {
                refused++;
            }
        }
        check("a damaged password file is refused", refused == 4, $"{refused}");
        var tooShort = false;
        try
        {
            ManaAdminLogin.Hash("short");
        }
        catch (ArgumentException)
        {
            tooShort = true;
        }
        check("a short password is refused", tooShort, "");
    }

    /// <summary>Carries a client's calls straight to the server's rules, or to nobody while <see cref="Down"/>.</summary>
    private sealed class Wire(ManaRunService service) : HttpMessageHandler
    {
        public bool Down { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            if (Down)
            {
                throw new HttpRequestException("no route");
            }
            var parts = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
            (HttpStatusCode Status, byte[] Body) answer;
            if (request.Method == HttpMethod.Post)
            {
                answer = service.Add(parts[1], await request.Content!.ReadAsByteArrayAsync(stop));
            }
            else if (parts.Length == 2)
            {
                answer = service.List(parts[1]);
            }
            else
            {
                answer = service.Get(parts[1], parts[2]);
            }
            return new HttpResponseMessage(answer.Status) { Content = new ByteArrayContent(answer.Body) };
        }
    }

    private static void Filter(Action<string, bool, string> check)
    {
        string[] rude = ["fuck", "FUCK you", "fuuuuck", "f u c k", "f.u.c.k", "fu ck", "Sh1t", "$hit", "b1tch99", "Fück", "a55", "a s s", "Big Dick", "d1cks", "asshole", "Nigg3r", "xXpussyXx", "wanker77"];
        string[] fine = ["Anna", "Dickens", "Scunthorpe", "Classic Cass", "Therapist", "Push it", "Matsushita", "Niger", "Turbo 455", "Hancock", "Atwater", "Nazir", "Bass Player", "Mark", "Titan", "Essex", "Peacock", "Analog Kid",
            "Cumbria", "Grape Ape", "Raccoon", "Assassin", "Driver 1", "Zoë", "山田", "Shiitake", "Cockpit", ""];
        var missed = rude.Where(name => !ManaNameFilter.IsRude(name)).ToList();
        var wronged = fine.Where(ManaNameFilter.IsRude).ToList();
        check("rude names are caught, dressed up or not", missed.Count == 0, string.Join(", ", missed));
        check("and innocent ones are let be", wronged.Count == 0, string.Join(", ", wronged));
    }

    private static void Standings(Action<string, bool, string> check)
    {
        var runs = Enumerable.Range(1, 15).SelectMany(i => new[] { Finished($"p{i:00}", 60 + i).Identified(), Finished($"p{i:00}", 90 + i).Identified() }).ToList();
        runs.Sort(ManaRunStore.Rank);
        var standing = ManaRunStanding.Of(runs, "p12");
        var again = ManaRunStanding.Read(standing!.ToBytes());
        check("a driver past the top ten knows their place, each driver counted once", again is { Place: 12, Players: 15, Top.Count: ManaRunStanding.TopCount }
            && again.Top[9].Player == "p10", $"{again}");
        check("someone with no run has none, and an older server's empty answer is none", ManaRunStanding.Of(runs, "nobody") == null && ManaRunStanding.Read([]) == null, "");
    }

    private static async Task Server(string folder, Action<string, bool, string> check)
    {
        var service = new ManaRunService(new ManaRunStore(Path.Combine(folder, "server")));
        var wire = new Wire(service);
        var client = new ManaRunClient("http://test/runs", new HttpClient(wire));
        var annaSecret = new string('a', 32);
        var benSecret = new string('b', 32);
        var anna = new ManaRunBoard("test-stage", annaSecret, new ManaRunStore(Path.Combine(folder, "anna")), client);
        var ben = new ManaRunBoard("test-stage", benSecret, new ManaRunStore(Path.Combine(folder, "ben")), client);
        await anna.Submit(Finished("", 70) with { Name = "Anna" });
        await anna.Submit(Finished("", 75) with { Name = "Anna" });
        await ben.Submit(Finished("", 65) with { Name = "Ben" });
        check("the server answers with the driver's place", ben.Standing is { Place: 1, Players: 2 } && anna.Standing is { Place: 1, Players: 1 }, $"{ben.Standing} {anna.Standing}");
        check("and the fastest drivers, known at once", ben.Standing!.Top.Select(run => run.Name).SequenceEqual(["Ben", "Anna"]) && ben.Runs.Count == 2, $"{ben.Runs.Count}");
        await anna.Refresh();
        check("everyone's runs are ranked together", string.Join(",", anna.Runs.Select(run => run.Name)) == "Ben,Anna,Anna", string.Join(",", anna.Runs.Select(run => run.Name)));
        check("a leaderboard shows each player's best", string.Join(",", anna.Best.Select(run => run.Seconds)) == "65,70", "");
        check("a player's own runs are known by their key", anna.Runs.Count(run => run.Player == anna.Player) == 2, "");

        var id = anna.Runs[0].Id;
        var first = anna.Load(id);
        for (var i = 0; i < 200 && anna.Load(id) == null; i++)
        {
            await Task.Delay(5);
        }
        check("another player's recording is fetched when asked for", first == null && anna.Load(id)?.Data.Length == 4, "");
        var listed = System.Text.Encoding.UTF8.GetString(service.List("test-stage").Body) + System.Text.Encoding.UTF8.GetString(service.Get("test-stage", id).Body);
        check("nobody's secret is ever sent back", !listed.Contains(annaSecret) && !listed.Contains(benSecret), "");

        wire.Down = true;
        await ben.Submit(Finished("", 50) with { Name = "Ben" });
        await ben.Refresh();
        check("without a connection the run still counts here", ben.Runs[0].Seconds == 50 && !ben.Connected && ben.Standing == null, "");
        wire.Down = false;
        ben = new ManaRunBoard("test-stage", benSecret, new ManaRunStore(Path.Combine(folder, "ben")), client);
        await ben.Refresh();
        await anna.Refresh();
        check("a run driven offline is sent the next time", anna.Runs[0].Seconds == 50, $"{anna.Runs[0].Seconds}");

        for (var i = 0; i < 200 && ben.Load(ben.Runs[0].Id) == null; i++)
        {
            await Task.Delay(5);
        }
        var copied = ben.Load(ben.Runs[0].Id)! with { Name = "Anna" };
        var before = anna.Runs.Count;
        await anna.Submit(copied);
        check("another driver's run cannot be sent as one's own", anna.Standing == null && ManaRun.ReadList(service.List("test-stage").Body).Count == before, "");

        var honest = Finished(annaSecret, 40);
        HttpStatusCode Try(ManaRun run, string board = "test-stage") => service.Add(board, run.ToBytes()).Status;
        var count = ManaRun.ReadList(service.List("test-stage").Body).Count;
        check("bad runs are refused",
            Try(honest, "other-stage") == HttpStatusCode.BadRequest && Try(honest with { Seconds = -1 }) == HttpStatusCode.BadRequest
            && Try(honest with { Player = "short" }) == HttpStatusCode.BadRequest && Try(honest with { When = long.MaxValue }) == HttpStatusCode.BadRequest
            && Try(honest with { Board = "../x" }, "../x") == HttpStatusCode.BadRequest && service.Add("test-stage", [1, 2]).Status == HttpStatusCode.BadRequest
            && service.Add("test-stage", new byte[ManaRunService.MaxBodyBytes + 1]).Status == HttpStatusCode.RequestEntityTooLarge
            && ManaRun.ReadList(service.List("test-stage").Body).Count == count, "");
        Try(honest with { Name = "  A\u0007\nvery long name that goes on and on  " });
        var name = ManaRun.ReadList(service.List("test-stage").Body)[0].Name;
        check("names from strangers are cleaned", name == "Avery long name that goe", name);
    }

    private static void Seasons(string folder, Action<string, bool, string> check)
    {
        var monday = DateTimeOffset.Parse("2026-12-28T00:00:00Z").ToUnixTimeSeconds();
        var week = ManaRunSeason.Week(monday);
        var board = ManaRunSeason.Board("test-stage", week - 1);
        check("a week begins on Monday at midnight", ManaRunSeason.Week(monday - 1) == week - 1 && ManaRunSeason.Starts(week) == monday && ManaRunSeason.Ends(week - 1) == monday, $"{week}");
        check("a weekly board names its course and week, and others are left alone",
            ManaRunSeason.Read(board, out var course, out var read) && course == "test-stage" && read == week - 1
            && !ManaRunSeason.Read("test-stage", out _, out _) && !ManaRunSeason.Read("test-w07", out _, out _) && ManaRun.IsBoard(board), board);

        var store = new ManaRunStore(folder);
        foreach (var (player, seconds) in new[] { ("anna", 60f), ("anna", 61f), ("ben", 62f), ("cleo", 63f), ("dev", 64f) })
        {
            store.Add(Finished(player, seconds, board: board));
        }
        store.Add(Finished("dev", 50, board: "untimed"));
        var file = Path.Combine(folder, "awards.json");
        var awards = new ManaRunAwards(store, file);
        awards.Close(monday + 3600);
        check("a week is not settled while offline runs may still arrive", awards.Of("test").Count == 0, "");
        awards.Close(monday + ManaRunAwards.Grace);
        awards.Close(monday + ManaRunAwards.Grace + 3600);
        var won = awards.Of("test");
        check("the first three drivers win one medal each, once", won.Count == 3 && won["anna"] == new ManaRunMedals(1, 0, 0) && won["ben"].Silver == 1 && won["cleo"].Bronze == 1, $"{won.Count}");
        check("last week's runs can still be watched", store.List(board).Count == 5, "");
        awards.Close(monday + ManaRunAwards.Keep);
        check("old weeks are cleared, other boards are not", store.List(board).Count == 0 && store.Boards().Single() == "untimed", string.Join(",", store.Boards()));
        var again = new ManaRunAwards(new ManaRunStore(folder), file);
        check("medals outlive the runs and a restart", again.Of("test")["anna"].Gold == 1 && again.Of("other").Count == 0, "");
        var sent = ManaRunAwards.Read(ManaRunAwards.Write(again.Of("test")));
        check("medals are sent whole", sent.Count == 3 && sent["ben"] == won["ben"], "");
    }

    private static void Course(Action<string, bool, string> check)
    {
        // A straight kilometre with a gate half way, or another beside it.
        var course = ManaRunCourse.FromJson(new ManaRunCourse(50, [[new(0, 0, 10)], [new(500, 0, 10), new(500, 100, 10)], [new(1000, 0, 10)]]).ToJson());
        ManaRun Drive(Func<float, Vector3> at, float end = 40, float step = 0.1f)
        {
            var path = Path3();
            for (var t = 0f; t < end; t += step)
            {
                path.Add(t, at(t));
            }
            path.Add(end, at(end));
            return new ManaRun { Board = "test", Player = "p", Seconds = end, Splits = [end / 2, end], Data = path.Pack(Write) };
        }
        var honest = Drive(t => new Vector3(t * 25, 0, 0));
        check("an honest drive passes", course.Problem(honest) == null, course.Problem(honest) ?? "");
        var fork = Drive(t => new Vector3(t * 25, 0, 100 - MathF.Abs(20 - t) * 5));
        check("the other road counts too", course.Problem(fork) == null, course.Problem(fork) ?? "");
        var reset = Drive(t => new Vector3(t < 25 ? t * 25 : t < 26 ? 500 : 500 + (t - 26) * 500 / 14, 0, 0));
        check("going back to the last gate is allowed", course.Problem(reset) == null, course.Problem(reset) ?? "");
        var problems = new Dictionary<string, ManaRun>
        {
            ["a better time than the recording"] = honest with { Seconds = 30, Splits = [15, 30] },
            ["a missed gate"] = Drive(t => new Vector3(t * 25, 0, 50 - MathF.Abs(20 - t) * 2.5f)),
            ["a leap forward"] = Drive(t => new Vector3(t < 19 ? t * 5 : t * 25, 0, 0)),
            ["too fast"] = Drive(t => new Vector3(t * 100, 0, 0), end: 10),
            ["a hole in the recording"] = Drive(t => new Vector3(t * 25, 0, 0), step: 5),
            ["the wrong start"] = Drive(t => new Vector3(200 + t * 20, 0, 0)),
            ["gates left out"] = honest with { Splits = [40] },
            ["gates out of order"] = honest with { Splits = [float.NaN, 40] },
            ["a damaged recording"] = honest with { Data = honest.Data[..40] }
        };
        var accepted = problems.Where(entry => course.Problem(entry.Value) == null).Select(entry => entry.Key).ToList();
        check("made-up runs are refused", accepted.Count == 0, string.Join(", ", accepted));

        var folder = Path.Combine(Path.GetTempPath(), "mana-course-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var service = new ManaRunService(new ManaRunStore(folder), new Dictionary<string, ManaRunCourse> { ["test"] = course });
            HttpStatusCode Try(string board) => service.Add(board, (honest with { Board = board, Player = new string('s', 32), When = now }).ToBytes()).Status;
            var week = ManaRunSeason.Week(now);
            check("a server with courses takes only this week's runs on a course it knows",
                Try(ManaRunSeason.Board("test", week)) == HttpStatusCode.OK && Try(ManaRunSeason.Board("test", week - 3)) == HttpStatusCode.UnprocessableEntity
                && Try(ManaRunSeason.Board("test", week + 2)) == HttpStatusCode.UnprocessableEntity && Try(ManaRunSeason.Board("other", week)) == HttpStatusCode.UnprocessableEntity
                && Try("test") == HttpStatusCode.UnprocessableEntity, "");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>One player's devices kept alike through a server, linked by a code, and brought back by another.</summary>
    private static void Profiles(string folder, Action<string, bool, string> check)
    {
        var now = 1000L;
        var store = new ManaRunStore(Path.Combine(folder, "runs"));
        var awards = new ManaRunAwards(store, Path.Combine(folder, "awards.json"));
        var moderation = new ManaRunModeration(store, awards, Path.Combine(folder, "moderation.json"));
        ManaProfileService Open() => new(Path.Combine(folder, "server"), store, awards, moderation, now: () => now);
        var wire = new ProfileWire { Service = Open() };
        // Coins are whoever's changed last, or the most when two become one; stages only ever grow.
        static JsonObject Join(JsonObject here, JsonObject there, ManaProfileSide side)
        {
            int Of(JsonObject from, string key) => from[key]?.GetValue<int>() ?? 0;
            var coins = side switch
            {
                ManaProfileSide.Here => Of(here, "coins"),
                ManaProfileSide.There => Of(there, "coins"),
                _ => Math.Max(Of(here, "coins"), Of(there, "coins")),
            };
            return new JsonObject { ["coins"] = coins, ["stages"] = Of(here, "stages") | Of(there, "stages") };
        }
        (ManaPlayerSave Save, ManaProfileSync Sync) Device(string name)
        {
            var save = new ManaPlayerSave("test", folder: Path.Combine(folder, name));
            return (save, new ManaProfileSync(save, "http://test/runs", Join, ["volume"], new HttpClient(wire)));
        }
        void Settle(params ManaProfileSync[] syncs)
        {
            for (var i = 0; i < 40; i++)
            {
                foreach (var sync in syncs)
                {
                    sync.Tick(0.2f);
                }
            }
        }
        void Do((ManaPlayerSave Save, ManaProfileSync Sync) device, int coins, int stages)
        {
            device.Save.Data["coins"] = coins;
            device.Save.Data["stages"] = stages;
            device.Save.Save();
        }
        static string Has(ManaPlayerSave save) => $"{save.Data["coins"]} {save.Data["stages"]}";

        var phone = Device("phone");
        var mac = Device("mac");
        Settle(phone.Sync, mac.Sync);
        check("a player who has done nothing leaves nothing on the server", !Directory.EnumerateFiles(Path.Combine(folder, "server"), "*", SearchOption.AllDirectories).Any(), "");
        Do(phone, 5, 1);
        phone.Save.Data["volume"] = 3;
        Do(mac, 2, 2);
        Settle(phone.Sync, mac.Sync);
        var phoneKey = ManaRun.PlayerKey(phone.Save.Player);
        var macSecret = mac.Save.Player;
        var macKey = ManaRun.PlayerKey(macSecret);
        store.Add(Finished(phoneKey, 70) with { Name = "Anna" });
        store.Add(Finished(macKey, 60) with { Name = "Made Up 12" });

        phone.Sync.AskCode();
        Settle(phone.Sync);
        var code = phone.Sync.Code ?? "";
        check("a device is given a code to show", code.Length == 9 && code[4] == '-' && phone.Sync.CodeSeconds > 500, code);
        mac.Sync.Enter("ZZZZ-ZZZZ");
        Settle(mac.Sync);
        check("a wrong code changes nothing", mac.Sync.News == ManaProfileNews.WrongCode && mac.Save.Player == macSecret && Has(mac.Save) == "2 2", $"{mac.Sync.News}");
        var moved = "";
        mac.Sync.Moved += (from, to) => moved = from + to;
        // As people type it.
        mac.Sync.Enter(" " + code.ToLowerInvariant().Replace('-', ' '));
        Settle(mac.Sync);
        check("the device that types it becomes that player, and is told", mac.Sync.News == ManaProfileNews.Linked && mac.Save.Player == phone.Save.Player && moved == macKey + phoneKey, $"{mac.Sync.News}");
        check("with the best of both", Has(mac.Save) == "5 3" && mac.Save.Data["volume"] == null, Has(mac.Save));
        var runs = store.List("test-stage");
        check("and the runs of both are one driver's, by one name", runs.Count == 2 && runs.All(run => run.Player == phoneKey && run.Name == "Anna"), string.Join(",", runs.Select(run => run.Name)));
        phone.Sync.Refresh();
        Settle(phone.Sync);
        check("the first device hears of it, and keeps what is its own", Has(phone.Save) == "5 3" && phone.Save.Data["volume"]!.GetValue<int>() == 3, Has(phone.Save));
        var pc = Device("pc");
        pc.Sync.Enter(code);
        Settle(pc.Sync);
        check("a code works once", pc.Sync.News == ManaProfileNews.WrongCode, $"{pc.Sync.News}");

        Do(phone, 1, 3);
        Settle(phone.Sync);
        mac.Sync.Refresh();
        Settle(mac.Sync);
        check("something spent on one device is spent on the other", Has(mac.Save) == "1 3", Has(mac.Save));
        var writes = wire.Writes;
        for (var i = 0; i < 3; i++)
        {
            phone.Sync.Refresh();
            mac.Sync.Refresh();
            Settle(phone.Sync, mac.Sync);
        }
        phone.Save.Save();
        Settle(phone.Sync);
        check("two that are alike send nothing", wire.Writes == writes, $"{wire.Writes - writes} writes");

        wire.Down = true;
        Do(phone, 9, 7);
        Settle(phone.Sync);
        check("without a connection the player plays on", !phone.Sync.Connected && Has(phone.Save) == "9 7", "");
        wire.Down = false;
        Do(mac, 4, 11);
        Settle(mac.Sync);
        // The next time the game is started.
        phone = (phone.Save, new ManaProfileSync(phone.Save, "http://test/runs", Join, ["volume"], new HttpClient(wire)));
        Settle(phone.Sync);
        mac.Sync.Refresh();
        Settle(mac.Sync);
        check("what both did apart is joined when they meet", Has(phone.Save) == "9 15" && Has(mac.Save) == "9 15", $"{Has(phone.Save)}, {Has(mac.Save)}");

        phone.Sync.AskCode();
        Settle(phone.Sync);
        now += ManaProfileService.CodeSeconds + 1;
        pc.Sync.Enter(phone.Sync.Code ?? "");
        Settle(pc.Sync);
        check("a code runs out", pc.Sync.News == ManaProfileNews.WrongCode, $"{pc.Sync.News}");

        phone.Sync.AskCode(recovery: true);
        Settle(phone.Sync);
        var first = phone.Sync.Recovery ?? "";
        phone.Sync.AskCode(recovery: true);
        Settle(phone.Sync);
        var recovery = phone.Sync.Recovery ?? "";
        wire.Service = Open();
        pc.Sync.Enter(first);
        Settle(pc.Sync);
        var stale = pc.Sync.News;
        pc.Sync.Enter(recovery);
        Settle(pc.Sync);
        check("a recovery code brings a player back on a new device, after a restart too", recovery.Length == 24 && pc.Save.Player == phone.Save.Player && Has(pc.Save) == "9 15", $"{pc.Sync.News} {Has(pc.Save)}");
        check("asking for another stops the one before", stale == ManaProfileNews.WrongCode && first != recovery, $"{stale}");

        // A tablet that was the PC's player's other device, never told that the two became one.
        var laptop = Device("laptop");
        var tablet = Device("tablet");
        tablet.Save.Data["player"] = laptop.Save.Player;
        Do(laptop, 1, 32);
        Settle(laptop.Sync);
        Do(tablet, 1, 64);
        Settle(tablet.Sync);
        var old = laptop.Save.Player;
        mac.Sync.AskCode();
        Settle(mac.Sync);
        laptop.Sync.Enter(mac.Sync.Code!);
        Settle(laptop.Sync);
        check("what a third device had put there comes along", Has(laptop.Save) == "9 111", Has(laptop.Save));
        var service = new ManaRunService(store, moderation: moderation, current: wire.Service.Current);
        service.Add("test-stage", Finished(old, 55).ToBytes());
        check("a run sent under a player's old secret is the new one's", store.List("test-stage")[0] is { Seconds: 55 } fastest && fastest.Player == phoneKey, "");
        Do(tablet, 2, 128);
        Settle(tablet.Sync);
        check("and it follows the next time it asks", tablet.Save.Player == phone.Save.Player && Has(tablet.Save) == "9 239", Has(tablet.Save));

        var secrets = new[] { phone.Save.Player, old, macSecret, recovery.Replace("-", "") };
        var kept = Directory.EnumerateFiles(Path.Combine(folder, "server"), "*", SearchOption.AllDirectories).Select(file => file + File.ReadAllText(file)).ToList();
        check("no secret or recovery code lies open on the server", kept.Count > 3 && !kept.Any(text => secrets.Any(text.Contains)), $"{kept.Count} files");

        moderation.Block(ManaRun.PlayerKey(pc.Save.Player));
        var stranger = Device("stranger");
        phone.Sync.AskCode();
        Settle(phone.Sync);
        stranger.Sync.Enter(phone.Sync.Code ?? "");
        Settle(stranger.Sync);
        check("someone turned away takes nobody along", stranger.Sync.News == ManaProfileNews.WrongCode && stranger.Save.Player != phone.Save.Player, $"{stranger.Sync.News}");

        HttpStatusCode Try(string game, string call, string body) => wire.Service.Answer(game, call, System.Text.Encoding.UTF8.GetBytes(body)).Status;
        var me = new string('m', 32);
        check("nonsense is refused",
            Try("test", "read", "") == HttpStatusCode.BadRequest && Try("test", "read", "[1]") == HttpStatusCode.BadRequest && Try("test", "read", "{\"secret\":\"short\"}") == HttpStatusCode.BadRequest
            && Try("../x", "read", $"{{\"secret\":\"{me}\"}}") == HttpStatusCode.BadRequest && Try("test", "read", $"{{\"secret\":\"{me}\",\"secret\":\"{me}\"}}") == HttpStatusCode.BadRequest
            && Try("test", "write", $"{{\"secret\":\"{me}\",\"data\":\"{new string('x', ManaProfileService.MaxDataLength + 1)}\"}}") == HttpStatusCode.BadRequest
            && Try("test", "link", $"{{\"secret\":\"{me}\",\"code\":7}}") == HttpStatusCode.NotFound && Try("test", "erase", $"{{\"secret\":\"{me}\"}}") == HttpStatusCode.NotFound, "");
    }

    private sealed class ProfileWire : HttpMessageHandler
    {
        public required ManaProfileService Service { get; set; }
        public bool Down { get; set; }
        public int Writes { get; private set; }

        // Answered at once, so that a test's frames need no waiting.
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            if (Down)
            {
                throw new HttpRequestException("no route");
            }
            var parts = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
            if (parts[3] == "write")
            {
                Writes++;
            }
            var (status, body) = Service.Answer(parts[1], parts[3], request.Content!.ReadAsByteArrayAsync(stop).Result);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }

    private static void Saves(string folder, Action<string, bool, string> check)
    {
        var save = new ManaPlayerSave("test-game", folder: folder);
        var player = save.Player;
        save.Section("best")["stage"] = 61.5f;
        save.Data["name"] = "Anna";
        save.Save();
        var again = new ManaPlayerSave("test-game", folder: folder);
        check("progress is there the next time", again.Player == player && again.Text("name") == "Anna" && again.Section("best")["stage"]!.GetValue<double>() == 61.5, "");
        File.WriteAllText(Path.Combine(folder, "Saves", "test-game.json"), "{ broken");
        var fresh = new ManaPlayerSave("test-game", folder: folder);
        check("a damaged save starts again and is kept aside", fresh.Player != player && File.Exists(Path.Combine(folder, "Saves", "test-game.json.damaged")), "");
        var script = new ManaPlayerSave("test-game", keep: false, folder: folder);
        script.Data["name"] = "Script";
        script.Save();
        var text = File.ReadAllText(Path.Combine(folder, "Saves", "test-game.json"));
        check("a script's progress never touches the player's", !text.Contains("Script") && new ManaPlayerSave("test-game", keep: false).Text("name") == "Script" && script.RunsFolder == null, "");
    }
}
