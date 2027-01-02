#!/usr/bin/env python3
"""Films a trip file as a reel, out/reel.mp4 (README.md here).

film.py trips.json out/ [--parts 4] [--at-once 1] [--beats 36 60] [--every 16]
  --parts    film it in this many pieces, each loading only the ground it passes: for less graphics memory
  --at-once  how many of those pieces to film side by side
  --beats, --every   a quick look: only these beats, only every so many frames
"""
import argparse, os, shutil, subprocess, sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
APP = ROOT / "Artifacts/AutomationBin/ManaEditor.dll"
LEVEL = "Travel Globe.manalevel"


def film(folder):
    """One take in a window of its own; its log goes beside what it films."""
    screen = []
    if sys.platform == "linux" and not os.environ.get("DISPLAY"):
        screen = ["xvfb-run", "-a", "-s", "-screen 0 1080x1920x24"]
    command = [*screen, "dotnet", str(APP), "--play", str(folder / LEVEL), "--window-size", "1080x1920", "--mute",
               "--command-file", str(folder / "takes/script.json")]
    with open(folder / "film.log", "w", encoding="utf-8") as log:
        code = subprocess.run(command, cwd=ROOT, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT).returncode
    if code != 0:
        raise SystemExit(f"Filming stopped with code {code}: the end of {folder / 'film.log'} says why.")


def main():
    options = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    options.add_argument("trips", type=Path)
    options.add_argument("out", type=Path)
    options.add_argument("--parts", type=int, default=1)
    options.add_argument("--at-once", type=int, default=1)
    options.add_argument("--beats", nargs=2)
    options.add_argument("--every")
    chosen = options.parse_args()
    if not APP.exists():
        raise SystemExit("Build the app first: dotnet build ManaEditor -c Release -o Artifacts/AutomationBin")
    if not (os.environ.get("FFMPEG") or shutil.which("ffmpeg")):
        raise SystemExit("ffmpeg is needed to make the video: install it, or set FFMPEG to where it is.")
    out = chosen.out.resolve()
    os.environ["MANA_STORY_SOFTWARE"] = "1"

    look = []
    if chosen.beats:
        look += ["--beats", *chosen.beats]
    if chosen.every:
        look += ["--every", chosen.every]
    subprocess.run([sys.executable, str(HERE / "make_reel.py"), str(chosen.trips.resolve()), str(out),
                    "--parts", str(chosen.parts), *look], check=True)
    folders = [out]
    if chosen.parts > 1:
        folders = [out / f"part{i + 1}" for i in range(chosen.parts)]
    for old in (out / "takes").glob("[0-9][0-9]"):      # the frames of an earlier film
        shutil.rmtree(old)
    print(f"Filming in {len(folders)} take(s); each window closes itself when it is done.", flush=True)
    with ThreadPoolExecutor(max(1, chosen.at_once)) as pool:
        list(pool.map(film, folders))
    subprocess.run(["dotnet", str(APP), "--story", str(out / "story.json"), "--encode-only", "--takes", str(out / "takes"),
                    "--out", str(out / "reel.mp4")], cwd=ROOT, check=True)


if __name__ == "__main__":
    main()
