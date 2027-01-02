# Make a reel of your year of travel

This makes a vertical 1080 x 1920 video of your trips on a turning globe. A plane, car, coach or ship draws each route, a
counter adds up the miles, every trip gets a card, and it ends on your totals, all timed to music.

You write down where you went in one file, and the engine films it. No coding is needed. `example.json` is a made-up year to
start from.

## What you need

- A computer with a proper graphics card. It was made on Windows with a 16 GB NVIDIA card, where a busy year used about 13 GB;
  with less, film it in parts (below). The Mac and Linux should work, but nobody has tried this tool there yet.
- [Git](https://git-scm.com), the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0), [Python 3](https://www.python.org/downloads/)
  and [ffmpeg](https://ffmpeg.org/download.html).
- The internet, for the ground: a year of trips keeps about 1.2 GB in the `Library` folder, which you can delete any time.

## Set it up, once

```bash
git clone https://github.com/ManaMarkTea/ManaEngine.git
cd ManaEngine
pip install numpy scipy pillow
dotnet build ManaEditor -c Release -o Artifacts/AutomationBin
```

Then film the example, to see that everything works:

```bash
python Tools/TravelReel/film.py Tools/TravelReel/example.json Artifacts/TravelReel/example
```

On the Mac and Linux the command is `python3`. A window opens, hops around the globe while it loads, then films and closes
itself. It may blink while it works; only the film counts. The video is `Artifacts/TravelReel/example/reel.mp4`.

## Make your own

### 1. List your trips

For each one: the dates, where you went and in what order, how you travelled (plane, car, coach or ship), and what it was for
if you want that on its card. A calendar, airline emails or a Google Maps Timeline export are good places to look.

### 2. Turn the list into a trip file

**With a coding assistant** (Claude Code or another), open the `ManaEngine` folder, and paste this with your list under it:

> Read Tools/TravelReel/README.md and Tools/TravelReel/example.json. Make me a trip file at Artifacts/TravelReel/my-trips.json
> from the trips below. Use city centres for places, never an address. Work out the miles and the totals. Leave at least two
> beats at each destination and one at home between trips. Check it with make_reel.py --framing, then film a quick look with
> --every 4 and show it to me before the full film.

**By hand**, copy `example.json` to `Artifacts/TravelReel/my-trips.json` and change it. "The trip file" below says what
everything in it means.

### 3. Take a quick look

```bash
python Tools/TravelReel/film.py Artifacts/TravelReel/my-trips.json Artifacts/TravelReel/look --every 4
```

This films one frame in 4, so it plays four times too fast and its sound doesn't fit, but it shows every card and where the
camera goes. To see one stretch properly, give its beats instead: `--beats 12 20`.

### 4. Film it

```bash
python Tools/TravelReel/film.py Artifacts/TravelReel/my-trips.json Artifacts/TravelReel/mine
```

A 90-second film takes around 8 minutes on the computer above. The first time is the longest, while the ground is fetched.

**If it runs out of graphics memory**, or crawls, film it in parts, one after another. Each part loads only the ground it passes:

```bash
python Tools/TravelReel/film.py Artifacts/TravelReel/my-trips.json Artifacts/TravelReel/mine --parts 4
```

### 5. Put it on your phone

The film is big, about 130 MB a minute. This makes one of about 100 MB a minute that looks all but the same:

```bash
ffmpeg -i Artifacts/TravelReel/mine/reel.mp4 -c:v libx264 -b:v 12900k -maxrate 25M -bufsize 40M -pix_fmt yuv420p -c:a copy -movflags +faststart phone.mp4
```

## Keep your address out of it

- Use your city's centre as home, to two decimals (`["Seattle", 47.61, -122.33]`), never where you live. A Timeline export has
  your exact home in it, so don't copy its coordinates, and don't share the export.
- Keep your trip file in `Artifacts/`, which Git ignores. It says where you were and when. This repository is public.

## The trip file

Times are in **beats** of the music, counted from the start of the film. At 105 beats a minute, a beat is 0.57 seconds.

| Field | What it is |
|---|---|
| `title`, `year`, `headline` | The video's name, and the year and words that open it |
| `bpm`, `beats` | The music's beats a minute, and how long the film is |
| `music` | `path` to a WAV file (in the repository, or a full path), `start` seconds into it, `volume` 0 to 1 |
| `places` | A short key for each place, and its `[name, latitude, longitude]`. West and south are negative |
| `home` | The key of the place you live |
| `labelSides` | Which side of its dot a place's name goes: `left`, `right` (if you don't say), `up` or `down` |
| `rewind`, `finale` | `rewind` is the beats in which the routes shown at the start are drawn back in. `finale` is the beat the totals come on |
| `trips` | One for each trip, in order: see below |
| `camera` | `[beat, latitude, longitude, distance in km, tilt, drop]`, in order; it glides between them. `tilt` is degrees from straight down. `drop`, which can be left out, lowers the globe in the picture |
| `stats` | The totals at the end: a line (`around`) and three `columns` of `[number, word]`. You work these out |

**Each trip** has:

- `month` (1 to 12), `name`, `when` and `note` for its card. `occasion` is what it was for, and can be left out.
- `from` and `to`: the beats its card is up, from about when you leave home until you are back.
- `legs`: each journey in it, in order, the one home included. A leg has the places it goes `from` and `to`, `at` the beats it
  leaves and lands, and its `miles`.
  - `mode` is `air` (if you don't say), `road` or `sea`.
  - `via` is a list of `[latitude, longitude]` it bends through, for roads and ships. Without it a road goes straight across
    whatever is in the way.
  - `craft` is `plane`, `car`, `bus` or `ship`, when it isn't the one its mode uses: a coach trip is `"mode": "road", "craft": "bus"`.
- `stops`, for a trip with several: `[from beat, to beat, "ATHENS"]` for each, shown on the card in turn.

### What makes it look good

- **Pace:** two beats or more at each destination, and one at home between trips. One leg must land before the next leaves; the
  tool stops and says which one doesn't. Long flights look right at 2 to 3.5 beats, short ones at about 1.5.
- **Camera:** for each leg, put one camera point where it leaves and one where it lands. Good distances are 6000 to 9000 km for a
  flight across a country or an ocean, 1000 to 2500 for a region and 600 to 1000 for islands or a road trip. Tilt more the closer you
  are: about 16 far out, 40 near.
- **Framing:** this prints where each leg leaves and lands on the screen, and marks `!!` beside one that is off it or behind the
  type:

  ```bash
  python Tools/TravelReel/make_reel.py Artifacts/TravelReel/my-trips.json Artifacts/TravelReel/look --framing
  ```
- **Your own music:** convert it with `ffmpeg -i song.mp3 song.wav`, look up its beats a minute, and set `start` to the moment of a
  beat. If the song is very fast, give half its beats a minute. Use music you may post: Kevin MacLeod's at
  [incompetech.com](https://incompetech.com) is free when you credit it.

## Change the look

Open `Tools/TravelReel/Travel Globe.manalevel` in the editor (`dotnet run --project ManaEditor`), and pick the planet:

- Its **Planet Paint** script has the colours of the land, sea and ice, and how strong the relief is.
- Its **Planet Imagery** script has the borders, and `statesOf`, the countries whose state lines are drawn (`USA, CAN`).

The colours of the routes and the type are at the top of `make_reel.py`. The car and the coach come from `make_vehicles.py`, which
writes them into `Models`.

## If something goes wrong

- **The film shows something half loaded:** `film.log`, beside the film or in its `part` folders, ends with how many frames were filmed before they were
  ready. It should be 0.
- **No borders or coastlines:** the log says which file under `Assets/GeoData` is missing. Check the clone finished.
- **"The overlay atlas is full":** there are too many cards and places for one take. Film it in parts.

The example's music is "Pixel Peeker Polka - faster" by Kevin MacLeod (incompetech.com), licensed under
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Credit it if you post the example.
