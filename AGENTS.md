# ManaEngine

C# .NET 11 renderer / game engine using Silk.NET for windows, input, audio and OpenXR. Target platforms are **macOS (arm64)** and **Windows**. **WebGPU** is the graphics backend on every platform: wgpu-native 29 on desktop and phone, Dawn's emdawnwebgpu in the browser, through our own generated bindings (see "WebGPU bindings and libraries"). The legacy OpenGL backend has been removed.

## Projects

| Project | Role |
|---|---|
| `ManaCore` | Shared interfaces and data types (no graphics dependency) |
| `ManaGraphics` | WebGPU backend implementation, WGSL shaders |
| `Mana` | Engine layer — scene graph, components, renderers, game modes |
| `ManaUI` | Retained-mode MVVM UI framework (no graphics dependency — headless-testable) |
| `ManaPixelFx` | pixelfx's painter, particles and effects ported from JS, pixel for pixel (no graphics dependency); `PixelEffects` lists the ported ones |
| `ManaTests` | Headless test suite for all systems; suites live in `Code/<System>/` |
| `ManaEditor` | Voxel editor app (the main runnable executable) |
| `Samples/TargetPractice` | The sample game -- a level game mode in a project of its own, its content data (`README.md` there): prefabs in `Content/Prefabs/Target Practice/`, HUD `Content/UI/Target Practice HUD.manaui` bound to its view model, sounds on cues; `ManaEditor` references it and lists the mode in `ManaLevelGameModes`; level `Content/Levels/Target Practice.manalevel`, check `Tools/Automation/Checks/target-practice.json` (`target_shoot`, `target_log`, `target_look`) |
| *Games* | Live in their own repo, **ManaGames** (`github.com/ManaMarkTea/ManaGames`; Contour, Foundry, Runner, Train Yard Wars, Yacht Jousting, Code Screensaver). It adds this repo as a submodule, has its own app that wraps `ManaEditor` (`ManaEditor.Program.Main`) and registers the games' level game modes, scripts and loaders -- `ManaContentMounts.GameFolders` mounts each game's `Games/<Name>/Content`, `ManaProjectFolder.RootOverride` points Content/Assets/Library at this checkout, and ManaEditor's internals are visible to its `ManaGames` assembly. The engine has no game in it |
| `ManaEditor.iOS` | The game natively on iPhone/iPad: `VoxelPlayGameMode` on wgpu-native's Metal backend (`Tools/Mobile/build-wgpu-ios.sh` makes wgpu-native's iOS release into a framework), a platform window and touch controls through `IManaWebGpuNativeHost`, and `Game/` in the bundle (`Tools/Mobile/game_assets.py`). Deploy with `-App ManaEditor.iOS`; `Documents/commands.json` on the phone runs as `--command-file` (`@@DOCUMENTS@@` for paths). Build settings are `ManaIosHost.props`, which the ManaGames repo's `ManaGames.iOS` (the games on the phone: `Tools/deploy-phone.ps1` there) imports with `game_assets.py --games`. Touch controls are a lettered gamepad (A/B/X/Y, RT/LT; X is a mode's `TouchAction`) in a bar under the picture, on the phone and the web alike; a mode asking for `ManaTouchControls.Fingers` gets the whole screen and draws its own, the hosts handing every finger and the tilt (CoreMotion, Android's gravity sensor, the browser's `deviceorientation`) to `ManaTouchInput.Shared` -- Rally's seven driving schemes |
| `ManaEditor.Android` | The game natively on Android phones: `VoxelPlayGameMode` on wgpu-native's Vulkan backend (its official arm64 release, fetched and checked by `Tools/Mobile/fetch_wgpu_android.py`) in a SurfaceView, Choreographer frames, the same lettered pad as an Android view, a software mixer into AudioTrack. Game files ship as apk assets (`game_assets.py`) unpacked into the app's files folder once per new apk. Builds on Windows with the `android` workload and Android Studio's SDK and JDK: `Tools/Mobile/deploy-android.ps1` (`-Project` for the ManaGames repo's `ManaGames.Android`, `-Commands` a script for the next launch, `@@DOCUMENTS@@` = `/sdcard/Android/data/<app>/files`, where logs and screenshots land; `adb logcat -s Mana`). Settings in `ManaAndroidHost.props`; engine projects are not restored per Android runtime (`GlobalPropertiesToRemove`). Android remakes its surface whenever the app returns to the front: the host bumps `ManaWebGpuNativeHost.SurfaceGeneration` and the renderer moves onto the new one |
| `ManaVoices` | Voice lines in a character's voice from a short sample: Chatterbox (MIT) through ONNX Runtime, desktop only; `ManaEditor --speak requests.json results.json` (Plans/Voices.md) |
| `ManaStories` | The story builder: checks a story, writes the command script ManaEditor films it from (poses, idle life, mouth from each line's loudness, camera tracks), draws its titles and cards, and has ffmpeg caption, mix and encode it; `ManaEditor --story <story.json>`, the Story Timeline preview and a game's reel command use it (Tools/Stories/README.md). The C# port of `story.py`, script for script: Python's random numbers included (`StoryRandom`) |
| `ManaLidar` / `ManaLidar.Core` | iPhone LiDAR room scanner (`net11.0-ios`, built on the Mac; `ManaLidar/README.md`) and its Apple-free half -- ARKit mesh (or fused ARCore depth) plus keyframe photos to a simplified, textured, unlit GLB that Mana opens |

**Runnable entry point:** `ManaEditor`

## Design in the editor first

Games and levels are made in the editor; code supplies the rules and behaviour. Before writing code that decides
*what is in a level* or *what something looks like*, ask whether a person could place or tune it in the editor -- if so,
it belongs in the level or a prefab, not in code.

- **Layout is level content.** Paths, routes, spawn points, gates, checkpoints, scenery placement and per-level numbers a
  designer would change are nodes in the `.manalevel` carrying scripts (a `ManaComponent` whose public properties the
  Inspector shows and the level saves), registered with `ManaLevelComponentScripts`. A game mode reads its own level's
  nodes (the scene whose `GameModes` holds the mode) -- Contour's waypoints and Rally's route are the examples.
- **Looks are prefabs** (see Code Style): code places them and moves named parts.
- **Code that builds from authored data previews it.** When a mode turns authored nodes into geometry (a road from route
  points, a forest from its settings, a board from a seed), override `EditorPreview` so the level shows the result while
  it is edited and rebuilds as markers move -- no blind edits that only show on F5.
- **Generators are tools, not the source.** A procedural layout is fine as a one-off to make a starting point, saved into
  the level and edited from there; never regenerate a level the user has edited.
- **Settings over constants.** A file's tuning constants are for engine feel; anything one level might want different
  is a script or mode property instead.

## Build & Run

Needs the **.NET 11 SDK** (11.0.100 or later); the web build also needs its `wasm-tools` workload
(`dotnet workload install wasm-tools`). Windows downloads its wgpu-native once on the first build.

```bash
dotnet build
dotnet run --project ManaEditor

# The game, standalone: one level, no editor UI
dotnet run --project ManaEditor -- --play "Content/Levels/Sample Course.manalevel"

# The editor, opened on a level
dotnet run --project ManaEditor -- --level "Content/Levels/Sample Course.manalevel"

# Test suite — no GPU or window required; exits non-zero on failure
dotnet run --project ManaTests

# One system's suites only
dotnet run --project ManaTests -- ManaUI

# Results in a window, drawn with ManaUI itself (filter, failures-only, re-run)
dotnet run --project ManaTests -- -gui
```

**PC VR (Quest over Link / Air Link, or SteamVR), Windows:** Use VR on the editor viewport toolbar or Start VR / Stop VR
at the top right during play (F5 in the editor or standalone). In scripts, set `vr` with `visible` or log its state with
`name: "status"`. Use `--vr` or `MANA_VR=1` to start with VR enabled. The window mirrors the headset and displays
the current status.
Every Windows Vulkan device is made with the extensions headset runtimes share images through (`ManaXrSession`'s common
list; `--vr` adds the runtime's own), which is what lets a session start later -- our wgpu-native's hal reads them from
`WGPU_MANA_VK_*_EXTENSIONS`, and `Tools/Native/WgpuXr/mana_xr.rs` exports the raw Vulkan handles and wraps the runtime's
swapchain images. `ManaXrSession` (`ManaGraphics/.../WebGPU/Xr/`) makes the session on wgpu's own device and a swapchain per
eye; each frame `ManaWebGpuContext.RenderXrEyes` draws and submits the eyes one after the other (they share the frame
uniform), and the window tone-maps the last one again, letterboxed; while it runs the window neither vsyncs nor limits,
so xrWaitFrame paces. The headset's local space stands on the game camera turned by its heading only (`ManaXrEyes`).
`MANA_VR_SCALE` (0.5..2) scales the eye resolution.
Controllers and hands: `ManaXrInput` reads one OpenXR action set each headset frame (grip and aim poses, sticks, trigger,
grip, A/B/X/Y, stick clicks, menu, haptics; bound for Meta Touch, Valve Index and the simple controller) and, where the
runtime has XR_EXT_hand_tracking, both hands' 26 joints. `ManaXr.LeftController`/`RightController` (with `Vibrate`) and
`LeftHand`/`RightHand` hold them in world space for game code. `ManaXrControllerKeys` presses them as a desktop player's
keys through `ManaXrInputContext` (the input every Windows run is wrapped in), so every game mode plays unchanged: left
stick walks the way the head faces (W/A/S/D against the camera's heading; Shift when pushed home or clicked), right stick
snap-turns 30 degrees (`ManaXr.TurnYaw`) and goes up/down (E/Q), A/X jump (Space), right trigger fires (left mouse),
right grip draws (F, the bow), menu is Escape. `ManaXrControllerVisuals` draws the controllers with an aim ray, or the
tracked joints, re-posed at eye time (`ManaWebGpuSceneMeshes.Repose`) from the frame's own prediction. The sky fades its
constellation lines by `gaze` (the camera's forward), not the screen centre, which differs between the two eyes'
off-centre frusta. The window's UI (HUD, menus, the editor's panels) shows in the headset on `ManaXrPanel`: drawn into a
texture of the window's size each frame, placed 1.4 m ahead and a little low, carried with the head and turned toward it
only past 40 degrees; where the right ray touches it is the mouse (a dot marks it) and the trigger clicks. The left
controller's Y shows or hides it (`ManaXr.ShowPanel`).

**WebGPU bindings and libraries:** `ManaGraphics/Code/Graphics/WebGPU/Bindings/WebGpu.g.cs` is generated from
wgpu-native's `webgpu.h` and `wgpu.h` by `Tools/Native/WgpuBindings/generate.py` (Silk.NET-shaped names, `api.Call(...)`;
structs start from the C API's `_INIT` defaults; `wgpu.h`'s extras are desktop-only), with `mana_webgpu.c`, the browser's
pointer-taking twins of the functions that pass structs by value. Windows ships our own wgpu-native build
(`Tools/Native/build-wgpu.ps1`: the VR exports), kept as a release of this repo (`wgpu-native-<version>-mana.<n>`, with
`THIRD-PARTY-NOTICES.txt`) that ManaGraphics downloads once and checks (`ManaWgpuRelease`/`ManaWgpuSha256`) and routes the
imports to as `wgpu_native_mana.dll`; macOS and Linux take wgpu-native's official builds from `Alimer.WebGPU.Native`; iOS
the official release (`build-wgpu-ios.sh`). To move to a new wgpu-native: regenerate the bindings from its headers, rebuild
and re-release the Windows DLL, bump the package and the iOS tag and hashes, and check Dawn's header against it (the
browser must match).

Add coverage by dropping a suite in `ManaTests/Code/<System>/` and registering it in the suite list in
`ManaTests/Code/TestRun.cs`. Suite files end in `Tests.cs`, and live under the system they exercise --
asset and model logic under its own project, not under ManaUI because a panel happens to call it.

- **Unit tests stay fast:** test one rule with a small set-up, never by playing a whole match or level out (that is
  what the `--command-file` scripts are for). The run ends with its slowest suites; one over a second or two is a smell.
- **Suites run in parallel.** Never change process-wide state in one (`ManaContentAssets.Root`, the working directory,
  a static setting) -- it leaks into whatever else is running. Build a fresh `ManaWorld`/`ManaContext` per suite.
- **When the normal output is locked** (a debugger holding `Artifacts/Bin/ManaEditor`), build the tests elsewhere and
  run the dll: `dotnet build ManaTests -o Artifacts/testcheck` then `dotnet Artifacts/testcheck/ManaTests.dll`.
- **Content checks are strict:** `ContentAssetChecks` loads every prefab and every bundled level and fails on any load
  warning; bundled level roots must sit at x and z >= 32 (the scene offset) with cameras clear of the zero-axis walls;
  every picture a `.manasheet`/`.manaslice` names must exist in its pack.

## Testing levels with scripts

The editor can be driven by a JSON script instead of a person: `ManaEditor --command-file <script.json>` runs the
steps one per frame (`Mana/Code/Automation/ManaCommandRunner.cs` holds the commands every app has and a `Register(type, handler)` hook, format in `ManaCommandFile.cs`; the editor-only ones -- open_level, prefabs, panels, grid maps, bow -- are registered by `ManaEditor/Code/Automation/VoxelCommands.cs`) and is how
anything visual or interactive gets checked -- in-app screenshots, not desktop captures (those can show the user's
other windows). `Tools/Automation/run-commands.ps1` does the plumbing: writes the script, runs the editor from the
repo root, waits for it to quit and prints what it reported. `@@OUT@@` in a path becomes `Artifacts/Automation/<Name>.png`;
`@@PHOTO@@` becomes `DevPhotos/<today>` (`-PhotoDir` sends those somewhere else for a look first).

```powershell
dotnet build ManaEditor -o Artifacts/AutomationBin      # a separate output, so a running editor or debugger is no problem
./Tools/Automation/run-commands.ps1 -Name course -Commands '[
  {"type":"open_level","path":"Content/Levels/2D Sample.manalevel"}, {"type":"wait","frames":240},
  {"type":"play"}, {"type":"wait","frames":90},
  {"type":"teleport_player","position":[100,1.3,40]}, {"type":"wait","frames":45},
  {"type":"log_player","name":"desert"}, {"type":"screenshot","path":"@@OUT@@"},
  {"type":"quit"}]'
```

| Command | Fields | Does |
|---|---|---|
| `open_level` | `path` | Opens a level in the editor, as File > Open does |
| `wait` | `frames`, or `seconds`, or `until` (seconds since the script began) | Holds that many rendered frames (loading, physics settling, an animation), or that long; `until` keeps a run's steps at fixed times |
| `describe` | `name` | Says what the script is doing, in the small label shown along the bottom while it runs with about how long is left. Start every script that somebody may be watching with one. The label stays out of screenshots (`"visible": true` keeps it in one) and films |
| `move_camera` | `position`, `target`, `frames`, `background`, `fov` | Puts the editor camera somewhere, facing a point; with `frames`, glides there eased (`background` lets the script go on meanwhile); `fov` sets the vertical field of view in degrees (55 by default) |
| `view` | `name`, `rect` (x, y, width, height: shares of the window from its top left), `position`, `target`, `fov`, `visible` | An extra camera (`ManaView`) at `position` facing `target`, drawn into `rect` over the main picture; `visible: false` takes it away (`name: "*"` all). Fixture: `Tools/Automation/Checks/extra-views.json` |
| `select_node` | `name` | Selects a node by name (brings up its Inspector and gizmo), or a scene by name (its level settings and game modes) |
| `screenshot` | `path`, `clean` | Writes the next frame to a PNG (WebGPU only); `clean` leaves out every panel and the HUD -- the scene across the whole window, copied before the UI is drawn, so the window keeps its HUD. Works with the window covered or the screen locked: a `--command-file` run then draws off-screen, at up to 60 frames a second |
| `wind` | `position` (speed m/s, direction degrees, gustiness) | Sets the world wind (`ManaWind`): 0 is a glassy pond, 2.5 the default breeze, 4 a fresh one, 12+ chop |
| `gizmos` | `visible` | Editor helpers (axes, markers) on or off -- off for pictures |
| `post_fx` | `visible` | The viewport's Post FX switch: screen effects (a RetroFilter...) while editing; toggles without `visible` |
| `depth_of_field` | `value` (blur, share of the picture's height, 0.008), `radius` (metres in focus), `visible` | A lens's depth of field over whatever is open; without `radius` it focuses on the camera's subject; `visible: false` takes it off |
| `wireframe` | `visible`, `name` | The View menu's wireframe overlay on or off (toggles without `visible`); `name: "normals"` does the vertex normals |
| `record` / `stop_record` | `path` (folder), `frames` (fps, 30), `clean`, `visible`, `settle` | Saves every frame as `<path>/00000.jpg..` at a fixed step (1/fps a frame, so a slow save never speeds the game up); `record` with no path changes `clean`, and `visible: false` holds capture without ending the take. `settle: true` films each frame only once the planet's ground, lines and pictures have finished loading for it (`ManaFilmWait`), for films where waiting beats pop-in. `Tools/Automation/sizzle.py` joins the takes of `Content/Scripts/Sizzle Reel.json` into an MP4 |
| `rehearse` | `motion.camera`, one `[x, y, z, tx, ty, tz]` a pose | Before a settling `record`: takes the camera to each pose and waits for all it needs, which then stays loaded, and as sharp, until the take ends (`ManaFilmWait.Keep`), so nothing changes detail as the camera zooms. `take settled, … N loaded something` in the log should be near 0 |
| `play` / `stop_play` | | Enters and leaves play mode (F5) |
| `teleport_player` | `position` | While playing, moves the character -- to look at a stretch of a level without walking there |
| `walk_player` | `position` | While playing, walks the character to a world point as click-to-move does (turning to face the way) |
| `drive_player` | `position` (right, forward), `name` (`run`, `jump`) | While playing, holds the movement keys as a player would, until the next one; with no `position`, lets go |
| `change_character` | `name` (`pack\|name`) | While playing, turns the player into another character in place |
| `characters_drill` / `characters_report` | `name` (`Stand`, `Walk`, `Run`, `Jump`, `Laps`, `Clips`) / `path` | In the Character Field level: sets the whole line-up going; writes each one's measured speeds, jump and foot slide as CSV |
| `trace_player` | `path` | While playing, writes the character down every frame (place, speed, facing, clip, feet, camera) as CSV; with no `path`, stops and saves |
| `log_player` | `name` | While playing, logs `Command file: player <name> at <feet>, grounded <bool>` |
| `sky` | `name`, `skyDateTime`, `timeOfDay`, `frames`, `background` | Sky mode by name (`Day`, `DayNightCycle`, `Space`, `Photo`); `skyDateTime` is an ISO-8601 instant, `timeOfDay` holds a selected hour on that date, and with `frames` the day runs forward to it |
| `dirty_report` | `path` | Writes each open level's saved snapshot and a fresh capture (`<path>.saved.json`, `.now.json`) -- identical means it opens unchanged |
| `open_prefab` / `open_asset` / `review_changes` | `path` / `path` / `name` | Edit Prefab; a sheet or slice in the Sprite Asset window (or rules in the Generator); Review Changes on an instance |
| `set_theme` | `name` (`Dark`, `Light`, `LCARS`, `Kenney`) | Switches the active ManaUI root theme; available in every ManaUI-enabled app |
| `designer_select` | `name` | Selects an element by name in the layout the UI Designer has open (`open_asset` opens one) |
| `designer_pick` | `name` (`Property`, `Command`, `Context`) | Opens the designer's path picker for the selected element, grouped by view model |
| `designer_bind` | `name`, `path` | Binds a property of the selected element (`text`, `grid.row`...) to a view model path; with no `path`, opens that row's picker |
| `open_panel` / `open_tools` | `name` / | Brings up a panel by id; drops down the viewport bar's snap options |
| `emission` | `name`, `position` (rgb), `frames` (strength x100) | Sets emission on every mesh under a node |
| `dump_environment` | `path` | Saves the reflection cube's six faces as `<path>.face0..5.png` (+X -X +Y -Y +Z -Z) |
| `anti_aliasing` | `name` (`Off`, `Fxaa`, `Smaa`, `Msaa`) | Sets Scene Inspector > Lighting > Anti-aliasing. Fixture: `Tools/Automation/Checks/anti-aliasing.json` |
| `lighting` | `name` (`exposure`, `ibl`, `light`), `value` | Sets one of Scene Inspector > Lighting's sliders. Inside a probe volume `ibl` scales only the sky's share of the baked light, not lamps bounced |
| `material` | `name`, `position` (metallic, roughness) | Sets metallic and roughness on every mesh under a node -- `[1, 0]` is a mirror |
| `drop_to_floor` | | Drops the selection onto whatever is below it (the End key) |
| `gizmo_mode` / `scale_box` | `name` / `name`, `position` | Translate, Rotate or Scale; drags a Scale box handle of the selection (`+x`, `-y`, a corner `-x+y`) to a world point and logs the node's position and scale |
| `viewport_menu` | `position`, `name` | The viewport's right-click Add menu at a world point; with `name` (an entry, e.g. `Cube`) picks it and logs the new node's position and scene |
| `ui_click` | `name`, `count`, `preset` (`right`, `double`) | Clicks what has `name` written on it, as a person would: the topmost, or the `count`th on screen. Fails when it is missing, covered or switched off |
| `ui_set` / `ui_type` | `name` (row label), `part` (text) / `name` (text) | Types into the field on a labelled row and presses Enter; types into whatever has the focus |
| `loading_screen` | `visible`, `name` (a level), `value` (0..1) | Standalone play: holds the loading screen up for a picture |
| `ui_read` | `name` (a tag for the log) | Logs all the words on screen, in drawing order, to find what `ui_click` can use |
| `grid_autotile` / `grid_generate` | see `ManaCommandFile` | Paints a road preset through cells; runs the WFC generator |
| `planet_detail` / `planet_status` / `planet_merge` | `name` (planet, default `Earth`); detail: `position` (longitude, latitude), `count` (target zoom, default 7); merge: `position` (root face, row, column) | Desktop planet checks: request detail, log streaming counters, or merge a root's refined children. Fixture: `Tools/Automation/Checks/planet-streaming.json` |
| `bow` | `name` (`hold`, `hold_up`, `release`) | Holds or lets go of the Bow's fire key while playing, so a script can shoot |
| `touch` | `name` (`down`, `move`, `up`, `tilt`, `clear`), `count` (finger id), `position` ([x, y] shares of the window from its top left; tilt: [x, y, z] gravity in the device's frame) | A finger or the phone's tilt for a mode that draws its own touch controls (`ManaTouchControls.Fingers`, read from `ManaTouchInput.Shared`) |
| `import_filter` | `name` | Types into the Import panel's filter (e.g. a pack name) to bring its models into view |
| `profile_reset` / `profile_dump` | `path` | Frame profiler: start fresh; write the per-scope report |
| `profile_report` | `path`, `frames` (600) or `seconds`, `background` (record while the script goes on), `name` (an earlier run's `.json`) | Times that many frames on the CPU and the GPU and writes a page (`.md`) and its numbers (`.json`): what holds the frame up, each GPU pass with its draws and triangles, CPU scopes, the heaviest objects, the slowest frames; with `name`, what each took before. World Perf's **Record a report** is the same. `Tools/Profiling/profile.py` runs a build and takes them at given times. Use a release build with `MANA_UNCAPPED=1`, and compare runs on the same machine only. New GPU passes call `Gpu.PassTimer.Time` before they begin |
| `log_meshes` | `count` (groups, 30) | Logs what the frame draws grouped by name with numbers taken out, largest first, with vertices -- which kind of thing a high mesh count is made of |
| `log_memory` | `name` | Logs live managed memory after a full collection, the GC heap and committed bytes -- compare a level against another, or before and after a change |
| `memory_report` | `value` | Logs the fields holding the most managed memory (40, or `value` of them), each with its megabytes and objects (`ManaMemoryCensus`); takes a few seconds |
| `mesh_memory_report` | `value` | Logs which nodes' meshes hold the most (30), alike names counted together: look here first when a level is heavy |
| `gpu_report` | `path` (optional) | Live GPU object counts by kind from wgpu-native's registry (buffers, textures, views, bind groups, pipelines, command buffers), and what moved since the last call; desktop/mobile only. Run it twice with a still scene between: a climbing count is a leak. Blind to wrapper handles such as pass encoders. `Tools/Automation/Checks/gpu-leak.json` |
| `audio_test` / `audio_status` | | Plays a diagnostic tone and logs device availability/volume; reports source, playing-loop and loading-error counts. Pass `-Sound` to the automation runner to hear playback. Startup logs the selected desktop output device. |
| `terrain` | `name`, `position`, `target` ([radius, strength, layer]), `count` | `sculpt`/`off` turns sculpting on the selected (or first) terrain on and off; a brush name (`raise`, `lower`, `smooth`, `flatten`, `noise`, `paint`) dabs it `count` times at a world `position` (flatten levels to its y), one undo step. Fixture: `Tools/Automation/Checks/terrain.json` |
| `save_as` | `path` | Saves the open level to `path` as File > Save Level As does (renamed to match, editing carries on in the copy); without `path`, drops the Save As box down |
| `debug_view` | `name` | The PBR debug view by name or number (Scene Inspector > PBR debug): `Light Count`, `Light Cells`, `Shadow Cascades`, `View Depth`, `Ambient Occlusion`, `World Normal`... `Off` for the shaded picture. Fixture: `Tools/Automation/Checks/debug-views.json` |
| `measure` | `name`, `position` | The measuring tool: `distance`/`radius`/`path`/`ray` (turn it on in that mode; `ray_out`/`ray_up`/`ray_down` set the ray), `click`/`hover` at a world `position` (projected to the screen and snapped exactly as the pointer would be; logs what it snapped to and the last measurement), `finish`, `clear`, `stay`/`free`, `metric`/`imperial`, `off` |
| `retro` | `name` (`Default`, `VHS`, `Console`, `CRT`), `count` (lines), `visible` | The retro filter over whatever is open, winning over any RetroFilter script; `visible: false` takes it off (`ManaWorld.RetroFilterOverride`, never saved) |
| `place` / `remove` | `name`, `path` (model or `.manaprefab`), `position`, `yaw` (degrees), `scale` / `name` (`*` clears) | Stories: puts a model, character or prefab in a never-saved "Story" scene (`StoryCommands`); characters start on `idle` |
| `animate` / `walk` / `face` | `name`, `clip`, `loop`, `speed` / `position`, `frames`, `clip`, `background` / `target`, `frames` | Stories: plays a clip; walks there (walk clip, then idle; 1.4 m/s without frames); turns to face a point |
| `title` | `name`, `path` (PNG), `position` (screen x, y in -1..1), `scale` (share of screen height), `visible` | Stories: a picture held in the scene just in front of the camera, so the retro filter pixelates it |
| `talk` / `move` / `attach` / `detach` / `show` / `hide` | `name`, `poses` / `motion` / `parent`, `part`, `position`, `rotation`, `upright` / `effect`, `scale`, `position` | Stories: a face pose a frame; per-part offsets a frame (`[x, y, z, rx, ry, rz]`, and a seventh number for its size, a share of the placed one); carry a prop on a part; switch meshes and lights on or off with a pixelfx puff |
| `story_preview` | `path` (a story), `count` (one shot), `name` (`stop`, `clear`) | Stories: the Story Timeline panel's preview -- compiles the story's script and plays it live in the viewport with its sounds |
| `overlay` | `name`, `path` (a picture), `position` ([width, height]), `size` (the story's frame), `motion.overlay` ([centre x, centre y, scale, opacity] a frame, frame pixels); `name: "*"` with `visible: false` clears | Stories: a caption or card drawn over everything, clean recordings included, sharp above the retro filter (`StoryOverlay`, the WebGPU context's `OverlayRoot`) |
| `camera_track` / `light` / `stage_light` / `floor` | `motion.camera` ([x, y, z, tx, ty, tz, fov] a frame) / `name`, `position`, `color`, `value` (intensity), `radius`, `shadows` / `value` / `visible` | Stories: a per-frame camera path (shakes, zooms); a point light on the stage; the set's ambient, fill and soft glow (under 1) as a share of the level's own; the editor grid floor on or off |
| `select_flight` | `name` (callsign or ICAO address; none clears), optional `path` (recorded OpenSky snapshot) | Picks a flight in a planet's traffic as the viewport's flight search does. A snapshot replays from the current frame and replaces the live feed |
| `quit` | | Closes the editor (always end with it, or the runner times out) |

Reference scenes for rendering checks live in `Content/Levels/Tests/` (not in the web selector), with the scripts that
drive them in `Tools/Automation/Checks/` -- `./Tools/Automation/run-commands.ps1 -Name shadows -File Tools/Automation/Checks/shadows.json`.
`Shadow Contact` (shadows meeting their casters, objects in shadow, low sun) and `Reflections` (a mirror slab and ball --
their material is in the level; compare each shot with the matching `-sky` one), `Sprite Normals` (lit Kenney sprites
under a raking lamp: made normal maps on the left, flat on the right; `sprite-normals.json`), `Terrain` (hills, a path and a
pond; opens clean, footing on the slopes, a scripted sculpt; `terrain.json`), `Cloth` (flags, a banner and a sheet in
still air, a breeze and a gale; `cloth.json`), `Pixel FX` (a row of imported pixelfx effects facing the camera, day and night; `pixel-fx.json`), `Point Shadows` (two shadow-casting lamps in a dark room, one inside its
glowing shade as imported fixtures are; the light icons; the AO view; `point-shadows.json`), `Retro Filter` (the
RetroFilter script over a few coloured shapes; `retro-filter.json`), `Retro Filter Scoped` (a Children-scoped one over one
group, the rest sharp; then Post FX off; `retro-filter-scoped.json`), `Sprite Stack` (stacked slice sheets from
above, top-down, low and through the retro filter; `sprite-stack.json`). Add a scene and a
script there whenever a rendering bug is fixed.
Game-mode checks (Train Yard Wars' bots, Foundry, the Code Screensaver) live with the games, in the ManaGames repo.

Patterns that work:
- **Does a level open clean?** `open_level`, `wait`, `dirty_report`, then compare the two files -- the same means
  nothing about it changes just by being opened (a level that reads as modified on open is a bug).
- **Is the footing right?** In play, `teleport_player` above each platform, `wait`, `log_player`; a respawn back at
  the start or `grounded False` is a fall-through. Restart play (`stop_play`, `play`) before each moving platform --
  they keep moving along their path.
- **A picture of play:** `play`, `wait` ~120 frames, `screenshot`. Editor screenshots include the panels: crop to
  the viewport, whose rectangle depends on the layout (open the PNG once and read it off).
- **Story videos** (portrait MP4s for Instagram/TikTok): a story is a game's `Games/<Name>/Content/Stories/*.json` in the ManaGames repo -- never the engine's, which holds no
  content -- (shots with sets, an action
  timeline, titles, captions, cards, music, sounds); `ManaEditor --story <absolute path>` (`ManaStories`) checks, films
  (`--window-size 1080x1920`, xvfb and lavapipe on a headless server) and encodes it -- no Python; any ffmpeg will do (the engine draws
  captions and cards over the picture as it films: the `overlay` command). `Tools/Stories/generate.py "<idea>"` still has Claude write one
  against `catalog.py`'s list of what exists. `Tools/Stories/README.md`.
  `Content/Levels/Stages/Empty Stage.manalevel` is the bare floor sets are built on.
- Scripts worth keeping -- tours, highlight reels, demos -- live in `Content/Scripts/` (`Highlights/Showcase Levels.json`,
  `Highlights/Sample Course Tour.json` shoot DevPhotos with `@@PHOTO@@`); one-off scripts and every output belong in
  `Artifacts/` or the session scratchpad.

## Benchmarks

Checked-in downloadable levels live in `Content/Levels/Downloaded/` (Bistro has five). A level's optional `downloads`
array names source ZIPs by `file`, HTTPS `url`, and `sha256`: opening it fetches/verifies the ZIP in `Downloaded/`, imports
it into `Library/Imported/`, then loads its authored nodes. Capture/save preserves these declarations. Bistro is
desktop-only (`web.publish` false): the browser can neither fetch nor convert the pack, and the build machine never
imports it. The web publisher follows `Library/Imported/` files only for web-published levels (a level of that kind
needs `--prepare-level-assets` before publishing; imported DDS textures start at their 512 px mip). `Tools/README.md` inventories
the maintained tools; retired initial level generators must not be used to overwrite authored content.

Big third-party scenes are downloaded, never committed. **Downloaded scene packs:** zips in `Downloaded/` (gitignored,
kept as they came) show in the editor's Scenes panel and Level menu under Downloaded; opening one imports it -- in the
background, progress in the status line -- into `Library/Imported/<zip name>/` (private, regenerable) and opens its
first level, and later opens skip straight there while the zip is unchanged (`import.json`; bump
`ManaDownloads.ImporterVersion` to redo every import). `ManaEditor --import Downloaded/<pack>.zip` does it headless.
The importer (`ManaEditor/Code/Imports/`, `ManaSceneImporter`) unzips, converts each FBX to glTF in process with ufbx
(`ManaEditor/Native/Fbx`: `mana_fbx.c` over vendored ufbx, built per platform by `Tools/Native/build-mana-fbx.ps1`/`.sh`
and committed; `ManaFbxConverter` writes the glTF -- Bistro's three scenes take seconds), rebuilds the materials from the pack's texture naming (`<name>_BaseColor`/`_Specular` or
`_ORM`/`_Normal`/`_Emissive`; DDS referenced where it lies; normal maps flipped when the pack's readme says DirectX --
BC5 inside its blocks), puts every part's pivot at its geometry (exported scenes leave them at the origin), and writes
a level per scene: placed at (100, >=8, 100), batched by the renderer (`mergeParts`), a `ProbeVolume` over it, the
file's camera, its directional light as the sun (as bright as the engine's own) with the HDR its `.pyscene` names as
the Photo sky and exposure 1.6 -- plus a `<scene> Night` level lit by a light at each glowing piece; a scene with no sun
gets those lights in its own level. glTF/GLB scenes in a pack are placed as they are.
`python Tools/Benchmarks/bistro.py` downloads NVIDIA ORCA's Amazon Lumberyard Bistro (CC-BY 4.0, ~900 MB) and the
ORCA site's renders (`Downloaded/Bistro reference/`, the 2017 Lumberyard ones, lit differently).
`Tools/Benchmarks/bistro-benchmark.ps1` imports it if need be, builds Release and reports load time, GPU memory and fps
with the profiler's top scopes from pbrt-v4's three Bistro cameras and an overview (`-NoBlockCompression` for the RGBA
comparison, `-Capped` for the editor's normal pacing, `-Night` for the night level).
`MANA_UNCAPPED=1` turns off vsync and the frame limiter (which otherwise paces to the display's refresh rate, 120 when unknown); `MANA_NO_BC=1` decodes DDS as a GPU without BC would.
A Mesh node's `mergeParts` keeps the imported hierarchy editable while the renderer caches merged geometry per
compatible opaque material (`ManaStaticMeshBatcher`); edits to imported parts are saved as `meshParts` overrides.
It is merged in the model's own space, so one that moves as a whole (a `Motion`) keeps its mesh and copies share it; parts
moving against one another are drawn singly. Hide such a model whole, never part by part: each change merges it again.

DDS (`ManaDds`, `ManaCore/Imaging/`): BC1-5 and 32-bit RGBA, read with every mip. Where the device has
`TextureCompressionBC` the texture cache uploads the blocks as they are (flipped in place, as decoded pictures are);
elsewhere -- the browser, phones, thumbnails -- `ManaImageCodec.Load` decodes level 0. Normal maps may be two-channel
(BC5): `pbr_irradiance.wgsl` rebuilds z from x and y for every map.

## Quality

`ManaQuality` (ManaCore) is what the scene costs as one level, Low, Medium or High, read each frame: ambient occlusion,
SMAA and depth of field (High only), the per-pixel sky, how far the sun's shadows reach (`ShadowShare`), and how far a
game shows its scenery (`DrawShare`, which the game multiplies its own draw distance by). It starts from the GPU's name
(`Detect`; phones keep their own profile and a `--command-file` run is always High), and a game's options screen or
`MANA_QUALITY` sets `Choice`, which holds. In the browser `ManaAutoQuality` times the frames: over 45 ms for 2 s lowers the
level, then the scene's resolution (75%, 55%, 40%); quick ones raise them; a lower resolution that did not help is given
back, as the processor is what is slow. Changes are logged as `[Quality]` and shown on the page's GPU mark. Only the
scene is scaled (`ManaSceneScale`): the canvas and the UI keep the screen's every pixel.

To try a weak GPU on a PC that has built-in graphics as well: `MANA_GPU=integrated` (desktop; `profile_report` times each
GPU pass there), or start Chrome with `--force_low_power_gpu`.

On built-in graphics the cost is work per pixel, not draw calls, triangles or memory (Rally at Low: the processor took 7 ms
of a 38 ms frame, and a seventh fewer triangles saved 0.3 ms). So in a shader that fills the screen: use a gather instead of
several reads (`textureGatherCompare` in `include/shadows.wgsl`), skip a search when one read can say there is nothing to
find (`include/outline_composite.wgsl`), and tone-map once before a filter that reads its neighbours (`fs_smooth`).

## Testing the web build

GPU particle stress testing: `Tools/Automation/benchmark-gpu-particles.ps1` builds Release and sweeps the
`GPU Fountain` in `Content/Levels/Particle Garden.manalevel` from zero to 10 million. The `gpu_particles`
command takes `name` and `count`; `profile_dump` includes GPU emitter/particle counts. `GpuParticleEmitter`
is an additive, procedural WebGPU script with fixed lifetimes, sampled birth poses and world-space gravity, plus
swirl, turbulence, bursts and streaks (the garden's showcase); see `Plans/GpuParticles.md`. `transform_node` takes a node `name` and optional `position`/`rotation` (Euler radians);
the moving-emitter check is `Tools/Automation/Checks/gpu-particles-world.json`.

Publish (`dotnet publish ManaEditor.Web/ManaEditor.Web.csproj -c Release`, AOT, a few minutes), serve it
(`python ManaEditor.Web/serve.py 8123`), then drive headless Chrome with `node Tools/WebAssets/webdrive.mjs <out dir>
'<steps>'` -- `go`, `wait`, `waitFor` (console text), `shot`, `press`/`down`/`up` (key codes), `eval` (page
JavaScript). The page console is the game's log: `[BrowserPlay] Spawned` means a level is up, and the browser
logs the score (`[BrowserPlay] Coins x/y`) for scripts; the HUD itself is ManaUI, as on desktop. Things that only break there: the trimmed build
strips reflection metadata (types made by JSON need `DynamicDependency` and parameterless constructors), assets come
from the catalog rather than a checkout, and files can be locked by Defender mid-build (just build again).

`ManaEditor.Web` is the combined browser-wasm/WebGPU host: its default page is the play selector, and `?mode=editor` starts the full editor. Publish once with `dotnet publish ManaEditor.Web/ManaEditor.Web.csproj -c Release -m:1`, serve with `python ManaEditor.Web/serve.py 8123`, and use the same Chrome driver for both modes. A successful build alone is not enough: Chrome's WebGPU validation catches shader and pipeline issues that the desktop backend can miss. Firefox differs again (its shader compiler, its Web Audio): `node Tools/WebAssets/webdrive-firefox.mjs <out dir> '<steps>'` drives it the same way, in a real window because headless Firefox has no WebGPU adapter.

A slow machine: the console's `[WebGPU] adapter:` line says which GPU the page got (a laptop with two should get the fast
one -- we ask for `high-performance` -- and "software fallback" means the CPU is drawing). The page's settings go lighter
for weaker cards: Quality (`?quality=low|medium|high`; see "Quality"), Resolution 1080p/720p (`?resolution=`, a pixel
budget for the scene; `full` keeps it full),
Graphics Phone (`?rendering=mobile`), Sky Simple (`?sky=simple`). `[Hitch]` lines come at most every 30 frames, so a
steady low frame rate shows as one line every few seconds.

Browser-specific lessons and limits:
- The browser links Dawn's emdawnwebgpu (`--use-port=emdawnwebgpu`, pinned by .NET 11's Emscripten 6.0.2) and calls it
  through the same generated bindings as desktop; its `webgpu.h` matched wgpu-native 29's for every call, struct and enum
  we use. Functions passing a struct by value go through `mana_webgpu.c`'s twins (the wasm P/Invoke table cannot pass
  them), and `WGPUBool` crosses as a plain uint. Recheck Dawn's header against wgpu-native's when either moves.
- Adapter and device requests are the native ones with `AllowSpontaneous` callbacks, answered as the page's promises
  settle while C# awaits; their userdata is a request ID (`ManaWebGpuInitializationRequests`), so a late answer after a
  cancelled start is released, not routed. Readbacks use `AllowProcessEvents`, pumped each frame as on desktop.
- WGSL fragment operations requiring uniform derivatives (`textureSample`, `fwidth`) must run before fragment-varying branches. Naga's uniformity analysis can also reject derivative-dependent code textually after a divergent branch, even when it is hoisted out of the branch body.
- RID-specific web hosts need referenced projects to declare `RuntimeIdentifiers=browser-wasm`, and their `ProjectReference`s need `SetTargetFramework` for that RID. Do not rely on `-r` propagation to select the browser target.
- Mesh import is glTF/GLB only through SharpGLTF on every platform. The rigged glTF skinning/animation path still lacks a validated browser fixture.
- The planet (Planet Showcase) plays in the browser: `ManaLevelAssetPreloader.PlanetAssets` fetches the Natural Earth files it reads (published from `Assets/GeoData` by `publish_assets.py`'s `PLANET_DATA` -- keep the two alike); its picture is 4096 wide there and detail tiles get the 50 m borders; GIBS, the Terrarium tiles, adsbdb and the relay all allow cross-origin reads. The browser keeps terrain height sampling on the CPU (`IHeightSamplingComputeDevice.CanSampleHeights` is false). `PlanetPlay` drives a planet level each frame in both play modes.
- The tab's heap stops at 2 GB, and its files live in that heap: browser play logs `[Memory]` every 10 s. Pictures decoded
  once and dropped (streamed tiles) use `ManaImageCodec.LoadOnceAsync`, not `PrepareAsync`, whose cache (capped at 256 MB)
  is for assets loaded later. Nothing is cached to "disk" there (Terrarium tiles; detail tiles are deleted once
  unwanted), and planet patches stop at 129 vertices across (257 on desktop): a low pass held 1.2 GB of vertex arrays.

## Deploying ManaLidar to the phone

`ManaLidar` (iOS) builds only on the Mac, and `ManaLidar.Android` deploys from the Mac too. On Windows, check the iOS
app compiles first -- `dotnet build ManaLidar/ManaLidar.csproj -t:Compile` type-checks it against the real iOS
bindings without a Mac (the `ios` workload is installed here) -- then deploy:

```powershell
./Tools/ManaLidar/deploy-ios-from-windows.ps1        # or the VS Code task "Deploy: ManaLidar to iPhone (from Windows, via the Mac)"
```

It finds the Mac by itself (Bonjour `_sftp-ssh._tcp`, `Tools/ManaLidar/FindMac.cs` -- the first Mac with Remote Login
on; here, ManaPotion), pushes this PC's **committed** HEAD over SSH into a deploy copy on the Mac
(`~/.mana-deploy/ManaRenderer`, branch `incoming`, built detached) and runs `Tools/ManaLidar/deploy-ios.sh` there,
which builds, signs, installs and launches on the iPhone (plugged into the Mac or Wi-Fi paired). Commit first:
uncommitted changes are not sent. No GitHub is involved, and the Mac's own checkout (another session may be working
in it) is never touched. On the Mac itself: `Tools/ManaLidar/deploy-ios.sh [Debug|Release]`, and
`Tools/ManaLidar/deploy-android.sh` for the Android app.

**What an iPhone interprets.** Its code is compiled ahead of time, and whatever the compiler missed runs in an interpreter,
many times slower. `BUILD_ARGS=-p:EventSourceSupport=true` on `deploy-ios.sh` and `MANA_LOG_INTERPRETED=1` when launching
list those methods in `Documents/interpreted.txt`. Content that does not load is said on the console (`[Problem]`) and
counted in a script's label.

- **One-time setup:** the Mac account name is kept in `%LOCALAPPDATA%\ManaRenderer\mac-user.txt` and this PC's SSH
  key is installed on the Mac. Signing uses a keychain of its own on the Mac (`~/.mana-deploy/signing/`, made by
  `setup-mac-signing.sh` on the first deploy, which asks the Mac's login password once to copy the signing identity
  out of the login keychain); its random password never leaves the Mac. `-ResetSigning` redoes it (a renewed
  certificate). `-App ManaEditor.iOS` deploys the engine app instead of ManaLidar, `-Device` picks an iPhone or iPad,
  `-Console 60` prints a minute of the app's own output after launch.
- **Why each piece is there:** an SSH session finds the Mac's login keychain locked, which breaks both codesign
  (`errSecInternalComponent`) and Git's GitHub login (`-25308`) -- hence the signing keychain, and pushing straight
  to the Mac instead of pulling. Commands run in `zsh -lc` or `dotnet`/`git-lfs` are not on the PATH. A push into a checked-out
  branch is refused, hence `incoming` and the detached build.
- **iOS ahead-of-time code is not the desktop's:** the iPhone build got `Vector2` arithmetic wrong (V shifted, U
  right), tearing textures until `ScanAtlas`/`ScanTextureBaker`/measure snapping moved to plain floats. Code that
  runs on the phone avoids `Vector2` maths; `ScanAtlas.Verify` refuses a layout off the texture rather than saving it.
  It also reads a `Vector3`/`Vector2` array element with a 16-byte load, past the array's end: an array ending at an
  unmapped page crashes (`EXC_BAD_ACCESS` at a page-aligned address, now and then). Hot loops over vector arrays read
  them as floats (`MemoryMarshal.Cast<Vector3, float>`, as `ManaWebGpuMesh.BuildVertices` does). Symbolicate a phone
  crash with `atos -o <app>/ManaEditor.iOS -l <base>` on the Mac (`devicectl device copy from --domain-type systemCrashLogs`).

## What assets there are

`Assets/` holds every binary asset: the model and picture packs (`*.zip`) and the engine's own (`Audio/`, `Fonts/`,
`Materials/`, `Models/`, `Planet/`, `Textures/`; `Mana.csproj` copies those into the output as `Assets/...`). Asset
references are `Assets/...` paths (an old `Mana/Assets/...` still resolves). `Assets/Catalog.md` lists every model the
project can place -- each pack in `Assets/*.zip` and the loose `Assets/Models` -- with its size in metres (and its origin when not centred on the ground) and its animation clips,
plus the picture packs and `Content/`'s own prefabs and sprite assets. Read it before laying out a level or a prefab
rather than opening packs. It is generated: `python Tools/Assets/catalog_assets.py` after adding or changing a pack
(the content checks fail on a pack it is missing); `--sheets` also draws each pack's previews into
`Library/AssetPreviews/<pack>.png`, to see what the pieces look like.

## Level previews

The Scenes panel and the web selector show `<level folder>/Pictures/<level>.jpg`. Saving a level that has none saves the
view it was saved from (clean, 16:9, 800 x 450; `LevelPreviewCapture`); File > Save View As Preview (`save_preview`)
replaces it. `python Tools/Automation/update-scene-thumbnails.py --missing [--apply]` shoots every level without one.

## Thumbnails

`EditorAssetServices` owns the browser library and thumbnail worker per editor world; the editor disposes them on close. Workspace panels and native pop-outs use that owner's services. `MeshThumbnailImages` keeps thumbnail coordinates and pixels per image atlas, shared only by roots using the same atlas.

The editor's Import and Project panels make a model's or asset's thumbnail the first time its tile is on screen and keep it in
`Library/Thumbnails/` (gitignored, one PNG per asset; the cache version in `MeshThumbnailCache` forces a redo). To fill it all at
once -- a fresh checkout, a new pack -- run `dotnet run --project ManaEditor -- --precache-thumbnails` (headless, all cores, a few
seconds; repeat runs only make what is missing). These are the same CPU renders the web previews in `Assets/Generated/Thumbnails/`
are baked from; the live editor draws new ones with the GPU instead.

## Working conventions

- **DevPhotos:** when something visual works for the first time, save a screenshot of it to
  `DevPhotos/<yyyy-mm-dd> <what-it-is>.png` (e.g. `2026-09-30 2d-biome-castle.png`) -- an in-app capture, cropped
  to the viewport, of the feature at its best. It is the project's visual record; one per milestone, not per tweak.
- **Plans/Todo.md** is the user's list (finished items go to Plans/Todo-Finished.md). Mark items done (`[x]`) with a short note of what was built and where, and add any
  open follow-ups under the item, so the state of things can be read there between sessions.
- **The Sample Course is the source of truth:** patch `Content/Levels/Sample Course.manalevel` by hand or by script,
  never regenerate it -- it carries authored audio and tuning that a rebuild would lose. Other levels too: edit by
  node id, keep every id.
- **Artifacts/ has a fixed layout** (gitignored; build output and tool output only):
  `Bin/`, `Obj/` the normal build; `AutomationBin/` the one separate editor build for scripts; `testcheck/` the one
  separate test build; `Automation/` script screenshots and logs; `Package/` standalone game builds; `Tools/` downloaded
  tools (butler). Anything else -- one-off scripts, logs, test runs, browser profiles -- goes in `Scratch/` (or the
  session scratchpad), which anyone may empty. Do not make new top-level folders or `-o Artifacts/<NewName>` builds:
  each is another copy of the engine, hundreds of MB.
- **Other agents edit this repo at the same time.** Files can change under you: edit by anchor (the surrounding
  text), not by line number, and stop any running `ManaEditor.exe` before building it. Commit only your own files
  (`git add <paths>`, never `git add -A`) -- the working tree can hold someone else's unfinished change.
- **Code comments:** one or two lines, saying why, not what; no essays.
- **Commit and push** working steps as they land, with a message saying what changed and why.
- **GitHub Actions:** do not manually trigger workflows unless the user explicitly asks. Let the daily deployment run to save compute.
  The web build (`.github/workflows/build-web.yml`) runs on a self-hosted Linux runner, `[self-hosted, linux, x64, zeus]`,
  not GitHub's hosted Ubuntu, so the machine needs what those images have built in: `git`, `gh` (the change check and the
  Pages artifact cleanup call `gh api`; the job's token is passed in, no `gh auth login`) and `libatomic1` (the Node.js in
  the Emscripten workload pack loads it), plus a distro `actions/setup-python` supports (Ubuntu) and a few GB of disk --
  the workspace stays between runs. Debian/Ubuntu: `sudo apt-get install -y git gh libatomic1`. .NET installs into the
  runner account's `~/.dotnet` (it cannot write `/usr/share/dotnet`), where the workload cache also looks. A new
  `command not found` or missing `.so` on that runner is a package to install there, not a workflow change.

## Architecture

- **Scene graph:** `ManaWorld` → `ManaScene[]` → `ManaSceneNode` tree → `ManaComponent[]`
- **Cameras:** one `CameraComponent` (`World.MainCamera`) flies in the editor; anything else that drives it is an
  `IManaCameraRig` attached with `AttachRig` (evaluated after the scene moves; an attached camera takes no fly input) and
  let go with `DetachRig(rig)`. The character's `ManaSpringArmComponent` is one (`IManaCameraLookRig`: it takes mouse look);
  a game mode that frames the shot itself uses `ManaComputedCameraRig` (the ManaGames repo's Train Yard Wars and Yacht Jousting) or its own rig
  (`RunnerCamera`), and detaches it on `Suspend` (F8) -- never by borrowing `ShouldCapture*Input`.
- **Extra views:** `ManaWorld.Views` holds `ManaView`s -- more cameras, each drawn into a `Rect` of the window (shares,
  from the top left) over the main picture: picture-in-picture, a mirror, debugging close-ups, a split screen's other
  half. A view has its own `Position`/`Rotation` (`LookAt`), `FieldOfViewDegrees`, clip planes, or a `Rig`
  (`IManaCameraRig`, evaluated after the scene moves, as the main camera's is). `Background` (a flat linear colour) stands in for the sky
  past a short far clip -- inside a cave the sky would show through the cut-off rock. `CreateRenderScene` hands them over as
  `ManaRenderScene.Views` (`ManaRenderView`, projection made for the rectangle's shape); the context draws each before
  the main picture into a `ManaWebGpuViewTarget` of its own size (HDR, bloom, depth; kept between frames), submitted on
  its own as the VR eyes are, then tone-maps it into its rectangle under the UI. A view draws only meshes within its far clip (a short one makes a close-up cheap) and
  reads the main picture's sun-shadow cascades (drawn last frame) rather than redrawing them -- far from the main camera
  it is unshadowed --; it has lights but no
  ambient occlusion, reflection capture, probe bake or post-effect masks (`ManaWebGpuFrame.ExtraView`)
  and FXAA in place of SMAA, so keep them few and small. Off while VR draws. The main camera still fills the window, so
  true split screen (the main camera in half) is not there yet.
- **Engine pieces for games** (use these before writing a game's own): `ManaModelLibrary`/`ManaModel` (models and
  prefabs, read once, placed as shared copies, "Owner" parts painted -- the look only), `ManaPrefabs` (`Spawn` a prefab
  with its scripts, colliders and sounds, `Find` a named part, `Despawn`; the app sets the spawner, the editor does),
  sound cues (`ManaAudioCueRouter.EmitAt(node, cue)` plays whatever `AudioSource` there listens for it), `ManaShapeMesh` (many coloured shapes as one mesh),
  `ManaMeshBatch` (static scenery merged into one mesh per texture), `ManaStrategyCamera` (top-down view: zoom to the
  pointer, drag, quarter turns, bounds; its own rig), `ManaFixedStepClock` (fixed ticks, speed, pause, alpha),
  `ManaSoundBank` and `ManaMusicPlayer` (sounds by path, music crossfades).
- **Frame time:** `ManaCore.Runtime.ManaFrameClock` is stepped once at each frame's start (`ManaTime.UpdateTime`): `Seconds`
  (the sky, wind, light flicker, glow, shader `frame.time`, water ripples) and `UnixSeconds` (live aircraft). Anything that
  animates reads it, never a clock of its own, so everything moves by the same amount within a frame.
- **Multiplayer:** `Mana/Code/Networking/` (Plans/Multiplayer.md). Every player is a WebSocket client of a game-neutral
  relay (`ManaNetRelay`; in-process on a `--host[=port]` player via `ManaWebSocketRelayServer`, the host's own link a
  `ManaLoopbackTransport`), joined with `--join <address>` (`--name` names the player). Modes get `ManaPlaySession.Net`
  (`ManaNetSession`: peers, a relay-assigned host with a term, the relay's clock as `Time`, numbered channels), polled
  before they tick. Movement is the owner's (send your own state ~30 Hz, show others through `ManaSnapshotBuffer` 100 ms
  behind); shared rules are the host's. `ManaNetWorld` replicates host-spawned `ManaNetObject`s: `[Replicated]` partial
  properties and `[ServerRpc]`/`[ClientRpc]`/`[MulticastRpc]` methods, generated by the `ManaNetGenerator` analyzer; the
  `NetworkTransform` script replicates a level node. Rooms: `ManaRelay` (Kestrel) serves `/relay/<room>`, live on hera as
  `wss://hera.manamarktea.com/relay/<room>` (ManaServers `mana_relay`). Rally (ManaGames) is the first game.
- **Recorded runs:** `Mana/Code/Recording/` (Plans/Multiplayer.md, "Recorded runs"). A game writes its state into a
  `ManaRecording`, plays it back with `ManaPlayback`, and shares finished `ManaRun`s through a `ManaRunBoard`
  (`--runs <http address>`; offline it holds the player's own). `ManaRelay --runs <folder>` stores them,
  `--courses <folder>` refuses impossible ones, and weekly boards (`ManaRunSeason`) end in medals (`ManaRunAwards`).
  `--admin <password file>` adds the page at `/admin` to take runs down and rename or block drivers (`ManaRunModeration`).
  Ghosts fade by dithering and set `MeshRendererComponent.CastsShadows` false. `Saving/ManaPlayerSave` keeps a player's
  progress and their secret; `ManaProfileSync` keeps it alike on all their devices, linked by a code, through
  `ManaRelay --profiles <folder>` (`ManaProfileService`).
- **Render loop:** `BaseGameMode` drives update + render. `ManaGameModeGraphicsBridge` finalizes material texture data for WebGPU. `ManaWorld.CreateRenderScene()` collects mesh instances each frame.
- **WebGPU frame:** `ManaWebGpuContext` owns the frame skeleton and shutdown order; `ManaWebGpuNativeDevice` the native
  handles and their (desktop or browser) bring-up, `ManaWebGpuWindowSurface` the swap chain
  and depth targets, `ManaWebGpuSceneRenderer` the scene half of the frame. Each piece of that is a
  `ManaWebGpuRenderPass` that owns its pipelines and overrides the hooks it draws in (`Prepare` before the scene pass,
  `DrawScene` inside it, `AfterScene` after it), registered in frame order with `AddPass` in `CreateScenePipelines`:
  environment capture, shadows, sky, materials, particles, the debug overlays, outline. A new effect is a new pass
  class, not more context code. Passes read the frame through `ManaWebGpuFrame`; shared layouts, samplers and the frame
  uniform are `ManaWebGpuSceneBindings`, resident meshes `ManaWebGpuSceneMeshes`, reflection cubes
  `ManaWebGpuEnvironment`; thumbnails, captures and the ManaUI compositor are services of their own. Meshes alike are
  instanced: the material pass draws opaque PBR meshes with the same geometry (`ManaMeshCpuData.GeometryHash`) and
  textures as one draw (`pbr_irradiance.wgsl` built with `MANA_INSTANCED` reads each one's object uniform from an
  array), and the shadow pass does the same for opaque casters (`shadow_depth_instanced.wgsl`); per-frame instance data
  goes through `ManaWebGpuInstanceBuffer`. The material pass draws only `ManaWebGpuFrame.VisibleMeshes` (bounding spheres meeting the camera's frustum, tested camera-relative); `Meshes` keeps everything for shadows, point shadows and the environment capture, which off-screen meshes still reach. Copies of one mesh share its GPU vertex and index buffers (`ManaWebGpuSharedGeometry`, by CPU mesh data; `Unshared` data keeps its own), and a mesh's environment-capture bindings are made only when the capture first draws it. Procedural meshes publish with `PublishGeneratedGeometry` so their build-time vertex objects are dropped. `ManaWgslPreprocessor` takes `#if NAME` blocks for such variants. Every owner of GPU objects derives from
  `ManaWebGpuDeviceObject` (borrowed `Api`/`Device`/`Queue`, `Dispose`); handles their owner releases do not. Folders are
  namespaces: frame stages in `WebGPU/Pipelines/` (`.Pipelines`, overlays `.Pipelines.Overlays`), GPU data in `Resources/`
  (`.Resources`), things that draw or compute on request in `Renderers/` (`.Renderers`); browser interop is in
  `Graphics/Browser/`.
- **ManaUI is the only UI framework.** ImGui was removed entirely (package references, controllers, the `Draw*` hooks and every `*PanelView.cs`); a mode with `EnableManaUi` off now has no UI at all rather than an ImGui fallback. Retained-mode, two-pass WPF-style measure/arrange, lambda-based bindings, docking. Everything draws as one instanced SDF primitive, so a frame is a single draw call. The engine layer owns the tree (`Mana/Code/UI/ManaUi/ManaUiHost.cs`), laid out at the window size over the display scale (`UiRoot.ScreenScale`, from `ManaDpiScale`; `MANA_UI_SCALE=1.5` multiplies it to try a scaled layout -- pointer input is divided by it, and anything mapping UI positions to window pixels multiplies) and hands `ManaWebGpuContext.UiRoot` a finished draw list, which the backend submits in the tone-map pass. Views live under each project's `Code/UI/ManaUi/` folder. Pen input: pointer
  events carry `Kind` (Mouse/Pen), `Pressure` (a mouse reports 0.5 while a button is down), `IsEraser` and `PenSamples` (every pen
  reading since the last event, for smooth strokes); on Windows `ManaWindowsPen` (attached by `ManaUiHost`) subclasses the window to
  read WM_POINTER pen data and passes each message on to GLFW unchanged, and turns off press-and-hold. Elsewhere a pen is a mouse. Game inventories and toolbars use the slot widgets
  (`ManaUI/Code/Controls/Slots/`): `ItemSlot` (bevelled well, icon, shortened count, hotkey, selected/unavailable/progress),
  `SlotGrid` (fixed columns, empty wells to `MinimumRows`), `Hotbar` (numbered rows), `PanelFrame` (titled frame with an
  inset well), `ItemIcon` (an atlas picture, or stock vector shapes until there is art) and `SlotStyle` (industrial
  palette or `FromTheme`); Foundry's HUD is the example. A HUD with cards over it is a `LayerStack` (`ManaUI/Code/Layout/`): widgets in `PushLayer()`s, cards
  `Push(card, hidesBelow)` -- a card that hides what is below takes those layers away while it shows (Rally's finish card).
- **Levels:** `.manalevel` JSON in `Content/Levels/` (an optional `sky` block -- `mode`, `dateTime`, `timeSpeed`, `constellationLines` -- sets the sky on open; see `Night Sky` and `Particle Garden`). A level can place another (`kind: Level`, `level` a content path such as `@BrindleBay/Levels/Glasshouse Cafe.manalevel`, `levelOrigin` the placed level's point that lands on the node -- a story set's [48, 0, 48]): its nodes load beneath it, turned and moved with it, its player start and game modes stay its own, and only the reference is saved -- a town made of its locations, each still a level of its own (`ManaLevelLoader.LoadLevelInstance`; `LevelInstanceChecks`). A level holds only what somebody placed -- a node is saved when it carries a `ManaLevelSource` (`Mana/Code/Levels/`), which `ManaShapeFactory` and the mesh import paths set as they build. Demo scenery (grid planes, planet, borders) has none and is never captured, because it comes back from the code that generates it. Voxel grids go in as a palette plus one base64 blob. Capture/load live in `ManaEditor/Code/Levels/`.
- **Grid maps:** `ManaGridMapNode` (`ManaEditor/Code/GridMaps/`) is Godot's GridMap -- cells of (palette index, quarter turns) painted from a palette of mesh assets. Each palette asset loads once and its tiles share its meshes; tiles are editor-transient children, so a level saves the palette and one cell blob, never the tiles. Painting lives in `VoxelEditorGameMode.GridMap.cs`, switched on from the Grid Map tool window (`GridMapToolManaView`), which floats while a grid map is selected and exists only then (`GridMapEditing` holds the brush; its Blank brush clears). Each palette item has its own `GridMapItemSettings` -- cells covered, fit-or-fixed scale, turn, align (Model, as authored, by default). Maps have layers; the cell API works on `ActiveLayer`, and a hidden layer builds nothing. `ManaEditorGizmos.Visible` (the viewport bar's gizmo toggle) hides editor-only scene helpers. The editor room (256 units, centred on the origin, with the world axes drawn on its floor by `grid.wgsl`) shows only its floor; its walls, ceiling and coves come up while drawing voxels (`SyncGridRoomWalls`) or with `ManaEditorGizmos.ShowRoom` (the viewport bar's room toggle). Auto-tile sets (`GridMapAutoTile.cs`) are roads and the like: palette items tagged with the sides they join on, re-picked with their neighbours as cells change; `GridMapAutoTilePresets` holds the Kenney defaults, all editable in the window.
- **Terrain:** `ManaTerrainNode` (`Mana/Code/Nodes/`) is a heightfield centred on its node: `SamplesX` x `SamplesZ` heights
  `Spacing` apart, four paint layers (weights per sample, blended into the vertex colours; the material's albedo is white),
  drawn and collided as editor-transient patches of 32 cells, each with its own triangle-mesh body -- `Apply(dab)` rebuilds
  only the patches a brush touched. Saved as `ManaLevelTerrain` (deflated base64 heights and paint, `ManaLevelTerrainCodec`).
  The Terrain window (`TerrainToolManaView`) floats while one is selected; brush state is `TerrainEditing`, pointer input
  `TerrainInputController`, the ring `TerrainBrushOverlay`. Reference: `Content/Levels/Tests/Terrain.manalevel`.
  A `Scatter` script on a terrain (`ManaScatterComponent`: `models` -- a `[ModelPath]` list with the Inspector's picker of
  prefabs and models --, `layer` 0 grass/1 dirt/2 rock/3 sand, `density` a square metre, `minimumPaint`, `maximumSlope`, `seed`,
  `avoidRoads` (on: roads and junctions stay bare, plus `roadMargin` metres; `ManaRoadFootprint`),
  `scale` [min, max], `followSlope`, `randomTurn`, `maximumCount`, `sway` (how much they bend in the wind),
  `fadeDistance` -- copies past it are not drawn, dithering away over its last quarter --, `colliders`/`colliderWidth` -- a box trunk per copy) strews model copies on a
  jittered grid where that layer is painted, regrown 0.3 s after the terrain's `Revision` changes. Copies are not nodes:
  the component is an `IManaRenderInstanceSource` drawing them from a `ManaCopyField` (below; never saved; clicks fall
  through to the terrain). The Terrain level grows grass, a wood and rocks this way (~2,900 copies).
  The layers are drawn with ground pictures (on by default; the Inspector's Level JSON > Layers turns them off, saved as
  `"textured": false`): `Assets/Textures/Terrain/terrain_albedo.jpg`/`terrain_normal.jpg`, a 2 x 2 atlas of the CC0
  grass, soil, granite and sand packs made by `Tools/Terrain/make_terrain_atlas.py` (each pulled toward its layer's
  flat colour). The patches' GPU vertex colour is the four paint weights (`ManaMeshCpuData.ShaderColors`; the CPU
  colours stay for the probes) and they draw with the PBR shader's `MANA_TERRAIN` build, which tiles each quarter every
  4 m in world space and blends them by weight sharpened by brightness, so edges break up rather than smear.
- **Roads:** a `Road` script on a node (`ManaRoadComponent`) lays a road through its children that carry a `RoadPoint`
  (`lanes` 1-8, `width` 0 = as wide as the lanes), in order; Add Node > Road makes one with four balls to drag, which it
  hides in play. `style` is Dirt, Sand, CityAsphalt, CountryAsphalt or Rainbow; `colors` overrides its colours (several
  make bands), `loop` closes it, `oneWay` drops the yellow line, `taper` is how gradually lanes are added, `blend` scales
  how far edges fade, `solid` gives it a collider. With `followGround` it lies on any `ManaTerrainNode` under it, smoothed
  and lifted wherever the ground would come through (the terrain itself is never changed); off, it keeps its points'
  heights and is a slab in the air. In `Mana/Code/Roads/`: `ManaRoadPath` is the sampled centreline (width, lanes, bank,
  height), `ManaRoadLook` the table of styles -- a new one is an entry there --, `ManaRoadMesher` the meshes: surface,
  fade (alpha-blended over the drawn ground) and paint, in 40 m stretches. All three are plain data, so games can measure
  a road and tests need no GPU. Reference:
  `Content/Levels/Tests/Roads.manalevel`, check `Tools/Automation/Checks/roads.json`.
- **Road junctions:** a `RoadJunction` script on a node (`ManaRoadJunctionComponent`; Add Node > Road > Junction) joins
  every road passing or ending within `reach` of it and within 4 m of its height: T, crossroads, fork or more. `corner`
  is how early the corners' curves start, `stops` which roads get a stop line (Joining, All, None), `crossings` the
  zebras over roads with pavements, `solid` its collider. `ManaRoadJunction.Build` (plain data) turns each road into arms,
  cuts them back until every corner fits (never past half way to the next junction), and lays one surface edged as the
  widest road is; each road leaves out its `Cuts`. A game whose cars drive on heights of its own gives `Height`, as
  Rally's forks do. Reference: `Content/Levels/Tests/Road Junctions.manalevel`, check `road-junctions.json`.
- **Many copies (`ManaCopyField`, `Mana/Code/Vegetation/`):** one template per kind of thing, any number of places, grouped
  in 40 m clusters. Each cluster is culled and faded whole and drawn as instances (`ManaMeshCopies`,
  `ManaCore/Graphics/`), in the shadow and depth passes too, with a coarse far build where the template has one. Sway is
  in the vertex shader (the height share is in the colour's alpha), so moving trees stay instanced; their shadows stand
  still, and reflection captures leave copies out. A template added with `clearsViewAbove` is dithered from that many
  metres up wherever a copy stands between the camera and its rig's `Subject` (`ManaViewClearing`), in each view. Use it for anything repeated in the hundreds.
  A template's plain untextured parts are joined into one mesh, their colours in its vertices. `ManaSphereDetail.Fit` cuts a
  prefab's Icospheres to their size, and a second, coarser copy given as `far` with `farFrom` takes over at a distance.
- **Plants:** a `Plant` script (`ManaPlantComponent`) grows a low-poly tree or bush from its settings (`ManaPlantMesher`)
  with a coarse build past `farDistance`; a prefab of one can be scattered or planted by a game, each copy one of its
  `variants`.
- **Buildings:** a `Building` script (`ManaBuildingComponent`) puts up a hotel, tower or house from a style and a seed
  (`ManaBuildingMesher`): two draws however many windows, alike ones sharing their meshes. `Colors` sets
  the walls, trim, neon or roof, lit and dark windows. It has no collider of its own.
  Reference: `Content/Levels/Tests/Buildings.manalevel`, check `buildings.json`.
- **Shape meshes stay small:** `ManaShapeMeshBuilder` writes flat arrays and keeps alike corners once, so do not count on
  three positions a triangle; read through `Indexes`. Blank picture coordinates are left out (`ManaMeshCpuData.Used`), so
  check their length. Spheres made alike share one mesh: never write into a mesh's arrays.
- **`discard` and speed:** the PBR shader's `MANA_SOLID` build has no `discard`, so Apple's GPUs can skip hidden pixels.
  Opaque meshes that do not fade or cut out use it; anything new that needs `discard` must stay out of it (`IsSolid`).
- **Voxel terrain:** `ManaVoxelVolume` (`ManaCore/Graphics/`) is density in sparse 16-cell chunks (positive is solid),
  filled from a function (`Fill`, `FillChunks` in parallel) or shaped by brushes (`Add`/`Carve`, spheres, capsules),
  each dirty chunk meshed by surface nets (`Mesh(chunk)`, seamless across chunks, outward winding) -- caves and overhangs
  a heightfield cannot hold (Plans/Terrain.md layer 2). Not a node yet; the ManaGames repo's Rally caverns use it.
- **Generator (WFC):** `GridMapWfc` is wave function collapse over grid map cells: tiles with per-cell socket labels on each side, multi-cell tiles cut into parts that only join each other. Rules are `.manawfc` JSON in `Content/Generators/` (`Dungeon.manawfc` is Kenney's modular dungeon kit), edited in the Generator window (`GridMapWfcManaView`, opened by Generate... in the Grid Map window) and run into an area of the selected map by `GridMapWfcGenerator`. Big rooms of any size are built from pieces (`GridMapWfcBigRooms`) and laid first. Props rules (`Kind: props`, e.g. `Dungeon Props.manawfc`, named by the dungeon rules' `Then`) furnish the result on a props layer, reading each cell's tag and walls off the map (`ReadDungeon`); `Pairs` lets labels join others, and a `>` label never joins itself.
- **Loading screens:** `ManaLoadingScreenManaView` is the plain card. A game brings its own for its levels with `ManaLoadingScreens.Register`; it also covers going from one level to the next. On the web the screen is `#manaLoading` in `ManaEditor.Web/index.html`, up before any C# runs: a site can restyle it and give `globalThis.ManaLoading` `words` and `travel` (ManaGames' `Site/loading.js`).
- **Emoji:** ManaUI draws colour emoji from an `IManaColorGlyphSource` -- Noto's CBDT tables (`ManaColorBitmapTable`) on desktop; on the web the browser's own emoji font, drawn on a canvas (`ManaBrowserEmoji`, `drawEmoji` in `mana_interop.js`), so the 10 MB font is not downloaded. The web loading screen shows each one as it is drawn.
- **Themes and skins:** `UiTheme` tokens (Dark, Light, LCARS, Kenney); a theme may carry a `UiSkin` of named nine-slice pictures (`button`, `primary`, `panel`, `titleBar`, `track`, `fill`) that Button, UiWindow, the dock panels, Slider and ProgressBar draw instead of flat colour (`ManaUiDrawList.DrawNineSlice`). `UiRoot.RequestTheme` owns theme switching and initializes skin artwork before raising `ThemeChanged`; application views use that event to rebuild captured styles. LCARS artwork is built into ManaUI (`LcarsUiSkin`). The host registers `KenneyUiSkin.For` with `UiRoot.RegisterSkinFactory` to supply the external Space UI pack without an engine dependency in ManaUI. The viewport grid's checker contrast is `GridCheckerRatio`.
- **UI from JSON:** `UiMarkup` (`ManaUI/Code/Markup/`) builds a ManaUI tree from a `.manaui` document -- properties by name, `children`/`child`, `grid`/`dock`/`canvas` slots, `bind` and `on` against a view model -- MVVM: `"bind": {"text": "Score"}` follows a property through `INotifyPropertyChanged` (paths like `Player.Hull`, `Weapons[2].Name`; a source that cannot notify is read each frame instead), `{"path", "mode": "TwoWay", "format", "invert", "trigger": "commit"}` is the long form, `"command"` binds a Button's `ICommand`, `"on": {"click": "PlayCommand"}` runs one, and `"context"` scopes the paths below an element, an `ItemsControl`'s `"itemTemplate"` is an element built per item with the item as its view model (bind `itemsSource` to a list; the designer shows one sample row and edits the template as the list's child), `bind` also reaches an element's place in its parent (`grid.row`, `canvas.left`, `dock`, `zIndex`) and a Grid's `columns`/`rows`, and a path that cannot drive its target is reported (`UiMarkup.CanBind`) -- colours as hex or `@ThemeToken`; pictures are `UiImage`'s `picture` (with `rotation`) and `PictureFrame`, a nine-slice border, both by repo path through `UiPictures` (`ManaUiPictures`); a game adds its own elements with `UiMarkup.Register`. Layouts are assets in `<content>/UI/` (`{format, id, name, viewModel, root}`); Panels > UI Designer (`UiDesignerManaView`) edits them: an outline (drag to rearrange), a preview at a chosen screen size (click to select, drag to move, handles to resize; selecting a hidden element shows it), typed properties with a bind button on every row (bound, the row shows its path, mode and design-time value; the picker lists only what fits), with undo. A `UiCanvas` script on a level or prefab node shows a layout over the screen in play, bound to its `BindingSource` mode's `HudViewModel` (`HudViewModelType` for the designer); `ConnectHudCanvas` plugs custom widgets into named hosts. Contour's HUD is the example (`ContourHudViewModel`).
- **Prefabs:** reusable authored trees in `Content/Prefabs/*.manaprefab` (browse them in the Project panel; see `Content/README.md` for the editor workflow). Model: `ManaEditor/Code/Assets/ManaPrefab.cs`; loading/instances: `ManaLevelLoader` (`Prefab` kind) and `ManaPrefabRuntime`. Grid map presets are `*.managridpreset` beside them (`ManaGridMapPreset`). Edit Prefab is a prefab stage: the Outliner shows only the prefab (`ProjectAssetViewModel.EditingScenes`) under a Save / Save & Back bar. `PrefabOverrideMarks` marks each Inspector row an instance -- or the variant being edited -- changes from its source, with a revert arrow; a widget opts a row in with `PrefabOverrideMarks.Mark(context, row, node, component, "savedFieldName")`.

- **Viewport bar and navigation gizmo:** the bar over the viewport (`ViewportToolbarManaView.BuildBar`) is Blender's header -- Camera/Display/Focus menus, then snapping (magnet, and the steps and gizmo size dropped down from it) and the gizmo, room, wireframe and light-icon toggles (`LightGizmoOverlay`: a bulb in each light's colour, cored
dark when it casts shadows, which a click selects; the selected light's range as three circles). The top-right gizmo (`NavigationGizmo` in `ViewportCameraGizmoManaView.cs`) is Blender's: axis balls (click one to look down it, again to turn round; drag to orbit, `CameraComponent.Orbit`) over round zoom, pan and projection buttons (`Dolly`, `Pan`).
- **Measuring:** the ruler on the toolbar (or M) turns on `MeasureTool` (`ManaEditor/Code/Measure/`, held by `VoxelEditorViewModel.Measure`): Distance, Radius, Path and Ray (from a clicked spot to the next surface, out of the surface or straight up/down, through the host's `CastRay`), snapped by screen distance to the vertices, real edges (not a flat face's diagonal), edge midpoints and face of the triangle under the pointer (`ManaScenePicker.PickTriangle`), or to the ground grid. "Stay on the first surface" (or Shift) drops later points onto the first point's plane, to measure along a floor. Input in `VoxelEditorGameMode.Measure.cs`, drawing in `MeasureOverlay`, options in the Measure tool window (`MeasureToolManaView`).
- **Voxel tools:** the tools, their settings and the work plane float in the Voxel Tools window (`VoxelToolPaletteManaView.BuildWindow`) while a voxel node is selected or a voxel tool is on; the toolbar keeps one toggle for it. Selecting a voxel node makes it the one the tools draw into (`VoxelEditorViewModel.ActivateVoxelNode`). The tool windows come and go in `EditorWorkspace.SyncToolWindow`.
- **Play mode:** F5 flips the editor into `PlayModeController` -- editor UI collapsed by `ManaUiPlayOverlay`, the level's game modes started. A level with the `Character` game mode gets the character spawned at the `ManaPlayerStartNode`, possessed, with the follow camera; one without is played under a free debug camera (the world runs, nobody spawns). F8 (or the faint Inspect button top-right) ejects into the editor with the match frozen, to select and inspect its objects, and F8 or Resume goes back (`PlayModeController.IsEjected`; modes get `Suspend`/`Resume`; the editor's `IsPlaying` is false while ejected, the `eject` script command toggles it). Ctrl+F5 saves the level and launches `--play` in a second process, which runs `VoxelPlayGameMode`: ground, level, character, no editor.
- **Level game modes:** a level's rules, like Unreal's per-level GameMode -- `ManaLevelGameMode` (`Mana/Code/GameModes/`), not to be confused with `BaseGameMode`, which is the app around the world. A level lists them under `gameModes` (`{ type, properties }`; `ManaLevelGameModes` in `ManaEditor/Code/Levels/` lists the engine's own and loads/saves each mode's settings -- its public read-write properties, `[Range]` for Inspector limits; a game in its own project (the ManaGames repo) is registered by that repo's app, which also lends it what only ManaEditor has, such as mesh import (`ManaModel.Loader`); a mode inside ManaEditor can register itself with a `[ModuleInitializer]` calling `ManaLevelGameModes.Register`). The built-in `Character` mode (`ManaCharacterGameMode`, `maxJumps`; `cape`/`capeColor` hang a cloth cape on the player -- `ManaCape`, fitted to the model's bounds, off side-on) is what asks for the character; every bundled level with a Player Start has it (a content check enforces that). Every open level's modes run together on F5, Play In New Window and `--play`: `BeginPlay`/`Tick`/`EndPlay`, an optional HUD, script commands via `ManaPlaySession.Commands`, `ManaPlaySession.OpenLevel(name)` to go on to another level (a level beside it by name, or a path: the editor opens it and plays it, refusing while the level being left has unsaved edits, `--play` swaps it, the browser reloads with `?level=`; Rally's stargates), and flags -- `WantsPlayerCharacter` (off by default), `ShowsPlayHud`, `HandlesExitKeys` (Esc/R are the mode's), `KeepsEditorFloor`. A mode that builds its world in code can override `EditorPreview(context, visible)`: the editor calls it every frame while the level is open and not playing, so the level shows what play would build (in a scene of its own, never saved); Train Yard Wars (in ManaGames) previews its board for the level's players and seed. Select a level's scene to add, remove and set them in the Inspector (`GameModesWidget`). A mode builds what it needs in a scene of its own and removes it on `EndPlay`, so nothing of a match is ever saved into the level.
- **Sky:** `ManaIrradianceSettings.Sky` picks Day, Day and Night (`TimeOfDay`, `TimeSpeed` in sky seconds a second, or `RealTime`; the menu bar's sky clock, `SkyClockManaView`, sets them), Space (the LCARS theme's default) or Photo, from Appearance > Sky. `ManaSky.Evaluate` works out the sun and the daylight once a frame; `skybox.wgsl` draws from it (a scattering atmosphere after Sebastian Lague's MIT-licensed Solar System, notice in the file; the moon is NASA's CGI Moon Kit map, `Mana/Assets/Textures/Sky/moon_lroc_1k.jpg`, wrapped onto its disc as a sphere), and the fill lights and editor grid dim with the daylight, so placed lamps carry a night scene. Day and Night's stars are real: `include/constellations.wgsl` (written by `Tools/Sky/make_constellations.py` -- ~130 bright stars and the figures joining them) is turned by `ManaSky.CelestialFrame` with the date, hour and observer, with the figures shown by `ConstellationLines` (Scene Inspector > Night sky; the `sky` command's `visible`). The world frame is -Z south, +Z north, -X east (so facing the default view you look south, east on your left). On WebGPU the same shader is drawn into the reflection and irradiance cubes whenever the sky moves (`DrawSkyIntoEnvironmentIfNeeded` in `ManaWebGpuContext.Environment.cs`), so reflections show the sky on screen; the 4K photo is decoded into them only for Photo (and fetched from the asset catalog on the web). A scene with no directional light of its own is lit by the sky's sun, then the moon (`ManaSky.Light`), which casts the cascaded shadows (`ManaWebGpuContext.Shadows.cs`; the editor grid receives but never casts). Placed point lights (`ManaRenderScene.LocalLights`, up to 4096; lamps, torches, glows) are clustered: `ManaLightClusters` cuts the view into 16x9 tiles by 24 depth slices and lists, per cell, the lights whose range reaches it (a compute pass at the start of each frame, `light_clusters.wgsl`, one workgroup a cell, at most 256 lights a cell;
  `ManaLightClusters.Build` is the same binning on the CPU for the tests -- keep them alike); the PBR, grid and water shaders find their pixel's cell and shade only those (`include/point_lights.wgsl`, storage bindings 3-5 of the frame group). Stress scene: `Content/Levels/Tests/Many Lights.manalevel` (1,024 lamps), `Tools/Automation/Checks/many-lights.json`; the four `LightPositions` slots are the far fill lights only.
- **Seeing inside a frame:** Scene Inspector > PBR debug (`ManaIrradianceSettings.DebugModeNames`, numbered as
  `pbr_irradiance.wgsl` numbers them) swaps the shaded picture for one term -- normals, albedo, IBL, direct light, lights
  per cell, the cell grid, shadow cascades, depth. Panels > Debugging > Render Targets (`RenderTargetsManaView`) shows the
  frame's targets live: `ManaWebGpuTargetPreview` draws them small into one texture (`target_preview.wgsl`, layout in
  `ManaRenderTargetPreview`) only on frames whose UI draws from it -- a ManaUI batch can draw from a backend texture by id
  (`ManaUiDrawList.SetTexture`, registered with the UI renderer's `SetTexture`).
- **Light probes:** a `ProbeVolume` script (`ManaProbeVolumeComponent`: box `size`, `probeSpacing`, `voxelSize`, `bounces`)
  gives the scenery in its box baked ambient light -- sky that walls hide, sunlight and lamplight bounced. The renderer
  voxelizes the meshes in the box on a background thread (`ManaProbeVoxelizer`, `ManaCore/Graphics/`; a voxel is solid
  once half a face of surface crosses it, so wires and leaves let light by) whenever the scenery changes, then bakes on
  the GPU whenever the sun, the placed lights or the sky do (`ManaWebGpuProbeVolume`: per bounce `probe_volume_light`,
  `probe_volume_gather` -- 96 rays a probe marched through the voxels -- and `probe_volume_pack`, which fills probes
  buried in walls from their neighbours). The PBR shader reads L1 harmonics from three 3D textures in group 0
  (`include/probe_volume.wgsl`) in place of the irradiance cube, dims reflections by the same share, and no longer
  darkens ambient in sun shadow there. Without a volume nothing changes. Reference: the Bistro levels.
- **Ambient occlusion:** `ManaWebGpuAmbientOcclusionPass`, before the scene pass: the opaque and cut-out PBR scenery
  depth-only from the camera (a prepass, through `ManaWebGpuDepthOnlyDrawer` -- the same instanced depth drawing the
  shadow cascades use), occlusion at half resolution from that depth with normals rebuilt from it (`ssao.wgsl`: the
  visibility bitmask of Therrien et al. 2023 -- GTAO's 3 slices and 6 steps a side, but each depth sample a surface of
  thickness 0.4 x radius hiding only its own share of 32 sectors, so light gets behind chair legs; samples on the
  surface's own plane are skipped), a depth-aware blur (`ssao_blur.wgsl`) and accumulation over frames
  (`ssao_temporal.wgsl`: each point reprojected to last frame, 6% of the new frame blended in, history dropped where the
  distance from that frame's camera disagrees and clamped to this frame's neighbourhood; 13x steadier than without on
  Bistro). Measuring AO flicker: compare non-`clean` screenshots -- a clean one refits the camera to the whole window
  and back, which moves every reprojected pixel. The PBR shader darkens only its ambient by it (frame group
  binding 10, `mana_ambient_occlusion`), never sun or lamps, nor glass. `ManaIrradianceSettings.AmbientOcclusion`
  (strength, 1.5; 0 turns it off and skips the prepass) and `AmbientOcclusionRadius` (0.5 m), in Scene Inspector >
  Lighting; the `ambient_occlusion` script command (`value`, `radius`); PBR debug view `Ambient Occlusion`. Off on
  phones. The earlier 16-sample hemisphere version cost about 0.9 ms a frame on Bistro; the bitmask is not timed yet.
  Debug views drop blended surfaces (glass): their -1 "leave alone" alpha would blend to black.
- **Anti-aliasing:** `ManaIrradianceSettings.AntiAliasing` (Scene Inspector > Lighting; `anti_aliasing` command), not saved.
  SMAA is the default (phones, whose profile `ManaWebGpuDevice.UseMobileRendering` now covers native iOS/Android too, get FXAA: SMAA cost the iPhone 25 -> 42 fps). `MANA_PHONE=1` draws with that profile on a computer. On an iPhone the scene is drawn at 1.5x and the UI at the screen's own 3x (`ManaSceneScale`; `MANA_SCENE_SCALE=0.5` tries it on a computer; `2` with `anti_aliasing` `Msaa` films without the shimmer of lines thinner than a pixel). FXAA runs in the tone map (`hdr_tonemap.wgsl`, `fs_main`; `fs_plain` without). SMAA 1x
  (`ManaWebGpuSmaa`, `smaa.wgsl`, a port of the reference SMAA.hlsl at its HIGH preset without the diagonal search;
  its area and search tables are embedded from `ManaGraphics/Assets/Smaa/`, MIT): the tone map into a texture, luma
  edges, blend weights, and the neighbourhood blend drawn into the window in place of the tone map, with the outline
  (`include/outline_composite.wgsl`) over it; it also smooths shadow edges. MSAA 4x (WebGPU allows only 1 or 4): the
  scene pass draws into `ManaWebGpuMsaaTargets`, its colour resolving into the HDR target; depth cannot be resolved, so
  `depth_resolve.wgsl` copies sample 0 into the surface depth for the passes after. Everything drawn in the scene pass
  builds for `ManaWebGpuFrame.SampleCount` (material pipelines key on it; overlays, sky and particles rebuild on a
  change); the always-on-top pass after it stays single-sampled.
- **Post effects:** screen effect scripts derive from `ManaPostEffectComponent` (`enabled`, `scope`: `Screen`, `Scene` --
  its level, `Children` -- its node and below, `Siblings` -- everything under its parent) and own a slot in `ManaPostEffects`
  (`Retro` is 0; up to 8). Collecting meshes marks each `ManaRenderMeshInstance.PostEffects` with the slots covering it;
  `ManaRenderScene.ScopedPostEffects` names the slots no enabled script gives the whole screen, and
  `ManaWebGpuPostEffectMaskPass` draws an R8 mask per such slot (depth-tested, `post_effect_mask.wgsl`; `MaskView(slot)`)
  for the effect's shader to read. The viewport bar's Post FX switch (`ManaEditorGizmos.PostEffects`, Display menu,
  `post_fx` command) hides them while editing; play always shows them. A new effect: a component with the next slot, a
  settings record on the render scene, and a renderer reading its mask.
- **Retro filter:** a `RetroFilter` script (`ManaRetroFilterComponent`, a post effect; the first enabled one sets the look,
  `ManaWorld.FindPostEffects` -> `ManaRenderScene.RetroFilter`) puts the screen (or, scoped, the masked pixels) through
  `ManaWebGpuRetroFilter` / `retro_filter.wgsl` in place of the tone map and anti-aliasing: big pixels (`lines` tall,
  whole screen pixels each), `colorLevels` per channel with a 4x4 Bayer `dither` (in gamma space), then `scanlines`,
  `chromaticAberration` (big pixels), `noise`, `glitch` (VHS line jitter, a rolling tracking band, a torn bottom strip),
  `vignette`, `curvature`, `saturation`. Scoped, a big pixel is filtered when its centre is masked (covered edges go
  blocky), the rest is the plain picture, and curvature is left out. UI and the selection outline stay sharp above it.
- **Fog and colour grade:** a level's look, as scripts on any node (the first enabled one of each counts). `Fog`
  (`ManaFogComponent` -> `ManaRenderScene.Fog` -> the frame uniform's `fog_*`; `include/haze.wgsl`'s `mana_fog`, called by
  the PBR shader): exponential height fog integrated along the view ray -- `halfDistance` (metres hiding half at the base),
  `startDistance`, `baseHeight`, `halfHeight` (0 the same at every height), `maximum`, `sunGlow` -- that fades into the sky
  toward the horizon behind each point (the blurred reflection cube, `skyColor`) so far ground meets the sky with no line,
  or a set `color`. `ColorGrade` (`ManaColorGradeComponent` -> `ManaRenderScene.ColorGrade` -> `hdr_tonemap.wgsl`'s
  `graded`, binding 4): `temperature`, `tint`, `contrast`, `saturation`, `vibrance`, `shadows` (lift) and `highlights`
  (gain) colours, `bloom` (0.22 the engine's own), `vignette`, `exposure` in stops; applied after the tone map, so SMAA,
  FXAA and the retro filter all see it. Rally's Pine Forest has both on its `Atmosphere` node.
- **Depth of field:** a `DepthOfField` script (`ManaDepthOfFieldComponent` -> `ManaRenderScene.DepthOfField` ->
  `ManaWebGpuDepthOfField`, `depth_of_field.wgsl`) or the `depth_of_field` command (`value` the blur, `radius` the focus)
  blurs the HDR scene before the bloom by its distance from `focusDistance` (0 follows the camera rig's `Subject`);
  `blur` is the far distance's blur radius as a share of the picture's height. A 120-tap gather with no half-size step,
  meant for filming: measure it before a game leaves it on. Off on phones and in extra views.
- **Wind sway:** a mesh with `ManaRenderMeshInstance.Sway` above 0 bends in the world's wind in the PBR vertex shader
  (`mana_sway`: downwind with the breeze and gusts, rocking on a phase from where it stands); its vertex colour alpha is
  then the bend weight (0 foot, 1 top), so only opaque meshes can sway. Shadows and the AO prepass do not bend. Rally's
  forest chunks set it for trees and grass (`RallyForest`'s `sway`), weighting each vertex by its height up its prefab.
- **Point-light shadows:** a point `Light` with `castsShadows` gets a shadow slot when it is among the 8 nearest the
  camera (`ManaRenderScene.AssignPointShadows`, the slot in its colour's w): six 90-degree depth faces of 512 in one
  array (`ManaWebGpuPointShadowMap`), drawn by `ManaWebGpuPointShadowPass` through the depth-only drawer only when the
  light or a caster within its range changes, and read by the PBR light loop (`include/point_shadows.wgsl`, 3x3 PCF).
  A caster whose bounds hold the light is its own fixture and casts nothing for it. Needs a 17th sampled texture a
  stage: desktop asks the adapter for its limits (`SupportsPointShadows`, MANA_POINT_SHADOWS); browsers without the room
  build without it and lights cast none. Reference: `Content/Levels/Tests/Point Shadows.manalevel`.
- **Planet scale:** `Planet Showcase` is Earth at true size (radius 6,371,000 units, a metre each, auto-LOD streaming).
  While a level has a planet, `PlanetCameraFit` scales fly speed by height with a 1× minimum and fits the clip planes
  to the height and horizon. `CameraComponent` keeps sub-metre fly steps in double precision. The free camera's up (editor and `--play`)
  turns from world +Y to the way out from the planet's centre below ~3,000 km (`CameraComponent.UpDirection`, carried
  frame to frame so it never spins at a pole), so the horizon stays level and Q/E climb. Auto-LOD judges a patch by its
  nearest edge, so a camera dropped low refines at once. `PlanetReadoutManaView` shows altitude above sea level, the
  latitude/longitude below the heading, and how fine the ground below is drawn (GROUND: the
  patch's mesh spacing, the imagery's metres a pixel -- `tile` for a detail tile, `global` for the whole picture -- and the
  height data's zoom), bottom left, in the editor and in play. Float precision is ~0.5 m at that radius: fine from
  aircraft height, not for walking. Above 30 km the sky fades to space (black, stars, sun and moon bare) by the Karman line, with the planet's air drawn round its limb from the camera's real place (`ManaIrradianceSettings.Space`/`SkyPlanet`, set by `PlanetCameraFit`); scene shaders blend ground toward blue haze by the air between it and the camera (`include/haze.wgsl`).
  Meshes far from the origin (aircraft over the planet) are placed relative to the camera (`include/camera_relative.wgsl`:
  the model's place less the camera's is exact in floats); the PBR shader's normals, view vector and sun-shadow lookups use that
  relative position, the shadow cascades are built round the camera (`ManaWebGpuShadowMap.Origin`), and the depth-only drawer
  takes a matrix and origin per view. In world space every corner rounded to half a metre: shaking, misshapen models, black specks.
  Scene shaders place vertices with `frame.projection * (frame.view * world)`, never the combined `view_projection`: on
  those coordinates it rounded clip z and w apart, and ground a kilometre behind drew through nearer slopes (patch skirts
  as dark "drips"). Patches pin their edges onto coarser neighbours' (`PlanetPatchMesh.SetStitches`, re-pinned around
  each change by `PlanetNode.StitchAroundLocked`), so a level-of-detail step leaves no wall; cube-face borders keep only
  skirts. Check: `Tools/Automation/Checks/planet-terrain.json` (El Paso's Franklin Mountains, far and near).
- **Flight traffic:** a `FlightTraffic` script on a Planet node (`ManaGeoTools/Code/Flights/`) draws every aircraft OpenSky
  tracks as a plane in one colour (`oneColor`/`color`; off shades by altitude; `altitudeScale`, 1 = true height; `markerSize` a share of
  camera distance), flown on by dead reckoning between fetches, rewritten 10 times a second while the camera is still (the mesh is
  `ManaMeshCpuData.Unshared`: never fingerprinted for instancing). The nearest `modelCount` (24) within `modelRange` km, and
  the selected one, are models instead (`FlightTrafficModels`, `modelScale` times a marker's length, never under true size):
  `Content/Prefabs/Aircraft/Airliner.manaprefab`, or `Light Aircraft` (the An-2) for OpenSky's light, rotorcraft, glider and
  ultralight categories -- or, as most aircraft report none, slower than 60 m/s below 3 km (`Assets/Models/Aircraft/`,
  CC0, credits in its README). `showAirports` rings the busiest airports with the aircraft below
  `airportAltitude` within `airportRadius` km (`AirportTraffic`, airports from `Assets/GeoData/airports.csv`,
  `Tools/Planet/make_airports.py`), drawn by the editor's `AirportTrafficOverlay`. `FlightSelectionOverlay` picks one aircraft
  (click its marker, or its callsign in the viewport's search box; `select_flight` command) and, with `followSelected` (on),
  `FlightFollowRig` glides the camera to it round the planet and rides behind it -- right-drag orbits, the wheel zooms, a fly
  key (WASD/QE) or closing the card lets go: a card with its data, airline,
  airframe and route (`FlightDetailsLookup`; `FlightRouteJudge` picks what the card shows: FlightAware's leg in the air
  from the relay's `/route` when it has an AeroAPI key -- by registration, capped at 30 lookups a day, the $5 free tier --,
  else adsbdb.com's usual route for the callsign when the aircraft is flying it, else its own trip: where its track took
  off and the airport ahead when descending, greyed with a "?"), its flown path (OpenSky tracks) and a dashed great circle on to the destination.
  Traffic comes from the relay on hera (`https://hera.manamarktea.com/flights`, `relayUrl`; the ManaServers repo's
  `flight_relay` role: one fetch every 90 s with the OpenSky account, shared by every viewer, the browser's only way in)
  and, when it fails, from OpenSky directly -- with an API client in `OPENSKY_CLIENT_ID`/`_SECRET` or
  `%LOCALAPPDATA%/ManaRenderer/opensky-credentials.json` (90 s; the relay uses the same account, so it is a fallback only)
  or anonymously (15 min). The panel's pill says which (`FlightTrafficComponent.Source`/`FeedNote`, the story in its
  tooltip). The flight UI is `FlightPanelManaView` (frosted panel: count, feed pill, search, the picked flight's card)
  hosted by `FlightSelectionOverlay`, in the editor viewport and in `--play`. The last reply is kept in
  `Library/FlightTraffic/`. Non-commercial use only.
- **Planet imagery:** a `PlanetImagery` script on a Planet node fetches a NASA GIBS global layer once (`layer`, default
  `BlueMarble_ShadedRelief_Bathymetry`; `width` 8192) and keeps one JPEG in `Library/PlanetImagery/` (~5 MB plus the
  3 MB download). `PlanetNode.SetImagery` puts it on every patch (white vertex colours, lat/long UVs unwrapped across the date
  line) and drops the water meshes, whose blocky coasts would cut into the picture's own seas. The streaming patch outline
  shows only while the planet is selected (aircraft in front of an outlined patch get outlined too). Close up (`detail`,
  on by default) patches wear sharper tiles instead (`PlanetDetailImagery`): fixed cube cells of ~420 km fetched from GIBS
  for their lat/long box at the layer's own 500 m, cached in `Library/PlanetImagery/Tiles/`; at most 16 worn at once,
  nearest first, each one GPU texture shared by every patch in it (`PlanetPatchMesh.Detail` maps its window; a merge
  hands its children's tile to the merged patch when it covers it). Borders are never painted into the pictures (a
  painted line is a pixel wide: a smear kilometres across close up, and a white flash whenever a patch fell back to the
  whole picture): `PlanetBorderLayer` draws Natural Earth's coastlines and country borders (`borders`) and state lines
  (`states`, below `statesBelow` km, only the countries in `statesOf` when set: `USA, CAN`) as lines `borderWidth`/`stateWidth` pixels wide -- 10 m data on desktop, 50 m in the
  browser, cut into 10-degree cells over the visible half of the world, each thinned to its distance (100 m to 100 km
  between points).
- **Painted planet:** a `PlanetPaint` script beside the `PlanetImagery` one colours the ground by height and depth, in relief,
  instead of wearing a satellite picture: its colours, `relief` and `reliefLightFrom` show at once. The pictures are then of
  facts (`PlanetFacts`: height, slope, share of land; from Terrarium's heights and Natural Earth's seas and lakes), made on
  first sight and kept as `*.facts.png` in the same `Library/PlanetImagery/` (~1.2 MB each, about five a second), and
  `painted_earth.wgsl` -- `pbr_irradiance.wgsl` built with `MANA_PAINTED` -- colours them as it draws. Bump
  `PlanetFacts.Version` when what they hold changes; nothing needs making again for a colour.
- **Planet lines** (`PlanetLineLayer`, the base of roads and borders): cells of lat/long lines loaded on a worker around
  the camera, laid on the drawn patches (`PlanetDrapedLineSet`), laid again on a worker when the patches under a cell change, rebuilt in one step when
  a cell's level of detail changes, and let go when the camera leaves. Lines are `draped_line.wgsl` ribbons with
  `towardCamera` (pulled along the view ray to win the depth test; roads a little more than borders) and `faceCamera`
  (turned to face the camera, or they thin to dots seen edge-on).
- **Planet roads:** a `PlanetRoads` script on a Planet node (`PlanetRoadsComponent`) draws OpenStreetMap's motorways,
  trunk and primary roads from OpenFreeMap's OpenMapTiles `transportation` layer. Zoom 9 supplies distant ribbons below
  `showBelow` (150 km, or `primaryBelow` for primary roads). Zoom 14 supplies the asphalt within 3 km of the camera below
  1.6 km above the ground. `OsmRoadTiles` clips the buffered tiles to their own edges, and `OsmRoadCleanup` deduplicates
  and joins unbranched pieces of the same road type. Tunnel tags suppress surface roads. Ramps are narrower and bridge
  tags raise the road between approaches using an estimated clearance. Detailed roads sample the terrain triangles and
  use tile-local vertices. Below 1.5 km, `PlanetRoadProps` places Kenney barriers and streetlights along ordinary roads
  (`props`), leaving their ends, sharp turns, ramps, and bridge decks clear of guardrails. Replay
  `Tools/Automation/Checks/planet-road-cleanup.json` for the Phoenix interchange. Where detailed roads meet on the
  ground, `PlanetRoadJunctions` (once per tile, all classes together; bridges meet nothing, merges under ~20 degrees
  are left alone) clears the paint across a crossing, opens the joined road's edge line at a T, and puts a stop line
  on the lesser road (never a motorway); the mesh cuts each road into pieces at those stretches and packs them into
  colour.w (`PlanetRoadJunctions.Pack`) for planet_road.wgsl. Neighbouring arms get rounded corners (`Corners`: a curb
  circle touching both edges, ~6 m, tighter at sharp angles; each road's clear stretch runs out to where its curbs
  start), drawn in the road mesh as flat fills hung from the junction's place on the laid line, 5 cm up, uv0.x 0 so
  the shader does not widen them and uv0.y metres from the curb for its edge line (flag `Fillet`). Check: `planet-road-junctions.json` (a west Phoenix crossroads). Tiles cache by zoom in
  `Library/PlanetRoads/Tiles/` on desktop. The zoom-9 tiles' `water` layer
  (lakes, rivers and ponds) is triangulated around islands, then refined by `PlanetWaterTessellation` to sample real
  banks more closely. `PlanetWaterMesh` gives the shader shore distance and tile-local UVs. The shader keeps one owner
  for each tile's water and shares the ripple phase across tile edges. Replay `Tools/Automation/Checks/planet-inland-water.json`
  for the low view over Tempe Town Lake. Credit: OpenFreeMap,
  (c) OpenMapTiles, (c) OpenStreetMap contributors (ODbL).
- **Wind:** `ManaIrradianceSettings.WindSpeed`/`WindDirection`/`Gustiness` (Scene Inspector > world settings > Wind); `ManaWind.Tick` gusts it once a frame and accumulates the drift, which reaches every shader as `frame.wind`/`frame.wind_motion`. Water swell, ripples and the darker gust patches follow it.
- **Sky clock:** `ManaIrradianceSettings.SkyDateTime` is the simulated local date/time; `ManaLunarPhase` computes mean lunar phase in UTC from it. The reusable `ManaDateTimePickerWidget` (ManaUI) takes optional phase providers and extra popup content; `SkyClockManaView` supplies the Solar/Sidereal selector (`86,164.0905` seconds per cycle); `TimeSpeed` advances the calendar as well as the sky phase and may be negative.
- **User-made assets:** everything a person sets up once and reuses is a JSON file in `Content/` with `format`, `version`, `id` and `name`, referenced by `{ assetId, assetPath }` (`ManaAssetRef`; the id wins when a file moves). A game keeps its own in `Games/<Name>/Content/` (a content mount, `ManaContentMounts`), referenced as
`@<Name>/...` (`@Foundry/Prefabs/Conveyor.manaprefab`, for a game in the ManaGames repo); lookup by id searches every mount, the Project panel shows
each game's folder as a root of its own, the content checks load them, and the web and phone builds bundle them.
A game's levels live there too (`Games/<Name>/Content/Levels/`, pictures in `Levels/Pictures/`): `ManaLevelLibrary.Folders`
lists them after `Content/Levels`, the Scenes panel and level menus show them under Games/<Name>, and the web selector
and phone start screen offer them. `Content/` keeps only what is not one game's.
`ManaContentAssets` (`Mana/Code/Content/`) finds, reads (cached until the file changes) and saves them; a `[AssetKind(".ext")]` `ManaAssetRef` property gets an asset picker in the Inspector. Every kind is one entry in `ManaContentKinds` (`ManaEditor/Code/Assets/`): the Project panel lists, filters, badges and offers New for them from it. Kinds today: prefabs (own instance/override code), sprite sheets, 9-slices, grid map presets, generator rules. Sheets and slices open in the Sprite Asset window (`SpriteAssetManaView`, state in `SpriteAssetEditing`; each change saves at once so the scene updates live), and drag into the scene like prefabs.
- **Sprites in the Import panel:** PNGs are a format there (`MeshAssetFormats.Png`) -- a pack's pictures when it has no models (not its previews, `Spritesheets/` or Kenney's `Double/` copies), loose ones in a `Sprites` folder. Dragging one in makes a Sprite; right-click a selection for Make Sprite Sheet (frames in order) or Make 9-Slice (pieces placed by their names, `SpriteAssetFactory`).
- **Characters:** the host's `CharacterSpawnService` is the pawn's `Cast` (`IManaCharacterCast`): `pawn.ChangeCharacter(id)` turns the player into another where it stands, at the same height and pace, and `CreateVisualOf` makes another player's. A `ManaCharacterId` is `pack|name`, or `mix|head,torso,arms,legs` for one put together from others' pieces (`ManaCharacterMix`: `With`, `Random` in a style, `Tags`; built by `CharacterKit`). What can be mixed, with its styles and skin, is listed in `Content/CharacterParts.json` and in each game's own: a blocky character, or a prefab person with `Head`, `Left/Right Arm` and `Left/Right Leg` groups. A game's own characters are rigged GLBs in its `Content/Characters/`, a set named after the game (`Rally|dash`); they need `idle`, `walk`, `sprint`, a `torso` joint at the seat to be sat in a car, and `leg`/`foot` nodes only if they walk on them. `Content/Levels/Tests/Character Field.manalevel` lines every character up to walk, run, jump and play its clips, and measures them.
- **Status bar:** `ManaStatusBar` under every game in play: frames a second, frame time, the slowest recent frame and the time; F7 hides it.
- **Sounds playing:** F2 in play (or the `sounds` command) lists every sound with its loudness, progress and place, and marks each in the world (`ManaSoundOverlay`); `audio_status` logs the same. A positional sound is silent from its `MaxDistance` on.
- **Camera blocking:** a follow camera is pulled in by any collider unless its `ManaCollisionComponent.BlocksCamera` is off, for what is dithered away instead (trees).
- **2D:** three sprite scripts on a shared base (`ManaSpriteBase`, Look: flip, tint, pixel art, unlit): `Sprite` (one picture, optional `repeatSize`), `SpriteSheet` (a `.manasheet` asset -- frames as separate pictures or a grid, pixels per unit, pivot, named animations -- played by `animation` name) and `Sprite9Slice` (a `.manaslice` asset of nine pieces, laid out across `size` in whole tiles), plus `PolygonCollider`. A `Bow` script (`BowComponent`, on the Player Start beside `Platformer2D`) arms the 2D player: hold F to draw, release to loose, W/Up for a high shot; arrows fall under gravity, defeat the first enemy they cross (`EnemyComponent.TryShoot`) and stick in solids. Bow and arrow pictures are drawn by `Tools/Sprites/make_bows.py` into `Content/Sprites/Items/Bows/` (Wooden, Golden, Crystal sheets in `Content/Sprites/Items/`). A sprite is a quad facing +Z drawn by a mesh renderer on its own node, lit (and normal-mapped) by the PBR pass. A `Platformer2D` script (on the Player Start) makes play side-on: the pawn is held to its plane (`ManaPawnNode.PlaneZ`), drawn by a sprite sheet instead of its model, with the boom fixed looking down -Z. Sprite pictures can live in a pack (`zip:kenney_new-platformer-pack-1.1.zip/Sprites/...`, copied out once by `ManaSpritePictures`). `unlit` shows flat art as drawn (the PBR shader inverts the tone map). A `[PicturePath]` string or string[] property gets the Inspector's picture picker (`PicturePicker`: Content, pack pictures, material textures). Sample: `Content/Levels/2D Sample.manalevel`, a five-biome run (grass, desert, snow, mushroom, stone castle) built from Kenney's New Platformer Pack. The pack's pieces are assets in `Content/Sprites/` -- `Characters/` (five aliens, every pose), `Enemies/` (18), `Items/` (coins, flags, torch, spring), `Terrain/` (block, platform and cloud slices for six grounds, water, lava) -- and the things placed again and again are 2D prefabs (`Coin 2D`, `Gem 2D`, `Spring 2D`, `Spikes 2D`, `Checkpoint Flag 2D`).
- **Sprite stacking:** a `SpriteStack` script (`ManaSpriteStackComponent`) draws a `.manasheet` whose frames are an object's
  horizontal slices, bottom first, as flat layers one picture pixel apart (`layerHeight` in pixels; `fill` copies per
  slice close the gaps down to a view about 1/fill steep) -- one mesh (`ManaSpriteStackMesh`), pixel art and unlit by
  default, the picture's top toward -Z. Real 3D, so any camera turns it; it reads best from above, and edge-on it
  thins to lines. Samples (car, pine, crate, cottage, 16 px a metre) in `Content/Sprites/Stacks/`, made by
  `Tools/Sprites/make_sprite_stacks.py`; reference `Content/Levels/Tests/Sprite Stack.manalevel`, `sprite-stack.json`.
- **Particle liquid:** `Particle Fluid 2D` uses the 3D particle solver in the node's XY plane, calibrated for 2D.
  It supports a starting waterline, a continuous source and draining boundaries. The `Fluid 2D` test level uses it.
- **3D liquid:** add `Fluid 3D` to a group at the minimum X/Y/Z corner of a closed simulation volume. `Size`,
  `Fill Offset`, `Fill Size` and `Particle Spacing` shape its starting pour. `ManaParticleFluid` uses a bounded
  CPU particle solve, `ManaFluidColliders` sweeps against the level's boxes, spheres, hulls and triangle meshes,
  and `ManaParticleFluidSurface` gives the density field a lit mesh. The simulation resets on Play and defaults
  to a live editor preview. Replay `Tools/Automation/Checks/fluid-3d.json` for the rounded baffle and moving plunger.
- **Pixel effects:** [pixelfx](https://github.com/patch-gg/pixelfx) (MIT) is a library of ~240 code-drawn pixel art
  effects, each painting two buffers: colour and light (additive glow). `ManaPixelFx` ports them to C# (fire, explosions,
  impacts and projectiles so far, `Effects/<Category>/`, registered in `PixelEffects`), and the `PixelFx` script always draws one live: painted
  on the CPU at the effect's fps, uploaded as two `ManaDynamicTexture`s (`ManaMeshCpuData.AlbedoDynamicTexture`,
  rewritten by the texture cache when its revision moves), composited by the GPU -- colour blended, light added unlit
  over it so the hottest blooms (never baked into alpha, which glares blended in linear light). Its Inspector
  (`PixelFxWidget`) picks the effect, opens its C# class and the pixelfx original (`../References/pixelfx/src/fx/<id>.js`), edits
  the options it is made from (palette ramps with pixelfx's presets, seed, sizes; saved in `options`, only what
  differs), and Bake renders one run into `Content/Sprites/Baked/<name>.png` + `.light.png` + `.manasheet` and swaps the
  script for a Sprite Sheet (which draws a sheet's `light` additively; undo swaps back). The viewport's Add menu has
  Pixel Effect. To port one: translate its file and its category's `_lib.js` line for line (JS integer rules are in
  `PixelMath`: `I32`, `Round`; draw random numbers in the same order), register it, and run
  `node Tools/PixelFx/parity.mjs <id>` (needs a checkout at `../References/pixelfx`): it writes pixelfx's own per-frame hashes of
  both buffers (and a coarse look at each) to `ManaTests/Data/PixelFx/`, which `PixelFxParityChecks` matches frame for frame -- exactly, or within a small tolerance where last-bit maths differs between platforms (V8 and .NET round sin, cos and exp differently on a PC and a Mac). Reference:
  `Content/Levels/Tests/Pixel FX.manalevel`, `pixel-fx.json`.
- **Sounds** are authored as WAV and named `.wav` everywhere. The web build packs each as QOA (`ManaQoa`, a fifth of the size) under the same path, by `Tools/Audio/SoundPacker`; `ManaAudioClip.FromBytes` tells them apart by content.
- **Web build:** `ManaEditor.Web` opens on a level selector (`levels.json`, written by `Tools/WebAssets/publish_assets.py` with pictures from each levels folder's `Pictures/`) and plays the chosen level; with games bundled (the ManaGames repo) it opens on a game selector instead -- a card per game (`Games/<Name>/Content/game.json`: `name`, `description`, `order`; the engine's own levels are Engine Samples), a game of one level starting at once and a bigger one listing its levels under `?game=`; Escape is a pause menu. A level is listed only when its `web` block says `publish` (scene Inspector > Publishing; `description` and `order` too), and its page installs as an app that opens on it (`apps/<level>.webmanifest`, icon `Icons/<level file name>.png` beside the level; `ManaEditor.Web/README.md`). Level game modes registered by the host run there (the games' own web host is in the ManaGames repo, not built yet); a mode that builds in code lists its models, pictures and sounds in `ManaLevelGameMode.Assets` so they are fetched before play. The Pages deploy (`.github/workflows/build-web.yml`) puts the shared build in `app/v/<commit>/` and names it in `app/version.json` (`editor/` and `play/` redirect there with the startup mode), which `index.html` reads uncached -- file names carry no hash and Pages caches for 10 minutes, so deploying over the same paths mixed builds. Assets come from the web asset catalog on demand (`ManaAssetCatalog`; `ManaAssetPaths.Resolve` and sprite packs look there first). Model previews in the catalog are baked offline into `Assets/Generated/Thumbnails/` (left out of the published `Assets/`, attached to the catalog instead) (`python Tools/WebAssets/bake_thumbnails.py` after adding or changing models; it re-renders only what changed -- commit the result); a model without a current one is drawn on demand in the browser. Pictures are read and written through `ManaImageCodec` (`ManaCore/Imaging/`), never a decoder directly: StbImageSharp / StbImageWriteSharp on desktop, the browser's own decoder on the web (neither is in the web builds). `ManaLevelAssetPreloader` prepares the level's dependencies; `ManaSpriteAssetDependencies` reads declared sprite fields and typed sheet/slice assets, including defaults and ID-based references. That decoder is asynchronous, so the catalog's `EnsureAsync` decodes a reference's pictures ahead (a model's textures, a pack picture) and the synchronous load picks them up; anything loaded without an `EnsureAsync` first misses (logged as `[Images] ... loaded before it was decoded`). In the browser `SavePng` writes raw pixels (`ManaImageCodec.Size` reads either). Testing it: see "Testing the web build" below.
- **Shaders:** WGSL shaders at `ManaGraphics/Assets/Shaders/WebGpu/*.wgsl`, copied to output on build.
- **Texture mips:** pictures (PNG/JPEG) are uploaded with every mip level, made on the CPU by `ManaMipChain`
  (`ManaCore/Imaging/`; colour averaged as light), and the scene's linear sampler filters 8x anisotropically; DDS
  files bring their own mips.
- **Physics:** BepuPhysics v2.

## Authoring prefabs (by hand or from code)

A prefab is plain JSON, so one can be authored without the editor -- write the file and run the suite: `ContentAssetChecks` loads and places every prefab in `Content/` and fails on any warning.

```json
{
  "format": "mana-prefab", "version": 1,
  "id": "<32 hex chars, unique per asset>",
  "name": "Coin",
  "root": {
    "id": "<32 hex>", "name": "Coin", "kind": "Group",
    "position": [0, 0, 0], "rotation": [0, 0, 0], "scale": [1, 1, 1],
    "scripts": [
      { "id": "<32 hex>", "type": "Trigger", "properties": { "size": [0.8, 0.8, 0.8], "offset": [0, 0.4, 0] } },
      { "id": "<32 hex>", "type": "Collectible", "properties": { "value": 1, "spinDegreesPerSecond": 120 } }
    ],
    "children": [
      { "id": "<32 hex>", "name": "Coin Model", "kind": "Mesh", "position": [0, 0.15, 0], "rotation": [0, 0, 0], "scale": [1, 1, 1],
        "asset": "zip:kenney_mini-dungeon.zip/Models/GLB format/coin.glb" }
    ]
  },
  "properties": [
    { "id": "<32 hex>", "name": "Value", "nodeId": "<root id>", "componentId": "<Collectible id>", "property": "value", "minimum": 1, "maximum": 100 }
  ]
}
```

- **Root and nodes** are `ManaLevelNode`s, exactly as in a `.manalevel` (camelCase JSON, enums as strings, rotation in radians). Kinds: `Group` (empty parent), `Shape` (`shape`: Cube/Sphere/Pyramid/Wedge/Disk/Torus/Icosahedron/Icosphere/Quad, `color`, `size`, and an optional `material` holding only what differs from the default -- `metallic`, `roughness`, `albedo`, `emission`, `emissionStrength`, `occlusion`, `normalStrength`, `opacity`, `opacityMode`, `alphaCutoff`, `uvScale`, `uvOffset`, `flatShaded`, `unlit`; no texture maps yet), `Mesh` (`asset`: a repo path like `Assets/Models/Kenny/candle.glb` or `zip:<pack>.zip/Models/GLB format/<model>.glb`), plus `Water`, `GridMap`, `Voxels`. One root; put everything else under it. No nested prefabs (`kind: Prefab` inside a prefab is rejected).
- **Every node and every script needs an `id`** -- 32 hex chars (`uuid4().hex`), unique within the prefab. Overrides and exposed properties key on these, never on names, so never reuse or regenerate them once instances exist.
- **Components** go in `scripts` by type name: `Trigger`, `Collectible`, `Hazard`, `Checkpoint`, `Goal`, `SpringPad`, `BoostPad`, `MovingPlatform`, `Enemy`, `AudioSource`, `TrainCar`, `Sprite` (`texture`/`normalMap` PNG or `zip:` pack paths, `pixelsPerUnit`, `pivot` [x, y], `repeatSize` [w, h] metres), `SpriteSheet` (`sheet` asset ref, `animation` name, `playing`, `frame`), `Sprite9Slice` (`slice` asset ref, `size` [w, h] metres, `pivot`) -- all three also take `flipX`, `tint`, `pixelArt`, `unlit` --, `SpriteStack` (`sheet` of slices, `layerHeight`, `fill`, `tint`, `pixelArt`, `unlit`), `PixelFx` (`effect` a pixelfx id like `fire/torch`, `options` the effect's own changed -- `{"seed": 9, "palette": [hex...]}` --,
`speed`, `repeat`/`repeatDelay` for one-shots, `delay`, `anchor` Bottom|Origin, `faceCamera`, `pixelsPerUnit`, `flipX`, `tint`, `glow`; pixel art, unlit; `ManaPixelFxSpawner.Spawn(parent, "explosions/...", position)` plays one once from code, by its origin, and removes it --
see "Pixel effects" above), `PolygonCollider` (`points` as [x0, y0, x1, y1, ...] in the XY plane, `depth`; concave is fine; edited in the viewport while selected -- `VoxelEditorGameMode.Polygon.cs`), `Parallax` (`factor` [x, y]: share of the camera's travel a backdrop follows while playing), `Platformer2D` (`sheet` asset ref, `idleAnimation`/`runAnimation`/`jumpAnimation` names, `jumpHeight` (held jump while playing side-on), `cameraDistance`, `orthographic`, `viewHeight`), `Glow` (`color`, `strength` -- above 1 blooms, `lightRange`, `lightIntensity`, `lightOffset`, `pulseSpeed`; makes everything beneath glow and adds a small light -- see `Content/Prefabs/Glowing Coin.manaprefab`, a Coin variant that adds one), `ParticleEmitter` (`rate`, `burst`, `spreadDegrees`, `lifetime`, `speed`, `gravity`, `startSize`/`endSize`, `startColor`/`endColor`, `brightness`, `shape` Points|Streaks|Flames, `blendMode` Alpha|Additive, `useMidColor`/`midColor`/`midPosition`, `sizeBulge`, `colorSteps`, `drag`, `turbulence` -- see `Content/Levels/Particle Garden.manalevel`), `Light` (`color` `[r, g, b, a]`, `intensity`, `range` in metres, `lightType` Point, `flickerAmount`/`flickerSpeed`, `castsShadows`), `ColorCycle` (`speed` turns a second, `phase`, `spread` -- fans the lights beneath round the wheel, `saturation`, `brightness`, `pulseSpeed`/`pulseDepth`; runs every point `Light` and `Glow` on its node and below round the rainbow, except under a node with its own), `Cloth` (`size` [w, h] metres across +X and down -Y from the node, `columns`/`rows`, `pinned` Left|Top|TopCorners, `wrap` degrees curled toward +Z, `texture`, `color`, `windResponse`, `stiffness`, `gravity`, `weight` kg/m², `inertia` (share of its holder's move and turn it feels), `damping` (toward its holder's motion); a flag, banner or hung sheet blown by the world's wind -- `ManaClothComponent`, a Verlet sheet solved in world space, lit from both sides, ~0.2 ms a frame each in Release; code can hang it from another node (`HangFrom`) and keep it out of capsules (`CollideWith`), as `ManaCape` does for the Character mode's `cape`; `Content/Levels/Tests/Cloth.manalevel`, `Tools/Automation/Checks/cloth.json`), `Motion` (`spinAxis`/`spinSpeed` deg/s, `swingAxis`/`swingAngle`/`swingSpeed`, `moveAxis`/`moveDistance`/`moveSpeed`, `phase` seconds; moves the node and everything beneath). Both animate only what is shown (a light's `Animate` colour, the node's `LocalTransform`), never a saved field, so a level stays unchanged while they play, in the editor too -- see `Content/Levels/Light Show.manalevel`. Their `properties` are the component's own serialized fields -- copy a working example from `Content/Levels/Sample Course.manalevel`.
- **Exposed properties** (`properties`) let each instance change one value: a component field is `nodeId` + `componentId` + the field name; a node field is `nodeId` + e.g. `position` (no `componentId`). `minimum`/`maximum` are optional.
- **Placing one in a level** is a node `{ "id": "<32 hex>", "name": "...", "kind": "Prefab", "position": [...], "prefab": { "assetId": "<prefab id>", "assetPath": "Prefabs/Coin.manaprefab", "overrides": [] } }` -- `assetPath` is relative to `Content/`; the id is what is trusted if the file moves. Levels are format version 2.
- **Per-instance changes** are `overrides`: `{ "path": [<nodeId>, "scripts", <scriptId>, "properties", "color"], "value": [1, 0.15, 0.1, 1] }` for a script field, `[<nodeId>, "position"]` for a node field. `Content/Levels/Prefab Lamps.manalevel` recolours one `Lamp` this way.
- **Variants** hold `base` instead of `root` -- `"base": { "assetId": "<Lamp id>", "assetPath": "Prefabs/Lamp.manaprefab", "overrides": [ ...only what changes... ] }` with `"properties": []` to show the base's -- and follow every later edit to their base. See `Content/Prefabs/Blue Lamp.manaprefab`; the Project panel's Create Variant makes one, and saving it writes only the diff. Variants of variants work (8 deep); a loop is refused. A variant can add a script: an override `{ "path": [<nodeId>, "scripts", <new script id>], "value": { "id", "type", "properties" }, "add": true }`.

## Code Style

- Always use curly braces `{}` on all control flow blocks — no single-line braceless if/for/foreach/while bodies.
- Avoid the ternary operator (`a ? b : c`): it is hard to read. Write an if/else (or a switch) instead.
- **Prefer prefabs to meshes built in code.** What a thing looks like -- a building, a prop, an enemy -- is a prefab in
  its content folder, editable in the editor; code places it and moves its parts by name. Foundry (ManaGames repo) is the example: each
  building is `Games/Foundry/Content/Prefabs/<Name>.manaprefab`, its view calls `UsePrefab` (a `Body` group turns with
  the building's facing) and `Find("Pivot")` for the parts it animates, taking each part's authored place as its home.
  Every game reads models and prefabs through the engine's `ManaModelLibrary` (`Mana/Code/Models/`): each is read once
  (`ManaModel`, by the one loader the app registers, `ManaModel.Loader`) and placed as copies that keep its tree and share
  its meshes. A part named "Owner ..." is authored white and drawn in its player's colour (`ManaModelLibrary.Paint`, or a
  tint as it is batched -- Train Yard Wars' ground). Only what is drawn from live state stays
  in code: indicators recoloured or sized as the game runs (alerts, health bars, gauges' fill), wires between two points, items.
  Geometry that follows the board (ground, track, hexes, ore) is built with the engine's `ManaShapeMesh`
  (`Mana/Code/Shapes/`): many coloured boxes, rocks and hex pieces as one mesh, so a whole stretch is one draw.
- Nullable reference types enabled; avoid `!` suppression where possible.
- `AllowUnsafeBlocks` is on in ManaGraphics and Mana (needed for WebGPU raw pointer interop).
