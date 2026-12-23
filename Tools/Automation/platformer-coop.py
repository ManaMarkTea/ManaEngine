"""Exercise 2D Sample in two desktop windows. Build ManaEditor (Debug) first."""
import argparse
import json
from pathlib import Path
import re
import secrets
import socket
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "Artifacts" / "PlatformerCoop"
APP = ROOT / "Artifacts/Bin/ManaEditor/Debug/net11.0/ManaEditor.dll"


def wait(frames):
    return {"type": "wait", "frames": frames}


def move(x, y):
    return {"type": "teleport_player", "position": [x, y, 40]}


def until(name, count=0):
    return {"type": "coop_wait", "name": name, "count": count}


def launch(name, options, steps):
    script = OUT / f"{name}.json"
    script.write_text(json.dumps(steps + [{"type": "quit"}]))
    flags = subprocess.CREATE_NO_WINDOW if sys.platform == "win32" else 0
    with (OUT / f"{name}.log").open("w") as log:
        return subprocess.Popen([
            "dotnet", APP, "--play", "Content/Levels/2D Sample.manalevel", "--mute",
            "--window-size", "960x540", "--name", name, *options, "--command-file", script,
        ], cwd=ROOT, stdout=log, stderr=subprocess.STDOUT, creationflags=flags)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--hera", action="store_true", help="Use a fresh room on Hera instead of localhost.")
    args = parser.parse_args()
    OUT.mkdir(exist_ok=True, parents=True)
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    host = [f"--host={port}"]
    guest = ["--join", f"127.0.0.1:{port}"]
    if args.hera:
        host = guest = ["--join", "wss://hera.manamarktea.com/relay/coop-" + secrets.token_hex(8)]
    log = {"type": "coop_log"}
    processes = []
    try:
        processes.append(launch("Fern", host, [until("round", 1), wait(60), move(39, 1.4),
            until("coins", 1), until("players", 2), wait(50), log,
            {"type": "screenshot", "path": str(OUT / "team.png")},
            until("coins", 2), until("won"), wait(40), log, wait(150), {"type": "coop_restart"},
            until("round", 2), wait(75), log, until("players", 1), log]))
        for _ in range(150):
            if "Welcomed as player 1" in (OUT / "Fern.log").read_text(errors="replace"):
                break
            time.sleep(0.1)
        processes.append(launch("Pip", guest, [until("players", 2), until("coins", 1),
            move(36, 1.3), {"type": "bow", "name": "hold_up"}, wait(95), log,
            {"type": "screenshot", "path": str(OUT / "visitor.png")},
            {"type": "bow", "name": "release"}, wait(55), move(47, 4.4), until("coins", 2),
            wait(75), log, move(246, 10), wait(135), log,  # Drop onto Fly 6.
            move(297.5, 4.2), until("won"), wait(30), log,
            until("round", 2), wait(120), log]))
        for process in processes:
            if process.wait(90):
                raise RuntimeError(f"Game failed. See {OUT}")
    finally:
        for process in processes:
            if process.poll() is None:
                process.terminate()
                process.wait()
    times = []
    for name, other in [("Fern", "Pip"), ("Pip", "Fern")]:
        lines = (OUT / f"{name}.log").read_text(errors="replace")
        result = re.search(rf"\[Coop\].*remotes 1 \[{other} at .*coins 2/\d+, defeated 1, Won at ([\d.]+)", lines)
        if not result:
            raise RuntimeError(f"{name} did not see the team win with two coins and one stomp. See {OUT}")
        times.append(result[1])
        if not re.search(r"\[Coop\] round 2, .*coins 0/\d+, defeated 0, Playing", lines):
            raise RuntimeError(f"{name} did not restart. See {OUT}")
    if times[0] != times[1]:
        raise RuntimeError(f"Finish times disagree {times}")
    print(f"Both players saw their teammate, two coins, one stomp, a win at {times[0]} and a restart. See {OUT}")


if __name__ == "__main__":
    main()
