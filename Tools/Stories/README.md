# Stories: portrait videos from an idea

A story (JSON, the format below) becomes a 1080 x 1920 MP4 for Instagram or TikTok stories, filmed by ManaEngine:

- **The story builder** is the engine's `ManaStories` project (C#; it was `story.py` until 2026-12-25 and writes the
  same scripts). `ManaEditor --story <story.json>` checks a story, writes the ManaEditor command script, renders it in
  a portrait window (`--window-size 1080x1920`), draws its titles and cards, and has ffmpeg caption, crossfade, mix
  music and sound, and encode it. No Python. Captions and cards are pictures it draws itself, so any ffmpeg will do
  (`brew install ffmpeg`). A game's reel command (Brindle Bay's `--reel`) calls it in
  process after resolving its characters.
- `generate.py "<idea>"` (Python, still) asks Claude for a story, checks it, films a small preview and shows Claude
  three frames of each shot to fix framing, scale and blocking, and saves it in a game repo's
  `Games/Shorts/Content/Stories/` (the engine holds no content: stories live with the games). Needs an Anthropic
  API key. It and `catalog.py` (what a story can use: levels, models with sizes, clips, prefabs, music, sounds, fonts)
  still import `story.py`, which is kept for them only.

```bash
dotnet run --project ManaEditor -- --story "$PWD/Games/<Name>/Content/Stories/<Title>.json" --draft    # half size, ~4x quicker: check it
dotnet run --project ManaEditor -- --story "$PWD/Games/<Name>/Content/Stories/<Title>.json"            # -> Artifacts/Reels/<situation>_YYYY-MM-DD/Reel_NN.mp4
dotnet run --project ManaEditor -- --story <story> --check                                 # only the checker
dotnet run --project ManaEditor -- --story <story> --encode-only --takes <folder>          # re-mix and re-encode frames already rendered
dotnet run --project ManaEditor -- --story <story> --shot 3 --draft                        # just shot 3 (or 2,4), to look at it quickly
```

Give the story as an absolute path (the app moves to its project folder on start). `--script-only` stops after the
script, `--out` names the MP4, `--takes` the folder for frames and clips, `--host` the app that films (a game repo's,
for its prefabs), `--root` the checkout paths are named from.

**In the editor:** Panels > Assets > Story Timeline lists every story in every content folder's `Stories/` and draws
each shot as lanes -- lines (with what is said), actions, camera zooms and shakes, cards, sounds -- at the second
they happen. Preview shot (or Preview story) compiles the same script a render runs (the story builder's `--script-only`, plus
`audio.json`: each shot's lines and sounds, and the music) and plays it live in the viewport with sound, a playhead
crossing the shot as it films; Stop ends it, Clear stage takes the props away. It opens the story's level, so save
the open level first (it refuses otherwise). A shot that builds on the shots before it (same level, no `clear`)
brings their set along, here and with `--shot`. The viewport is wider than a portrait reel: the edges are not in
the video. The `story_preview` script command does the same (`path`, `count` a shot; `name` `stop` or `clear`).

## The story format

```json
{
  "title": "NIGHT SHIFT",                       // names the files; also the subtitle's story
  "subtitle": "a ManaEngine story",            // optional small line over the first shot (when it has no title)
  "size": [1080, 1920], "fps": 30,              // the defaults
  "retro": "VHS",                               // Default, VHS, Console, CRT, or "off"; "lines": 240 sets its pixel height
  "transition": 0.4,                            // crossfade seconds between shots; 0 cuts
  "font": "Assets/Fonts/Antonio/Antonio-Bold.ttf",        // captions and titles ("titleFont" for titles alone)
  "music": { "path": "Assets/Audio/Music/Monkeys Spinning Monkeys.wav", "volume": 0.5, "start": 0, "duck": 0.45 },
  "handheld": 0,                                // optional: a slow camera sway in every shot (0.3 subtle, 1 shaky)
  "idle": true,                                 // characters breathe, glance about and blink on their own
  "shots": [
    {
      "level": "Content/Levels/Stages/Empty Stage.manalevel",
      "clear": false,                           // true removes everything placed earlier (a level change always does)
      "set": [                                  // placed before the shot starts; stays for later shots on this level
        { "name": "Mio",  "asset": "zip:kenney_blocky-characters_20.zip/Models/GLB format/character-a.glb",
          "position": [46, 0, 48], "yaw": 90, "scale": 0.65 },
        { "name": "Desk", "asset": "zip:kenney_furniture-kit.zip/Models/GLTF format/desk.glb",
          "position": [49, 0, 47], "yaw": 0, "scale": 2.5 },
        { "name": "Lamp", "asset": "Prefabs/Lamp.manaprefab", "position": [51, 0, 46] },
        { "name": "Lamp Glow", "light": "lamp", "position": [51, 1.6, 46] }   // a light: lamp, candle, screen, moon, neon, fire
      ],
      "from": { "position": [48, 1.6, 53], "target": [48, 1.1, 47] },    // the camera at the start
      "to":   { "position": [48, 1.4, 51], "target": [48, 1.1, 47] },    // and the end (leave out to hold still)
      "fov": 60,                                // vertical degrees
      "seconds": 4,
      "sky": { "name": "DayNightCycle", "timeOfDay": 0.8, "toTimeOfDay": 0.9 },   // optional
      "exposure": 0.5,                                                    // optional: dims (or brightens) this shot
      "night": true,                            // optional: the sky after dark and the set's own light well down
      "zoom":  [ { "at": 1.6, "amount": 1.4, "seconds": 0.12, "sound": "whoosh" } ],   // a punch in (or "fov": 30)
      "shake": [ { "at": 2.5, "seconds": 0.5, "strength": 1.5 } ],                   // dies away over seconds
      "cards": [ { "style": "banner", "at": 0.6, "seconds": 2, "app": "Mia Cam", "color": "#ff8a3d",
                   "title": "Mia is on the move", "text": "Motion near your desk." } ],
      "actions": [                              // the timeline, "at" seconds into the shot
        { "at": 0.2, "type": "walk", "name": "Mio", "position": [48, 0, 48], "seconds": 1.5 },
        { "at": 1.8, "type": "face", "name": "Mio", "target": [48, 1, 53] },
        { "at": 2.0, "type": "animate", "name": "Mio", "clip": "emote-yes", "loop": false },
        { "at": 3.0, "type": "place", "name": "Ball", "asset": "Prefabs/Coin.manaprefab", "position": [48, 1, 49] },
        { "at": 3.5, "type": "remove", "name": "Ball" }
      ],
      "title": { "text": "NUCLEI", "position": [0, 0.5], "scale": 0.09 },  // or just "NUCLEI"
      "caption": "Sam Altman took my RAM.",     // the subtitle under the picture
      "sounds": [ { "sound": "ding", "at": 0.5, "volume": 0.8 }, { "path": "Assets/Audio/Line.wav", "at": 2 } ],
      "retro": "CRT",                           // optional, this shot only
      "commands": []                            // optional raw ManaEditor script commands before the shot (AGENTS.md)
    }
  ]
}
```

- **Coordinates** are world metres, +Y up. Levels sit at x and z of 32 and above. `Content/Levels/Stages/Empty Stage.manalevel`
  is a bare 24 m floor centred on [48, 0, 48] to build a set on.
- **Yaw** is degrees round +Y. Kenney models face +Z: yaw 0 faces a camera at larger z, 90 faces +X, 180 faces -Z.
- **Assets** are a model -- `zip:<pack>.zip/<path>.glb`, as `catalog.py` lists them -- a loose `.glb` by repo path, or a
  prefab by its path under `Content/` (`Prefabs/Lamp.manaprefab`).
- **Characters** (`kenney_blocky-characters_20`) animate: `idle` when placed, `walk` while walking, then `idle` again; any
  clip by `animate` (`emote-yes`, `emote-no`, `pick-up`, `sit`, `interact-right`, `attack-kick-right`, `die`...). They are
  2.7 m tall as authored, so scale 0.65 makes a 1.75 m person.
- **Actions**: `walk` (`position`, `seconds` -- about 1.4 m a second by default; `clip` other than walk, e.g. `sprint`),
  `face` (`target`, `seconds` to turn), `animate` (`clip`, `loop` -- true by default, `speed`), `place` (as in `set`),
  `remove`, `move`, `pose`, `attach`/`detach`, `show`/`hide` (below). Walks, turns and moves run alongside whatever
  comes next.
- **Poses** are named in [poses.json](poses.json) (`sit`, `sit_back`, `lie_side`, `lie_down` -- fitted to a dog's own build: belly down, front legs out, hind legs folded --, `cheer`, `hug`, `shrug`, `point`,
  `hold`, `toast`, `facepalm`, `think`, `sad`, `look_left`...; a story's own `"poses"` add more). A set item starts in
  one (`"pose": "sit"`); `{"type": "pose", "name": "Mark", "pose": "cheer", "at": 2, "seconds": 0.2}` blends to another
  over `seconds`. A list layers them, later ones winning per part: `["sit_back", "hold", "look_right"]`. Parts a rig
  lacks are skipped, so a dog takes `look_up` or `head_tilt` and ignores the arms.
- **Attach** carries a prop on another actor's part: `{"type": "attach", "name": "Wine", "to": "Mark", "part":
  "Right Hand", "position": [0, 0, 0.12], "upright": true}` (`position` in the part's frame, `rotation` degrees;
  `upright` keeps it level as a hand keeps a glass), or `"attach": {...}` on a set item. `detach` leaves it where it is.
- **Show / hide** turn something's meshes on or off, with an optional `effect`: `poof`, `sparkle`, `pop` or any pixelfx
  id (`effectScale`, 1 about a prop's size; `effectOffset` metres). A set item can start `"hidden": true` -- a swap is a
  hide and a show at the same moment: `{"type": "hide", "name": "Beer", "at": 1.1, "effect": "poof"}`.
- **Move** keys the actor itself (part `""`) and any named part of it over `seconds`: `x`/`y`/`z` metres and
  `pitch`/`yaw`/`roll` degrees added to where it stood, `[seconds, value]` pairs easing between points; it holds the
  last pose afterwards. Rigged characters have `Left Arm`/`Right Arm` pivots at the shoulder and `Left Leg`/`Right Leg`
  at the hip (pitch -90 raises an arm forward). Rolling out of bed:
  `{"type": "move", "name": "Mark", "at": 1, "seconds": 1.2, "parts": {"": {"y": [[0, 0.5], [1.2, 0]], "roll": [[0, 90], [1.2, 0]]}}}`.
  An actor's poses and moves fold into one track: poses set the base and moves add on top, so a hop (`y`) works in
  any pose and two moves on one part add up. Don't walk an actor while moving it whole.
- **Life** comes free: every character in the set (a prefab with a `Head`) breathes, lets its gaze wander, blinks now
  and then and, if it is a dog, sways its tail -- under any pose, talk or move. Walking swings a person's legs and arms
  (or trots a dog's paws), sized to the rig's legs. `"idle": false` on the story, a shot or a set item stops it
  (`"idleStrength": 0.5` calms one); `"cycle": false` on a walk keeps the legs still.
- **Camera**: `zoom` changes the field of view at `at` over `seconds` (`amount` 2 is twice as close, or a `fov` in
  degrees; add one with `amount` 1 to come back out), `shake` jolts it and dies away, `handheld` sways it slowly. They
  layer on the shot's `from`-`to` glide.
- **Cards** are drawn by the engine over the picture as it films (the `overlay` command; the builder draws each
  card as a picture), sharp -- the retro filter never touches them -- and they show in the Story Timeline preview: `banner` (a phone
  notification sliding down: `app`, `icon` letter, `color`, `title`, `text`, `when`), `bubble` (a text message popping
  in: `text`, `side` right for ours or left with `from`), `label` (a bold sticker: `text`, `color`, `ink`, `size`).
  `y` places them (a share of the height down); each plays its own sound (`notify`, `message`, `pop`; `"sound": false`).
- **Sounds** name a file (`path`, the story's root first, then the engine's) or an effect in [sounds.json](sounds.json)
  (`sound`: `poof`, `sparkle`, `pop`, `boing`, `ding`, `message`, `heartbeat`, `scratch`, `typing`, `sad-trombone`,
  `tada`, `notify`, `click`, `whoosh`, `thud`, `crash`, `jump`, `land`...; `make_sounds.py` synthesizes the new ones; a
  story's `"soundLibrary"` adds its own). Effects make their own (`poof` puffs); any action, zoom or shake can name one
  with `"sound"`. The music ducks under every line (`duck`, the share it keeps; 1 never ducks).
- **Lights** are set items with `light` instead of `asset`: a preset name or `{"preset", "color", "intensity",
  "range", "shadows"}`. They take `attach` (a phone screen lighting a face) and `show`/`hide` (a lamp switched off).
  `"night": true` darkens the sky and turns the set's ambient, fill and soft glow down to 0.22 (`stageLight` sets the
  share; glow of 1 and more -- screens, stars -- stays lit), so the placed lights carry the shot.
- **Titles** are drawn in the scene in front of the camera (so the retro filter pixelates them, like an old game's title):
  `position` is the centre on screen, -1..1 across and up; `scale` the height as a share of the screen.
- **Captions** are clean subtitles over the picture, lower third, fading in and out -- drawn by the engine while it
  films, like cards, so they are in the frames (re-captioning means filming again).
- **Word captions** (`"captions": "words"` on the story or a shot): one big word at a time as it is said, popping in.
  Times come from each talk's `dialogue.transcript[].words` (voices.py `speak` writes them; `align` adds them to an
  older recording), else each segment's span is shared out by letters.

The checker (`--story <file> --check`) reports, in sentences, every level, asset, clip, sound (or sound name) or music file
that does not exist, a card, zoom or shake it cannot read, an action naming something not on stage, and shots that are too long (20 s each, 90 s in all).

## Talking characters

Place a rigged prefab in the set and use its actor name in the action. Supply your own recording.

```json
{
  "type": "talk", "name": "Speaker", "at": 0, "seconds": 4.5,
  "path": "Assets/Audio/Line.wav", "volume": 1,
  "keys": {
    "blink": [[0, 0], [0.85, 0], [0.92, 1], [1, 0]],
    "brow": [[0, 0], [0.35, 1], [0.8, 0]]
  }
}
```

Use an isolated voice recording. FFmpeg reads it while building the script and mixes it once at the
same offset when encoding. The mouth follows loudness. Music or noise in the recording will also
move it. The line cuts off at `seconds` and must fit within the shot. Different actors can speak
together. Leave out `path` for a silent reaction.

Each optional channel holds a list of `[seconds from line start, value]` pairs in increasing time order.
Values ease between points and hold outside them. The face returns to rest after the line. A rigged prefab's lines and
blinks fold into one face track for the shot, and `nod`/`tilt` turn its `Head` as part of its move, so a pose's head
turn and a nod add up rather than fight.
Use 0 to 1 for `open` (overrides automatic opening), `round` (narrows the mouth) and `blink`.
Use -1 to 1 for `brow` (positive raises), `gaze` (positive toward local +X), `nod` and `tilt`.

To rig a new prefab, group the lips, teeth and tongue under a centred `Mouth` pivot at rest.
Full opening multiplies its height by six. Optional parts are `Head`, `Left Eye`, `Right Eye`,
`Left Pupil`, `Right Pupil`, `Left Brow` and `Right Brow`. Parent pupils to their eyes and the face
to the head. Allow 3.5 cm of pupil travel and 4.5 cm of brow lift in local space. Scale
the actor as a whole. Existing characters need these named parts to respond to the controls.

## Running it on a Linux server (a VPS)

No screen is needed: with no `DISPLAY` the editor runs under `xvfb-run`. Without a GPU, Vulkan falls back to Mesa's
software rasterizer (lavapipe) -- set `MANA_STORY_SOFTWARE=1` to insist on it. Recording steps the game clock a frame
at a time, so a slow machine only takes longer; the video still plays at full speed. On lavapipe a full-size frame
takes about a second (a 15 s story: ~10 minutes); `--draft` renders a quarter of the pixels.

```bash
# Ubuntu 24.04: .NET 10, a virtual screen, software Vulkan, ffmpeg, Python with Pillow and the Anthropic SDK
sudo apt-get install -y dotnet-sdk-10.0 xvfb mesa-vulkan-drivers libvulkan1 ffmpeg python3 python3-pip
pip install anthropic pillow
git clone https://github.com/ManaMarkTea/ManaEngine && cd ManaEngine
export ANTHROPIC_API_KEY=...            # for generate.py
MANA_STORY_SOFTWARE=1 python3 Tools/Stories/generate.py "<idea>" --render
```

Copy `Artifacts/Reels/<situation>_YYYY-MM-DD/Reel_NN.mp4` off the server (`scp`) and post it. The music is Kevin MacLeod's, CC BY 4.0: credit
him in the post (`Assets/Audio/Music/README.md`).
