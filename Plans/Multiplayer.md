# Multiplayer replication

Online play for level game modes, starting with Rally (ManaGames repo). Written 2026-12-17. The user approved
letting the agent make the decisions below; revisit any of them freely.

## Goals and limits

- Two to eight players in one level over a LAN or the internet, on desktop, phones and the browser alike.
- Basic first: everyone sees everyone else drive, races start together and results agree. Making cheating hard and
  hiding a bad connection perfectly come later, if a game needs them.
- The engine supplies transport, replication and ownership. Games select replicated state and validate game rules.

## Decisions

| Question | Decision | Why |
|---|---|---|
| Transport | **WebSocket**, one binary message per frame | The browser can open nothing else without WebRTC's signalling and STUN/TURN. Phones and desktop have it built in (`ClientWebSocket`). TCP's head-of-line blocking is acceptable for small 30 Hz snapshots. |
| Topology | **A relay (star)**. Every player is a client of the relay, the host included | The browser cannot accept connections, so peer-to-peer would need WebRTC. The relay is game-neutral and small, so it runs inside a hosting desktop player (`--host`) or headless on a server. |
| Authority | **Owner-authoritative movement**. Each player simulates its own car and sends its state; the others show it. **The host decides shared rules** (countdown start time, results) | No input lag for anyone, and it needs no rollback or prediction code. Rally's car is deterministic enough per player, and others only watch it. Cheating does not matter yet. |
| Host | The relay assigns the first peer and increments a term on handover | The lowest remaining peer inherits the host role. Reusing a free id never displaces a live host. |
| Time | **The relay's clock**, estimated by pings (the reply with the shortest round trip of the last 8; small corrections eased in) | Snapshots carry relay time, so blending and a shared "go at T" need no extra agreement. |
| Remote objects | **Snapshot interpolation 100 ms behind** (`ManaSnapshotBuffer<T>`). Past the newest snapshot, hold it (a game may extrapolate) | Smooth at 30 Hz with one late packet absorbed. 100 ms of visual lag on other cars is invisible in a time trial. |
| Collisions between players | **Equal-mass bumps, each game applying its own half.** Remote cars are dead-reckoned to now (not 100 ms behind) so a bump meets the car where it is; the struck car's half is predicted locally until its owner's post-bump state arrives | Changed 2026-12-18: against a car drawn in the past and treated as a wall, hits felt dead and one-sided. |
| Starting a session | `--host[=port]`, `--join <address>`, `--name <name>` on `--play` and F5 (process-wide options, like `--vr`). The session lives for the whole run | Testable from scripts today. A lobby screen comes later. |
| Session scope | **App-level session (`ManaNetLaunch.AppGame` = "Mana")** that outlives levels. Modes check they are in the same level with their own hello | Rally's stargates move players between levels. The relay need not know games. |
| Browser hosting | No. A browser joins a relay on a desktop (`ws://`, only from an http page) or on a server behind TLS (`wss://`) | An https page may not open `ws://`. |

## Engine pieces (`Mana/Code/Networking/`) -- built 2026-12-17

- `ManaNetWriter` / `ManaNetReader`: little-endian binary, strings, vectors, `WriteUnit` (-1..1 in one byte).
- `ManaNetProtocol`: relay frames: Hello (version, game, name), Data (target, payload), Ping, Welcome (id, relay
  time, peers), Joined, Left, Forwarded (sender, payload), Pong, Refused. Up to 32 peers.
- `ManaNetRelay`: the hub. Thread-safe and transport-agnostic (`Connect(send, close)` gives a `ManaNetRelayLink`).
- `IManaNetTransport` with `ManaLoopbackTransport` (in-process: the host's own player and every test, with
  optional `Latency` to try lag) and `ManaWebSocketTransport` (client, every platform).
- `ManaWebSocketRelayServer`: the relay over plain WebSockets on a TCP port (default 7777). It needs no ASP.NET:
  the HTTP upgrade is handled by hand, then `WebSocket.CreateFromStream`. Not in the browser.
- `ManaNetSession`: what a game uses. `Peers`, `LocalId`, `HostId`/`IsHost`, `Time`, `RoundTrip`, `On(channel,
  handler)`, `Send(channel, body, to)`, events `Welcomed`/`PeerJoined`/`PeerLeft`/`Disconnected`. Poll once a frame.
- `ManaSnapshotBuffer<T>`: timestamped states, `TrySample(now)` blends `Delay` behind.
- `ManaNetLaunch`: starts the session the command line asks for. `VoxelPlayGameMode` owns it for the run and hands it
  to modes as `ManaPlaySession.Net`. `ManaGameModeRunner.Tick` polls it before the modes tick.
- Tests: `ManaTests/Code/Mana/NetworkingTests.cs` covers encoding, join/forward/target/refuse/leave, host
  hand-over, id reuse, the clock, snapshots, and a real WebSocket round trip on localhost.

## Rally, the first game

Rally already has everything a second driver needs locally (`RallyDuel`: a second car, run, grid slot and view), and
the car view reads only `RallyCar` state. A remote driver is a `RallyCar` whose state comes from the network instead
of `Step`.

### Phase R1: see each other drive -- done 2026-12-17

- `RallyCarState`: position, heading, velocity, yaw rate, steer angle, body pitch/roll, heave, acceleration, surface,
  rear slip, wheelspin, super drift, pedals and handbrake, gear and rpm. About 70 bytes, sent at 30 Hz.
- `RallyCar.Show(state)` sets them on a car that is not stepped. The view, dust, brake lights and wheels then work
  unchanged.
- `RallyNet` (Games/Rally/Code/Net/): channel 1 is the hello (level name; a player in another level is ignored),
  channel 2 is car state (vehicle index in the level's car list, then the state). The local player's car is sent
  while driving. A vehicle a remote player drives is buffered, shown 100 ms behind, never stepped locally, and
  cannot be entered. If two players claim the same car in the same moment, the lower id keeps it.
- Remote cars were immovable obstacles at first; since 2026-12-18 they are dead-reckoned to the present and bumped as
  equals (`RallyNet.Kick` predicts the struck car until its owner answers). The drawn ground is the world's edge.
- Checked with two processes on one machine (`--host` and `--join 127.0.0.1`, scripts logging `rally net`): each
  saw the other's car move, and the host's copy was released when the joiner quit. `RallyNetChecks` in the
  ManaGames tests. Ping on localhost reads about 10 ms, because frames are only read once a frame.

### Phase R2: race together (implemented 2026-12-18)

- The host sends a countdown start time on the shared clock when every driver waits at the arch (reusing
  `RallyGridSlot`'s staging). Everyone's `RallyRun` counts down to the same instant. Clocks are measured from it.
- Finish times go to the host, which sends the results; the finish card lists everyone.
- A remote player who resets or restarts just jumps: a jump over 15 m clears the snapshot buffer.

### Phase R3 (2026-12-18)

- A host-created RallyAvatar for each driver carries owner updates at up to 20 Hz. Walking uses an
  independent visual rig of the level character, without a physics body, with interpolated feet, yaw and clip speed.
- Cars use a positional mono version of the level's recorded engine loop with RPM pitch, throttle and distance.
- The Multiplayer HUD opens a roster with host, ping, LAN options and a room code for Hera. Players travel
  independently; each stage's race and avatars are run by its own world host (below). Checked 2026-12-18 with two
  processes: the host leaving mid-race, and both players crossing to Kestrel Mountain at different times.

## Replication API (2026-12-18)

Mana, ManaEditor, ManaTests and Rally reference ManaNetGenerator as a compiler analyzer. Copy the ProjectReference from
Rally.csproj for another game. Use a top-level, non-generic partial class directly derived from ManaNetObject.

```csharp
internal sealed partial class Door : ManaNetObject
{
    [Replicated(OnChanged = nameof(Changed))]
    public partial bool Open { get; set; }

    private void Changed(bool before, bool after) { /* update the view */ }

    [ServerRpc]
    private void Toggle(byte sender)
    {
        if (sender == OwnerId)
        {
            Open = !Open;
        }
    }
}
```

1. In BeginPlay, keep a `new ManaNetWorld(session.Net, stageKey)` when a session exists. Register the same
   `world.Register("door", () => new Door())` on each peer before polling. Dispose the world in EndPlay.
   Use a distinct channel for each concurrent world. Channel 249 belongs to level transforms, 250 is the default.
2. After welcome, the world's host (`world.IsHost`, not the session's) calls `world.Spawn("door", ownerId)`. Subscribe to Created and Removed or override
   Spawned and Despawned. Initial values arrive before Spawned. Check Ready after the snapshot and Error for
   incompatible schemas. Use Transfer and Despawn on the host. Departure returns ownership to the host.

   **World hosts** (2026-12-18): each world elects its own host among the peers with that scope open -- the one
   there longest by the relay clock (`Here` messages carry the arrival; members answer newcomers). A peer alone
   waits `ClaimDelay` (0.25 s) plus two round trips before ruling; the session host may rule at once and gives way
   if an older member answers, dropping what it made meanwhile. So a level the session host is not in still runs,
   and a player arriving never takes a world over mid-game. Joining costs one more round trip than before.
3. Use `door.SendToggle()`. Generated calls omit the first parameter, which receives the relay sender id.
   ServerRpc accepts requests from observers. Check permissions and game rules inside the handler.
   ClientRpc takes a destination before the payload on send. MulticastRpc includes the host. Only the host
   sends these two routes. Events are transient. Replicated fields persist for late arrivals.
4. Properties are public partial get/set, host writable by default. Add Authority = NetAuthority.Owner to
   allow owner updates through the host. Supported values are bool, byte, ushort, int, uint, long, float,
   double, string, int enums, Vector2/3 and Quaternion. Use at most 64 properties per object. The generator
   orders members by name. All builds in a room must agree. Changes are batched per object at Poll or Flush.
   Poll sends higher Priority values first up to UpdateBudget (64 KiB by default). Deferred fields coalesce
   and age up. Explicit Flush, lifecycle messages and RPCs bypass the budget. Baselines send 32 objects per
   poll, with live updates to objects the peer has already received.
5. For dynamic visuals use RegisterPrefab with a local ManaModelLibrary, trusted asset and parent, then
   SpawnPrefab. For level nodes add the NetworkTransform script in the Inspector. Give instances unique
   NetworkKey values when the authored id is shared. The host drives these transforms. Avoid competing local
   physics writers. Set VisibleTo at the factory and call RefreshVisibility after visibility changes.
6. The net_status automation command reports peer, host term, RTT and cumulative bytes. ManaPrediction
   replays unacknowledged input for deterministic games. ManaSnapshotBuffer.TryRewind bounds historical
   queries. Rally continues to simulate its own cars and uses its custom snapshots.

## Room relay

Hera runs `wss://hera.manamarktea.com/relay/<room>` via ManaServers. The `mana_relay` role manages the
loopback-only service on port 8741. Caddy handles TLS alongside /flights/. Use the Multiplayer menu or
add `&relay=hera&room=forest&name=Bo` to a browser level URL. For local testing use

```powershell
dotnet run --project ManaRelay -- --urls http://127.0.0.1:7777
```

All players join, including the first, with `--join ws://127.0.0.1:7777/relay/forest`. Room names are case
sensitive, 1 to 32 ASCII letters, digits or hyphens. Empty rooms expire. To serve a local browser build
alongside the socket, add `--bundle <absolute path to the published wwwroot>` and append `&room=forest&name=Bo`
to the level URL. An HTTPS site needs a same-origin /relay/ WebSocket proxy or a Kestrel HTTPS endpoint.
The desktop and web launchers retry a dropped join three times with a fresh identity and a fresh snapshot.
The transport protocol is version 2. Update all clients and relays together.

## Recorded runs

`Mana/Code/Recording/` records, plays back, stores and shares runs for any game. The run server is part of `ManaRelay`:

```powershell
dotnet run --project ManaRelay -- --urls http://127.0.0.1:7777 --runs <folder> --courses <folder>
```

- `POST /runs/<board>` stores a run, `GET /runs/<board>` returns the board, `GET /runs/<game>/awards` its medals.
- A player's secret is made on their device and sent only when posting. The server keeps and returns only its hash, so
  nobody can post as somebody else.
- Limits: runs per board and per player, total disk, request size and rate (`ManaRunStore`, `ManaRunService`). Over the limit the
  slowest go first.
- `ManaRunSeason` names weekly boards, `<course>-w<week>`, from Monday 00:00 UTC. A day after a week ends
  `ManaRunAwards` gives the first three drivers medals in `awards.json`; 14 days after, the runs are deleted.
  **Back up `awards.json`**: the medals exist nowhere else.
- With `--courses`, only this week's boards of known courses are accepted, and `ManaRunCourse` checks each recording: start,
  gates at their splits, top speed, gaps and the final time. This shows a drive was possible, not that a person drove
  it. Replaying the player's inputs on the server would be the next step, and needs identical physics on every machine.
- With `--admin <file>`, `/admin` is a page to look after the runs at, behind one password (`ManaAdminLogin`, `ManaRelay/RunAdmin.cs`).
  Make the file with `ManaRelay --set-admin-password <file>`; it holds a salted hash. A run taken down stays in the folder as
  `.removed` until its week is cleared, so it can be put back and its driver's game cannot send it again. A new name for a
  driver, or a block, goes by their player key and is kept in `moderation.json`. Someone blocked can still start a new profile.

### Player profiles

With `--profiles <folder>` the server keeps players' saves too (`ManaProfileService`; the game's side is `ManaProfileSync`).
There are no accounts: a player is whoever holds the secret in their save.

- `POST /runs/<game>/profile/read|write|code|link`, each with the caller's `secret` in a JSON body. A write names the version it
  began from; if another device got in first it is answered 409 with that one, and the game joins the two and writes again.
- `code` gives eight letters, good once and for ten minutes, held in memory only. `link` trades it for the secret of the
  player who asked for it, and that player's runs, medals and given names take in the caller's. The caller's old secret leads to the new one from
  then on, so a third device follows.
- `code` with `recovery: true` gives 20 letters that work until another is made.
- Secrets are stored only sealed (AES-GCM), by the code or the older secret that opens them. Files are named by hashes.
- `code` and `link` are limited to 10 a minute for each sender and 300 for all.
- A save is what its player says it is: never take times or medals from it for a board.
- **Back up the folder**: progress of a player who lost their device exists nowhere else.

## 2D Sample co-op

Open **2D Sample**, select **Co-op**, enter a name and choose **Create a new room**. Give the code to a
friend on the same level. They enter it under **Co-op** and choose **Join room**. Both use the Hera relay.
The menu also shows the roster, the host and the option to leave. Anyone with the code can join.
For LAN play, launch one copy with the first command and the other with the second, substituting the host's address.

```powershell
dotnet run --project ManaEditor -- --play "Content/Levels/2D Sample.manalevel" --host --name Fern
dotnet run --project ManaEditor -- --play "Content/Levels/2D Sample.manalevel" --join 127.0.0.1 --name Pip
```

A/D moves, Space jumps, and a second Space jumps again. Hold F to draw the bow, hold W to aim up and
release F to fire. Each player controls their own camera and character, health and respawn point. Teammates
share pickups, enemy defeats, a clock and the goal. One player reaching the flag wins for everyone. Only
the course host can restart the team run. Joining a room replaces solo progress.

To use this on another level, add **Platformer Co-op** beside **Character** in the Scene Inspector and put
**Platformer 2D** on the Player Start. The mode uses that sprite sheet and the optional Bow on the same node.
For a shared patrol use an Enemy with Chase Radius zero. Chasing enemies still follow the local pawn.

- `ManaEditor/Code/Gameplay/Course/PlatformerNetwork.cs` uses a `ManaNetWorld` on channel 247, scoped by
  the mode id and the ordered ids of the pickups and enemies. Matching levels must preserve these ids.
- Each peer owns its movement, facing, pose and shot data. Observers interpolate a sprite with no body
  and replay the shot visually. The shooter reports the hit. Patrols and platforms use the relay clock.
- The host merges claims into replicated 64-bit pages. Each item counts once. Late arrivals receive the
  run and pages, and a restart advances the round so delayed claims from the last round are ignored.
  This trusts clients to report genuine touches, hits and finishes.
- After a Debug build, run `python Tools/Automation/platformer-coop.py` for two desktop copies, or append
  `--hera` for a fresh public room. Logs and captures land under `Artifacts/PlatformerCoop`. The check
  collects two coins, stomps a flying enemy, compares finish times and restarts with both players.
  `coop_log` reports local progress and remote poses. `coop_wait` accepts `name` of `players`, `coins`,
  `round` (with `count`) or `won`. `coop_restart` asks the host's local mode to restart. `coop_room`
  takes a player `name` and code in `path`, or `visible: false` to leave.

## Live checks (2026-12-18)

On Pine Forest Stage through Hera, Windows saw a Pixel 10 Pro player on foot and then in the blue car.
Both clients reported the other car and one remote engine voice while parked together. The phone waited
at the grid while the desktop stayed in the paddock. In a separate run, headless Chrome on the same PC
received the desktop car and Windows received the browser walker. Chrome loaded a locally served Release
build and connected to the public WSS relay. Two desktop processes agreed on the race start timestamp
with `python Tools/Automation/rally-race.py --hera --lag 100:20` in ManaGames.

On 2D Sample, two Windows processes shared pickups, an enemy defeat, the same finish time and a restart
through Hera. A locally served Chrome Release build joined Windows, received the first coin and sent a jump
and horizontal movement. Two F5 sessions in the editor left the saved level unchanged.

## Remaining work and limits

- Run a race across two PCs. Room names are routing keys. They provide no
  authentication. The host is a playing client, and finish times and movement still depend on client reports.
- A standalone relay allows handover using the successor's last received state. Hidden objects, unsent
  changes and private game state may be lost. Closing a desktop --host closes its embedded relay.
- Queues disconnect on overflow (512 frames). Profile large baselines and sustained congestion before
  introducing further compression or a datagram transport.
- Latency and jitter are checked (`--net-lag`). Wi-Fi interruptions are deferred.

## Trying it

```powershell
dotnet run --project ManaGames -- --play "Games/Rally/Content/Levels/Pine Forest Stage.manalevel" --host --name Ann
dotnet run --project ManaGames -- --play "Games/Rally/Content/Levels/Pine Forest Stage.manalevel" --join 127.0.0.1 --name Bo
```

In ManaGames, `python Tools/Automation/rally-race.py` after a debug build checks two local processes.

**Traffic graph:** `ManaPlaySession.ShowNetGraph` (the `net_graph` command; Rally's Multiplayer panel has a button)
shows sent and received KB/s and the round trip over the last 12 s, top right over the HUD (`ManaNetGraph`).
A Rally driver uses about 1.5-2.5 KB/s each way.

**A bad connection:** `--net-lag 150:50` holds this player's link back 150 ms each way plus up to 50 ms at random
(`ManaLaggedTransport`, in order as TCP is). `rally-race.py --lag 150:50` lags the second player. Checked
2026-12-18 at a 350 ms ping: race starts still agree to the millisecond, and a 40 mph bump knocks a parked car to
26 mph against 24 mph with no lag.
Append `--hera` to run them through a fresh public room on the HTTPS relay.
The log shows `[Net] Hosting`, `[Net] Welcomed as player N`, and `[Net] <name> joined`. Windows asks once to let
the host through its firewall.
