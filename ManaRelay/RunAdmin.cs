using System.Security.Cryptography;
using System.Text;
using Mana.Code.Networking;
using Mana.Code.Recording;

/// <summary>
/// The page whoever runs the server looks after its runs at: every board with its runs, taking one down or putting it back,
/// giving a driver another name, turning one away. Behind one password, over the proxy's https, and never readable or
/// callable from another site's page.
/// </summary>
sealed class RunAdmin(ManaAdminLogin login, ManaRunStore store, IReadOnlyDictionary<string, ManaRunCourse>? courses, ManaRunModeration moderation,
    ILogger log, Func<HttpContext, string> sender)
{
    // The browser keeps a cookie of this name only from https, for this host alone.
    private const string Cookie = "__Host-mana-admin";
    // Another site's page cannot add a header without asking first, and nobody answers it.
    private const string Header = "X-Mana-Admin";
    private const int MaxBodyBytes = 4096;

    private sealed record PasswordBody(string? Password);

    private sealed record RunBody(string? Board, string? Id, bool Down);

    private sealed record DriverBody(string? Player, string? Action, string? Name);

    public static int SetPassword(string file)
    {
        var password = Ask("New admin password: ");
        if (Ask("Once more: ") != password)
        {
            Console.Error.WriteLine("They differ. Nothing was changed.");
            return 1;
        }
        string line;
        try
        {
            line = ManaAdminLogin.Hash(password);
        }
        catch (ArgumentException)
        {
            Console.Error.WriteLine($"It must have {ManaAdminLogin.MinPasswordLength} to 256 characters. Nothing was changed.");
            return 1;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file + ".tmp", "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file + ".tmp", UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        File.WriteAllText(file + ".tmp", line + "\n");
        File.Move(file + ".tmp", file, overwrite: true);
        Console.WriteLine("Saved. It counts once the server restarts, which also signs everyone out.");
        return 0;
    }

    private static string Ask(string question)
    {
        Console.Write(question);
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine() ?? "";
        }
        var typed = new StringBuilder();
        while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
        {
            if (key.Key == ConsoleKey.Backspace)
            {
                typed.Length = Math.Max(0, typed.Length - 1);
            }
            else if (!char.IsControl(key.KeyChar))
            {
                typed.Append(key.KeyChar);
            }
        }
        Console.WriteLine();
        return typed.ToString();
    }

    public void Map(WebApplication app)
    {
        using var reader = new StreamReader(typeof(RunAdmin).Assembly.GetManifestResourceStream("Admin.html")!);
        var page = reader.ReadToEnd();
        app.MapGet("/admin", (HttpContext context) =>
        {
            var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            Guard(context);
            context.Response.Headers.ContentSecurityPolicy =
                $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; connect-src 'self'; form-action 'none'; base-uri 'none'; frame-ancestors 'none'";
            return Results.Content(page.Replace("{{nonce}}", nonce), "text/html; charset=utf-8");
        });
        app.MapPost("/admin/login", async (HttpContext context) =>
        {
            Guard(context);
            if (await Body<PasswordBody>(context) is not { Password: { } password })
            {
                return Results.StatusCode(400);
            }
            var from = sender(context);
            switch (login.Open(password, from, Now(), out var session))
            {
                case ManaAdminLogin.Answer.Wait:
                    return Results.StatusCode(429);
                case ManaAdminLogin.Answer.Wrong:
                    log.LogWarning("Admin: a wrong password from {From}", from);
                    return Results.StatusCode(401);
            }
            log.LogInformation("Admin: signed in from {From}", from);
            context.Response.Cookies.Append(Cookie, session, Kept(TimeSpan.FromSeconds(ManaAdminLogin.Lasts)));
            return Results.NoContent();
        });
        app.MapPost("/admin/logout", (HttpContext context) => Signed(context, () =>
        {
            login.Close(context.Request.Cookies[Cookie]);
            context.Response.Cookies.Delete(Cookie, Kept(null));
            return Results.NoContent();
        }));
        app.MapGet("/admin/boards", (HttpContext context) => Signed(context, Boards));
        app.MapGet("/admin/boards/{board}", (HttpContext context, string board) => Signed(context, () => Runs(board)));
        app.MapPost("/admin/run", async (HttpContext context) =>
        {
            var body = await Body<RunBody>(context);
            return Signed(context, () => Run(body));
        });
        app.MapPost("/admin/driver", async (HttpContext context) =>
        {
            var body = await Body<DriverBody>(context);
            return Signed(context, () => Driver(body));
        });
    }

    private IResult Boards()
    {
        var now = Now();
        var boards = store.Boards().Select(board =>
        {
            var course = board;
            var week = 0;
            var ends = 0L;
            if (ManaRunSeason.Read(board, out var its, out var number))
            {
                course = its;
                week = number;
                ends = ManaRunSeason.Ends(number);
            }
            var runs = store.List(board);
            return new
            {
                board, game = ManaRun.GameOf(board), course = CourseName(course), week, starts = ends - 7 * 24 * 3600, on = ends == 0 || now < ends, runs = runs.Count,
                drivers = runs.Select(run => run.Player).Distinct().Count(), removed = store.ListRemoved(board).Count,
                rude = runs.Any(run => ManaNameFilter.IsRude(run.Name)), latest = runs.Select(run => run.When).DefaultIfEmpty(0).Max()
            };
        }).OrderByDescending(board => board.week).ThenByDescending(board => board.latest).ToArray();
        return Results.Json(new
        {
            boards,
            named = moderation.Names.Select(entry => new { player = entry.Key, name = entry.Value }).ToArray(),
            blocked = moderation.Blocked.Select(entry => new { player = entry.Key, name = entry.Value }).ToArray()
        });
    }

    // A stage that was changed since has another course, whose file may be from before they had names.
    private string CourseName(string course)
    {
        if (courses != null && courses.TryGetValue(course, out var known) && known.Name.Length > 0)
        {
            return known.Name;
        }
        return $"Unnamed course {course[(course.LastIndexOf('-') + 1)..][..Math.Min(6, course.Length - course.LastIndexOf('-') - 1)]}";
    }

    private IResult Runs(string board)
    {
        object Shown(ManaRun run) => new
        {
            id = run.Id, player = run.Player, name = run.Name, seconds = run.Seconds, when = run.When, note = run.Tag.Split('/')[0], rude = ManaNameFilter.IsRude(run.Name)
        };
        return Results.Json(new { runs = store.List(board).Select(Shown).ToArray(), removed = store.ListRemoved(board).Select(Shown).ToArray() });
    }

    private IResult Run(RunBody? body)
    {
        if (body is not { Board: { } board, Id: { } id })
        {
            return Results.StatusCode(400);
        }
        bool done;
        if (body.Down)
        {
            done = moderation.Remove(board, id);
        }
        else
        {
            done = moderation.Restore(board, id);
        }
        if (!done)
        {
            return Results.StatusCode(404);
        }
        log.LogInformation("Admin: run {Id} on {Board}, taken down: {Down}", id, board, body.Down);
        return Results.NoContent();
    }

    private IResult Driver(DriverBody? body)
    {
        if (body is not { Player: { } player } || !ManaRun.IsId(player))
        {
            return Results.StatusCode(400);
        }
        var done = true;
        switch (body.Action)
        {
            case "rename":
                done = moderation.Rename(player, body.Name ?? "");
                break;
            case "unname":
                moderation.Unname(player);
                break;
            case "block":
                done = moderation.Block(player);
                break;
            case "unblock":
                moderation.Unblock(player);
                break;
            default:
                done = false;
                break;
        }
        if (!done)
        {
            return Results.StatusCode(400);
        }
        log.LogInformation("Admin: driver {Player}, {Action}", player, body.Action);
        return Results.NoContent();
    }

    private IResult Signed(HttpContext context, Func<IResult> answer)
    {
        Guard(context);
        if (context.Request.Headers[Header] != "1" || !login.IsOpen(context.Request.Cookies[Cookie], Now()))
        {
            return Results.StatusCode(401);
        }
        return answer();
    }

    private static void Guard(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Robots-Tag"] = "noindex";
    }

    // Null for anything that is not a short piece of JSON sent by the page itself.
    private static async Task<T?> Body<T>(HttpContext context) where T : class
    {
        if (context.Request.ContentLength is not (> 0 and <= MaxBodyBytes) || context.Request.Headers[Header] != "1")
        {
            return null;
        }
        try
        {
            return await context.Request.ReadFromJsonAsync<T>(context.RequestAborted);
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static CookieOptions Kept(TimeSpan? age) => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = age };

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}
