using Mana.Code.Networking;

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
app.Run();

sealed class Room
{
    public readonly ManaNetRelay Relay = new(ManaNetProtocol.AppGame);
    public int Connections;
}
