# Multiplayer replication

Online play for level game modes, starting with Rally (ManaGames repo). Written 2026-12-17. The user approved
letting the agent make the decisions below; revisit any of them freely.

## Goals and limits

- Two to eight players in one level over a LAN or the internet, on desktop, phones and the browser alike.
- Basic first: everyone sees everyone else drive, races start together and results agree. Making cheating hard and
  hiding a bad connection perfectly come later, if a game needs them.
- The engine supplies game-neutral plumbing. Each game decides what to replicate and who owns it.

## Decisions

| Question | Decision | Why |
|---|---|---|
| Transport | **WebSocket**, one binary message per frame | The browser can open nothing else without WebRTC's signalling and STUN/TURN. Phones and desktop have it built in (`ClientWebSocket`). TCP's head-of-line blocking is acceptable for small 30 Hz snapshots. |
| Topology | **A relay (star)**. Every player is a client of the relay, the host included | The browser cannot accept connections, so peer-to-peer would need WebRTC. The relay is game-neutral and small, so it runs inside a hosting desktop player (`--host`) or headless on a server. |
| Authority | **Owner-authoritative movement**. Each player simulates its own car and sends its state; the others show it. **The host decides shared rules** (countdown start time, results) | No input lag for anyone, and it needs no rollback or prediction code. Rally's car is deterministic enough per player, and others only watch it. Cheating does not matter yet. |
| Host | The connected peer with the **lowest id** | Everyone works it out alike, without a message. When the host leaves, the next lowest takes over. |
| Time | **The relay's clock**, estimated by pings (the reply with the shortest round trip of the last 8; small corrections eased in) | Snapshots carry relay time, so blending and a shared "go at T" need no extra agreement. |
| Remote objects | **Snapshot interpolation 100 ms behind** (`ManaSnapshotBuffer<T>`). Past the newest snapshot, hold it (a game may extrapolate) | Smooth at 30 Hz with one late packet absorbed. 100 ms of visual lag on other cars is invisible in a time trial. |
| Collisions between players | The local car **bumps off remote cars as immovable**. Pushes on a remote car are dropped, because its owner's next snapshot wins | Cheap and stable. A shared physics owner per contact can come later. |
| Starting a session | `--host[=port]`, `--join <address>`, `--name <name>` on `--play` (process-wide options, like `--vr`). The session lives for the whole run | Testable from scripts today. A lobby screen comes later. |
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
- Remote cars are immovable obstacles for local bumps (`Bump`).
- Checked with two processes on one machine (`--host` and `--join 127.0.0.1`, scripts logging `rally net`): each
  saw the other's car move, and the host's copy was released when the joiner quit. `RallyNetChecks` in the
  ManaGames tests. Ping on localhost reads about 10 ms, because frames are only read once a frame.

### Phase R2: race together

- The host sends a countdown start time on the shared clock when every driver waits at the arch (reusing
  `RallyGridSlot`'s staging). Everyone's `RallyRun` counts down to the same instant. Clocks are measured from it.
- Finish times go to the host, which sends the results; the finish card lists everyone.
- A remote player who resets or restarts just jumps: the snapshot buffer is cleared on a teleport flag.

### Phase R3: polish

- Remote players on foot: replicate the walker (position, yaw, animation clip) with the character model.
- Engine sound for nearby remote cars (`RallyAudio` with a lower mix, as `RallyDuel` does).
- Name tags over remote cars, a player list in the HUD, connection status and ping.
- A lobby: Host / Join buttons on the start screen and in the pause menu, so no command line is needed.
- Stargates: every player follows the host to the next level, or each travels alone and the hello sorts them.

## Later engine work

- A headless relay on hera behind nginx TLS (`wss://hera.manamarktea.com/relay`), as an Ansible role in
  ManaServers, so the browser build can join. It needs a `ManaEditor --relay` mode or a small console project.
- Rooms on one relay (a room code in the Hello), so a public relay can hold many games.
- `ManaNetSession` in editor play (F5), not only `--play`.
- Latency and loss simulation flags (`--net-latency 0.15`) using `ManaLoopbackTransport.Latency` and a WebSocket wrapper.
- A `net_*` command-file family (`net_host`, `net_join`, `net_log`) and a two-process automation check
  (`run-commands.ps1` starting a host and a joiner).
- Generic replication helpers once a second game needs them: a `ManaNetReplicated` component for node transforms,
  ownership transfer, and reliable events with acknowledgement (only if a transport loses messages).
- WebRTC data channels, only if TCP stalls become a real problem.

## Trying it

```powershell
dotnet run --project ManaGames -- --play "Games/Rally/Content/Levels/Pine Forest Stage.manalevel" --host --name Ann
dotnet run --project ManaGames -- --play "Games/Rally/Content/Levels/Pine Forest Stage.manalevel" --join 127.0.0.1 --name Bo
```

The log shows `[Net] Hosting`, `[Net] Welcomed as player N`, and `[Net] <name> joined`. Windows asks once to let
the host through its firewall.
