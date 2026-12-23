# Open work

What is still to do in the engine. Finished work, with notes on how it was built, is in `Todo-Finished.md`.

[ ] - Multiplayer (Plans/Multiplayer.md): WebSocket relay, owner-authoritative movement, snapshot interpolation.
    [x] Engine plumbing (2026-12-17): `Mana/Code/Networking/` -- relay, loopback and WebSocket transports, the
        in-process WebSocket relay server, `ManaNetSession` (peers, relay-assigned host, shared clock, channels),
        `ManaSnapshotBuffer`; `--host[=port]`/`--join`/`--name` on `--play` give modes `ManaPlaySession.Net`.
        Tests -- `NetworkingChecks`. Rally (ManaGames) is the first game: phases R1-R3 in the plan.
    [x] Replication (2026-12-18): ManaNetWorld, generated properties and RPCs, prefab and authored transforms,
        visibility, ownership, F5, net_status, room relay, browser join and Rally R2. See ReplicationChecks.
    [x] Public WSS endpoint on Hera (ManaServers mana_relay), Rally R3 avatars, engine audio and lobby.
    [x] Per-world hosts, --net-lag and the traffic graph (2026-12-18): see Plans/Multiplayer.md.
    [x] Rally through Hera (2026-12-18). Windows exchanged player state with a Pixel 10 Pro and with
        Chrome on the same PC. Two desktop clients agreed on the start time with --net-lag 100:20.
    [x] Second game (2026-12-18). 2D Sample's Platformer Co-op mode shares the course clock, pickups,
        defeats and goal. Checked through Hera on Windows and Chrome. See Tools/Automation/platformer-coop.py.
    Deferred: a race on two PCs and Wi-Fi interruptions.

[ ] - PC VR (Quest over Link, SteamVR; AGENTS.md "PC VR"): try the controllers (walk, snap turn, jump, fire, bow draw)
    and tracked hands in the headset and tune them; the HUD and menus in the headset with aim-ray pointing; comfort
    options (smooth turn, vignette while moving); a standing play space (floor height) for room-scale games.

[ ] - Auto-Normal looks really bad. Auto Normal Map is off by default; tune `ManaSpriteNormals` against a level and sprite
    that look wrong (Tools/Automation/Checks/sprite-normals.json reads fine).

[ ] - Terrain (Plans/Terrain.md): the path spline tool (flatten + paint along a draggable curve); caves and cliffs (a
    marching-cubes node over a density grid, reusing the voxel chunking). (Scatter instancing, fade and tree colliders
    done 2026-12-03, see Todo-Finished.md.)
    - 2026-12-16: the density volume exists -- `ManaVoxelVolume` (ManaCore/Graphics: sparse chunks, fill/add/carve,
      surface nets), used by Rally's Kestrel Caverns Stage in ManaGames. Still open: a level node with sculpt brushes
      (add/carve in the Terrain window), saving its density, and cutting the heightfield where it meets one.

[ ] - Project code cleanup (Plans/CodeCleanup.md): specify binding-wrapper lifetime and extract reviewed renderer resource
    owners (section 7); other mutable test hooks; register wasm-tools for SDK 10.0.402 (needs administrator rights).

[ ] - Cloth: tents and awnings (collision with a box or the ground, more pin shapes); pin a cape to the chest bone.
    (Sleeping out of view and a cape in the Sample Course are done, see Todo-Finished.md.)

[ ] - Lights: no depth pre-pass for the main scene (overdraw pays full lighting); a cell lists at most 256 lights.


[ ] - Imported scenes (Bistro): persist reparenting, duplication and authored nodes nested inside imported parts; improve
    the lighting against the ORCA references.

[ ] - Other platforms: the iPhone/iPad host and a macOS check of the web build.

[ ] - Planet (Planet Showcase): ~~the planet in the browser~~ (done 2026-11-16: published to the web selector; imagery,
    detail tiles, terrain, flights and the card all run there -- follow-ups: ~9 s of planet set-up under the loading
    screen on the one browser thread; the picture is not kept between visits); more aircraft models (two so far,
    an airliner and the An-2 for light aircraft, `FlightTrafficModels`: wide-bodies, business jets and a helicopter
    would want CC0 models of their own; 95% of OpenSky's rows carry no category, so the adsbdb type could pick them); sharper imagery below ~5 km than Blue Marble's 500 m (Sentinel-2
    cloudless is 10 m, stricter licence); the two ~100 ms stalls in the first seconds after loading.
