using Mana.Code.Networking;
using Mana.Code.Recording;
using Mana.Code.Saving;

// Asks for the admin page's password at this terminal and writes its hash to the file, then ends.
if (args is ["--set-admin-password", var passwordFile])
{
    return RunAdmin.SetPassword(passwordFile);
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(server =>
{
    server.Limits.MaxConcurrentConnections = 128;
    server.Limits.MaxConcurrentUpgradedConnections = 128;
});
var app = builder.Build();
var rooms = new Dictionary<string, Room>(StringComparer.Ordinal);
app.UseWebSockets();
// Optional local play host. Only serve the explicit web publish directory.
if (builder.Configuration["bundle"] is { Length: > 0 } bundle)
{
    var root = Path.GetFullPath(bundle);
    if (!File.Exists(Path.Combine(root, "asset-catalog.json")) || !Directory.Exists(Path.Combine(root, "_framework")))
    {
        throw new ArgumentException("--bundle requires the published Mana wwwroot.");
    }
    var files = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(root);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ServeUnknownFileTypes = true });
    app.Lifetime.ApplicationStopped.Register(files.Dispose);
}
app.MapGet("/relay/{code}", async (HttpContext context, string code) =>
{
    if (!context.WebSockets.IsWebSocketRequest || code.Length is < 1 or > 32 ||
        !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
    {
        context.Response.StatusCode = 400;
        return;
    }
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    Room room;
    lock (rooms)
    {
        if (!rooms.TryGetValue(code, out var found))
        {
            found = new Room();
            rooms.Add(code, found);
        }
        room = found;
        room.Connections++;
    }
    try
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, app.Lifetime.ApplicationStopping);
        await ManaRelaySocket.ServeSocketAsync(room.Relay, socket, stop.Token);
    }
    finally
    {
        lock (rooms)
        {
            if (--room.Connections == 0)
            {
                rooms.Remove(code);
            }
        }
    }
});
// Finished runs, kept in the folder given: listed, fetched and added under /runs/<board>. With --courses <folder> only runs
// that hold up against that folder's courses are taken. A finished week's first three are awarded in awards.json.
if (builder.Configuration["runs"] is { Length: > 0 } folder)
{
    var store = new ManaRunStore(folder);
    var awards = new ManaRunAwards(store, Path.Combine(folder, "awards.json"));
    IReadOnlyDictionary<string, ManaRunCourse>? courses = null;
    if (builder.Configuration["courses"] is { Length: > 0 } courseFolder)
    {
        courses = ManaRunCourse.ReadFolder(courseFolder);
        app.Logger.LogInformation("Checking runs on {Count} courses", courses.Count);
    }
    else
    {
        app.Logger.LogWarning("No --courses folder: every time sent is believed");
    }
    var moderation = new ManaRunModeration(store, awards, Path.Combine(folder, "moderation.json"));
    // Players' saves, for going on from another device: with --profiles <folder>, under /runs/<game>/profile/.
    ManaProfileService? profiles = null;
    if (builder.Configuration["profiles"] is { Length: > 0 } profileFolder)
    {
        profiles = new ManaProfileService(profileFolder, store, awards, moderation);
    }
    Func<string, string, string>? current = null;
    if (profiles != null)
    {
        current = profiles.Current;
    }
    var runs = new ManaRunService(store, courses, awards, problem => app.Logger.LogInformation("{Problem}", problem), moderation, current);
    // The page to look after the runs at, under /admin. Without a password file there is no such page.
    if (builder.Configuration["admin"] is { Length: > 0 } adminFile)
    {
        new RunAdmin(new ManaAdminLogin(File.ReadAllText(adminFile)), store, courses, moderation, app.Logger, Sender).Map(app);
    }
    void Settle()
    {
        try
        {
            awards.Close(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            app.Logger.LogError(error, "Cannot settle the finished weeks");
        }
    }
    Settle();
    var hourly = new Timer(_ => Settle(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    app.Lifetime.ApplicationStopped.Register(hourly.Dispose);
    // A run takes minutes to drive, so both limits are far above honest use. By address first, so one sender cannot use up everyone's.
    var uploads = System.Threading.RateLimiting.PartitionedRateLimiter.CreateChained(
        System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(context =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(Sender(context), _ => new() { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) })),
        System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(_ =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter("", _ => new() { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) })));
    // Behind a proxy on this machine (Caddy) every call comes from here, and the proxy says who it is from. Nobody else is believed.
    static string Sender(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address != null && System.Net.IPAddress.IsLoopback(address)
            && context.Request.Headers["X-Forwarded-For"].LastOrDefault()?.Split(',')[^1].Trim() is { Length: > 0 and < 64 } from)
        {
            return from;
        }
        return address?.ToString() ?? "";
    }
    async Task Answer(HttpContext context, (System.Net.HttpStatusCode Status, byte[] Body) answer)
    {
        // A game page served from elsewhere may read these too.
        context.Response.Headers.AccessControlAllowOrigin = "*";
        context.Response.StatusCode = (int)answer.Status;
        context.Response.ContentType = "application/octet-stream";
        context.Response.ContentLength = answer.Body.Length;
        await context.Response.Body.WriteAsync(answer.Body, context.RequestAborted);
    }
    // A browser asks first before it posts a run from a page served elsewhere.
    app.MapMethods("/runs/{board}", ["OPTIONS"], (HttpContext context) =>
    {
        context.Response.Headers.AccessControlAllowOrigin = "*";
        context.Response.Headers.AccessControlAllowMethods = "GET, POST";
        context.Response.Headers.AccessControlAllowHeaders = "Content-Type";
        context.Response.StatusCode = 204;
    });
    app.MapGet("/runs/{board}", (HttpContext context, string board) => Answer(context, runs.List(board)));
    app.MapGet("/runs/{game}/awards", (HttpContext context, string game) => Answer(context, runs.Awards(game)));
    app.MapGet("/runs/{board}/{id}", (HttpContext context, string board, string id) => Answer(context, runs.Get(board, id)));
    if (profiles != null)
    {
        // Few enough that no code is found by trying: there are 500 billion, each good for ten minutes.
        var codes = System.Threading.RateLimiting.PartitionedRateLimiter.CreateChained(
            System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(context =>
                System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(Sender(context), _ => new() { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) })),
            System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(_ =>
                System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter("", _ => new() { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) })));
        app.MapPost("/runs/{game}/profile/{call}", async (HttpContext context, string game, string call) =>
        {
            // An answer may hold a player's secret.
            context.Response.Headers.CacheControl = "no-store";
            var limiter = uploads;
            if (call is "code" or "link")
            {
                limiter = codes;
            }
            using var permit = limiter.AttemptAcquire(context);
            if (!permit.IsAcquired)
            {
                await Answer(context, (System.Net.HttpStatusCode.TooManyRequests, []));
                return;
            }
            if (context.Request.ContentLength is not (> 0 and <= ManaProfileService.MaxBodyBytes))
            {
                await Answer(context, (System.Net.HttpStatusCode.RequestEntityTooLarge, []));
                return;
            }
            var body = new byte[(int)context.Request.ContentLength];
            await context.Request.Body.ReadExactlyAsync(body, context.RequestAborted);
            await Answer(context, profiles.Answer(game, call, body));
        });
    }
    app.MapPost("/runs/{board}", async (HttpContext context, string board) =>
    {
        using var permit = uploads.AttemptAcquire(context);
        if (!permit.IsAcquired)
        {
            await Answer(context, (System.Net.HttpStatusCode.TooManyRequests, []));
            return;
        }
        if (context.Request.ContentLength is not (> 0 and <= ManaRunService.MaxBodyBytes))
        {
            await Answer(context, (System.Net.HttpStatusCode.RequestEntityTooLarge, []));
            return;
        }
        var body = new byte[(int)context.Request.ContentLength];
        await context.Request.Body.ReadExactlyAsync(body, context.RequestAborted);
        await Answer(context, runs.Add(board, body));
    });
}
app.Run();
return 0;

sealed class Room
{
    public readonly ManaNetRelay Relay = new(ManaNetProtocol.AppGame);
    public int Connections;
}
