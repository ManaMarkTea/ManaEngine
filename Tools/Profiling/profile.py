"""Runs a build and takes performance reports at given times.

    python3 Tools/Profiling/profile.py --exe <ManaEditor or a game> --level <.manalevel> --at 5,20,60 --out <folder>

Each time is in seconds from when the level is ready. Every report is a page (<out>/<time>s.md) and its numbers (.json);
summary.md lists them side by side. Compare with an earlier run by passing its folder:

    ... --before <earlier out folder>

--script plays a command file first (AGENTS.md, "Testing levels with scripts"), so a profile can be taken while
something happens: a game's autopilot, say. It must leave out "quit". Its own waits count towards the times.
Use a release build, and keep its window in view: a covered window draws nothing. The frame limiter and vsync are off unless --capped, so the frame is measured, not the display.
"""
import argparse
import json
import os
import subprocess
import sys


def seconds_name(at):
    return f"{at:g}s"


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--exe", required=True, help="the build to run")
    parser.add_argument("--level", required=True, help="the level to play")
    parser.add_argument("--at", required=True, help="seconds to take a profile at, e.g. 5,20,60")
    parser.add_argument("--seconds", type=float, default=4.0, help="how long each one records (4)")
    parser.add_argument("--out", required=True, help="folder for the reports")
    parser.add_argument("--before", help="an earlier run's folder to compare with")
    parser.add_argument("--script", help="command file to play first")
    parser.add_argument("--size", help="window size, e.g. 1920x1080")
    parser.add_argument("--capped", action="store_true", help="keep vsync and the frame limiter")
    parser.add_argument("--pictures", action="store_true", help="a screenshot after each profile")
    options = parser.parse_args()

    try:
        times = sorted({float(part) for part in options.at.split(",")})
    except ValueError:
        parser.error("--at takes seconds with commas between, e.g. 5,20,60")
    if any(at < 0 for at in times):
        parser.error("--at takes times from 0 on")
    for first, second in zip(times, times[1:]):
        if second - first < options.seconds:
            parser.error(f"the profiles at {first:g} and {second:g} s overlap: each records for {options.seconds:g} s")

    out = os.path.abspath(options.out)
    os.makedirs(out, exist_ok=True)
    commands = []
    if options.script:
        with open(options.script, encoding="utf-8") as file:
            commands = json.load(file)
        if any(command.get("type") == "quit" for command in commands):
            parser.error("--script must not quit: the profiles come after it")
    reports = []
    for at in times:
        path = os.path.join(out, seconds_name(at) + ".md")
        numbers = os.path.join(out, seconds_name(at) + ".json")
        # An earlier run's files would pass for this one's if it stopped short.
        for old in (path, numbers):
            if os.path.exists(old):
                os.remove(old)
        report = {"type": "profile_report", "path": path, "seconds": options.seconds}
        if options.before:
            report["name"] = os.path.join(os.path.abspath(options.before), seconds_name(at) + ".json")
        commands += [{"type": "wait", "until": at}, report]
        if options.pictures:
            commands.append({"type": "screenshot", "path": os.path.join(out, seconds_name(at) + ".png")})
        reports.append((at, numbers, report.get("name")))
    commands.append({"type": "quit"})
    script = os.path.join(out, "commands.json")
    with open(script, "w", encoding="utf-8") as file:
        json.dump(commands, file, indent=1)

    arguments = [os.path.abspath(options.exe), "--play", os.path.abspath(options.level), "--mute", "--command-file", script]
    if options.size:
        arguments += ["--window-size", options.size]
    environment = dict(os.environ)
    if not options.capped:
        environment["MANA_UNCAPPED"] = "1"
    # Loading, the script's own waits, and room to spare.
    limit = times[-1] + len(times) * (options.seconds + 10) + 120
    log = os.path.join(out, "run.log")
    with open(log, "w", encoding="utf-8") as file:
        try:
            code = subprocess.run(arguments, env=environment, stdin=subprocess.DEVNULL, stdout=file, stderr=subprocess.STDOUT, timeout=limit).returncode
        except subprocess.TimeoutExpired:
            code = "timed out"

    lines = ["# Profiles", "", f"{os.path.basename(options.level)}, {options.seconds:g} s each.", "",
             "| at | fps | frame ms | 1 in 20 | CPU ms | GPU ms | frame before |", "|--:|--:|--:|--:|--:|--:|--:|"]
    missing = []
    hidden = []
    for at, numbers, before in reports:
        if not os.path.exists(numbers):
            missing.append(seconds_name(at))
            continue
        with open(numbers, encoding="utf-8") as file:
            report = json.load(file)
        totals = report["totals"]
        if report["drawn"] < report["frames"] * 0.95:
            hidden.append(seconds_name(at))
        was = ""
        if before and os.path.exists(before):
            with open(before, encoding="utf-8") as file:
                was = f"{json.load(file)['totals']['frame']:.2f}"
        fps = 1000 / totals["frame"] if totals["frame"] else 0
        lines.append(f"| {seconds_name(at)} | {fps:.0f} | {totals['frame']:.2f} | {totals['frame95']:.2f} | {totals['cpu']:.2f} | {totals['gpu']:.2f} | {was} |")
    with open(os.path.join(out, "summary.md"), "w", encoding="utf-8") as file:
        file.write("\n".join(lines) + "\n")
    print("\n".join(lines))
    if hidden:
        print(f"\nThe window was covered or hidden at {', '.join(hidden)}: those numbers mean nothing. Keep it in view and run again.", file=sys.stderr)
        return 1
    if missing or code != 0:
        print(f"\nNot everything ran (exit {code}); missing: {', '.join(missing) or 'none'}. See {log}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
