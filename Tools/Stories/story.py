"""Turns a story -- shots with sets, actors, titles and captions -- into a portrait video for Instagram/TikTok stories.

    python Tools/Stories/story.py "Content/Stories/Night Shift.json"            # check, script, render, encode
    python Tools/Stories/story.py <story> --draft                                # a quick half-size preview first
    python Tools/Stories/story.py <story> --check                                # only check the story
    python Tools/Stories/story.py <story> --script-only                          # just write the command script
    python Tools/Stories/story.py <story> --encode-only                          # re-encode frames already rendered

A story is JSON (Tools/Stories/README.md has the format; Tools/Stories/generate.py writes one from an idea): a size,
a retro look, music, and shots -- each a level, things placed on it (props, characters, prefabs), a camera move, a
timeline of actions (walk, animate, face...), an in-world title, a caption and sounds. The script it writes drives
ManaEditor (`--command-file`) in a window of the story's size, recording each shot frame by frame; ffmpeg then captions
each shot, crossfades them, mixes the music and sounds, and writes an H.264 + AAC MP4.

On a server with no screen (a VPS) the editor runs under xvfb-run, on the GPU if it has one or else Mesa's software
Vulkan (lavapipe) -- slow, but recording steps time by the frame, so the video plays at full speed regardless.
"""
import argparse
import array
import math
import json
from datetime import date
import os
import re
import shutil
import struct
import subprocess
import sys
import time
import zipfile
from functools import lru_cache
from pathlib import Path

ENGINE = Path(__file__).resolve().parents[2]
ROOT = Path(os.environ.get("MANA_STORY_ROOT", ENGINE))
HOST_DLL = os.environ.get("MANA_STORY_HOST")
DEFAULT_FONT = "Assets/Fonts/Antonio/Antonio-Bold.ttf"
RETRO_LOOKS = ("Default", "VHS", "Console", "CRT")
ACTIONS = ("walk", "animate", "face", "remove", "place", "talk", "move", "pose", "attach", "detach", "show", "hide")
MOVE_CHANNELS = ("x", "y", "z", "pitch", "yaw", "roll")
# Effect names a show or hide may play; anything with a "/" is taken as a pixelfx id as it is.
EFFECTS = {"poof": "impacts/blunt-hit", "sparkle": "impacts/hit-spark", "pop": "impacts/crit-hit"}
# Effects are drawn 20 pixels to the metre, a few metres across; effectScale 1 is about a prop's size.
EFFECT_SCALE = 0.1
POSES_FILE = Path(__file__).resolve().parent / "poses.json"
MAX_SHOT_SECONDS = 20.0
MAX_STORY_SECONDS = 90.0


def slug(text):
    return re.sub(r"[^a-z0-9]+", "-", text.lower()).strip("-") or "story"


# ----- reading and checking a story ---------------------------------------------------------------------------------

def load_story(path):
    with open(path, encoding="utf-8") as file:
        story = json.load(file)
    return normalize(story, Path(path).stem)


def normalize(story, fallback_title="story"):
    story.setdefault("title", fallback_title)
    story.setdefault("size", [1080, 1920])
    story.setdefault("fps", 30)
    story.setdefault("transition", 0.4)
    for shot in story.get("shots", []):
        shot.setdefault("seconds", 3.0)
        # Older stories kept the camera on the shot itself.
        camera = shot.get("camera")
        if camera:
            for key in ("from", "to", "fov"):
                if key in camera and key not in shot:
                    shot[key] = camera[key]
    return story


def asset_exists(asset):
    """A model (repo path or zip: pack path) or a prefab (a Content path) that the engine can place."""
    if asset.startswith("zip:"):
        pack, _, entry = asset[4:].partition("/")
        zip_path = ROOT / "Assets" / pack
        return zip_path.exists() and entry in zip_entries(str(zip_path))
    if asset.startswith("@") and "/" in asset:
        mount, relative = asset[1:].split("/", 1)
        return (ROOT / "Games" / mount / "Content" / relative).is_file()
    if asset.endswith(".manaprefab"):
        return (ROOT / "Content" / asset).exists()
    return (ROOT / asset).exists()


@lru_cache(maxsize=None)
def zip_entries(zip_path):
    with zipfile.ZipFile(zip_path) as archive:
        return frozenset(archive.namelist())


@lru_cache(maxsize=None)
def model_clips(asset):
    """The animation clips in a GLB (read from its JSON chunk), or an empty tuple for anything else."""
    data = None
    try:
        if asset.startswith("zip:"):
            pack, _, entry = asset[4:].partition("/")
            with zipfile.ZipFile(ROOT / "Assets" / pack) as archive:
                data = archive.read(entry)
        elif asset.endswith(".glb"):
            data = (ROOT / asset).read_bytes()
    except (OSError, KeyError, zipfile.BadZipFile):
        return ()
    if not data or data[:4] != b"glTF":
        return ()
    length = struct.unpack("<I", data[12:16])[0]
    gltf = json.loads(data[20:20 + length])
    return tuple(animation.get("name", "") for animation in gltf.get("animations", []))


def is_point(value, size=3):
    return isinstance(value, list) and len(value) == size and all(isinstance(v, (int, float)) for v in value)


def pose_library(story):
    """poses.json's poses, with the story's own "poses" added over them: name -> part -> channel -> value."""
    poses = json.loads(POSES_FILE.read_text(encoding="utf-8"))["poses"]
    return {**poses, **story.get("poses", {})}


@lru_cache(maxsize=None)
def part_names(asset):
    """The node names in a prefab, so a pose can skip parts a rig does not have; None when it cannot be read."""
    if asset.startswith("@") and "/" in asset:
        mount, relative = asset[1:].split("/", 1)
        path = ROOT / "Games" / mount / "Content" / relative
    elif asset.endswith(".manaprefab"):
        path = ROOT / "Content" / asset
    else:
        return None
    try:
        root = json.loads(path.read_text(encoding="utf-8")).get("root")
    except (OSError, ValueError):
        return None
    names, stack = set(), [root]
    while stack:
        node = stack.pop()
        if isinstance(node, dict):
            names.add(node.get("name", ""))
            stack += node.get("children", [])
    return frozenset(names)


def combined_pose(poses, pose):
    """A pose by name, or a list of names layered in order (later ones win per part and channel); None if unknown."""
    names = pose if isinstance(pose, list) else [pose]
    merged = {}
    for name in names:
        if not isinstance(name, str) or name not in poses:
            return None
        for part, channels in poses[name].items():
            merged.setdefault(part, {}).update(channels)
    return merged


def effect_id(name):
    if not name:
        return None
    return EFFECTS.get(name, name)


def action_time(action):
    at = action.get("at", 0)
    return at if isinstance(at, (int, float)) else 0


def validate(story):
    """Every problem with the story, as sentences a person (or the generator's retry) can act on; empty when it is fine."""
    problems = []
    shots = story.get("shots")
    if not isinstance(shots, list) or not shots:
        return ["The story needs a non-empty \"shots\" list."]
    if story.get("retro") not in (None, "off", *RETRO_LOOKS):
        problems.append(f"retro must be one of {', '.join(RETRO_LOOKS)} or \"off\", not {story.get('retro')!r}.")
    music = story.get("music")
    if music:
        path = music.get("path") if isinstance(music, dict) else music
        if not path or not (ROOT / path).exists():
            problems.append(f"music file {path!r} does not exist.")

    total = 0.0
    placed = {}            # names on stage -> asset, carried from shot to shot on the same level
    level = None
    for index, shot in enumerate(shots):
        where = f"shot {index + 1}"
        if not shot.get("level") or not (ROOT / shot["level"]).exists():
            problems.append(f"{where}: level {shot.get('level')!r} does not exist.")
        if shot.get("level") != level or shot.get("clear"):
            placed = {}
        level = shot.get("level")
        seconds = shot.get("seconds")
        if not isinstance(seconds, (int, float)) or not 0.5 <= seconds <= MAX_SHOT_SECONDS:
            problems.append(f"{where}: seconds must be between 0.5 and {MAX_SHOT_SECONDS:g}.")
            seconds = 3.0
        total += seconds
        for pose_name in ("from", "to"):
            pose = shot.get(pose_name)
            if pose is None and pose_name == "to":
                continue
            if not isinstance(pose, dict) or not is_point(pose.get("position")) or not is_point(pose.get("target")):
                problems.append(f"{where}: \"{pose_name}\" needs a position and a target, each [x, y, z].")
        if shot.get("retro") not in (None, "off", *RETRO_LOOKS):
            problems.append(f"{where}: retro must be one of {', '.join(RETRO_LOOKS)} or \"off\".")
        if "exposure" in shot and not (isinstance(shot["exposure"], (int, float)) and 0.05 <= shot["exposure"] <= 4):
            problems.append(f"{where}: exposure must be a number from 0.05 to 4.")
        poses = pose_library(story)
        for item in shot.get("set", []):
            problems += check_place(item, where, placed)
        for item in shot.get("set", []):
            if "pose" in item and combined_pose(poses, item["pose"]) is None:
                problems.append(f"{where}: {item.get('name')}: no pose {item['pose']!r} (poses: {', '.join(sorted(poses))}).")
            if "attach" in item:
                problems += check_attach(item["attach"], item.get("name"), where, placed)
        talking_until = {}
        for action in sorted(shot.get("actions", []), key=action_time):
            kind = action.get("type")
            at = action.get("at", 0)
            if kind not in ACTIONS:
                problems.append(f"{where}: action type {kind!r} is not one of {', '.join(ACTIONS)}.")
                continue
            if not isinstance(at, (int, float)) or at < 0 or at > seconds:
                problems.append(f"{where}: action at {at!r}s is outside the shot's {seconds}s.")
            if kind == "place":
                problems += check_place(action, where, placed)
                continue
            name = action.get("name")
            if name not in placed:
                problems.append(f"{where}: {kind} names {name!r}, which is not on stage (place it in \"set\" first).")
                continue
            if kind == "talk":
                duration = action.get("seconds")
                if not isinstance(duration, (int, float)) or not 0 < duration <= seconds or not isinstance(at, (int, float)):
                    problems.append(f"{where}: talk needs positive seconds within the shot.")
                    continue
                if at + duration > seconds + 1e-6 or at < talking_until.get(name, 0) - 1e-6:
                    problems.append(f"{where}: {name}'s talk overlaps another line or extends past the shot.")
                talking_until[name] = at + duration
                if "path" in action and not (ROOT / str(action["path"])).is_file():
                    problems.append(f"{where}: missing voice file {action['path']!r}.")
                if not action.get("path") and not action.get("keys"):
                    problems.append(f"{where}: talk needs a voice path or face keys.")
                if not isinstance(action.get("keys", {}), dict):
                    problems.append(f"{where}: talk keys must map channels to lists of points.")
                    continue
                for channel, points in action.get("keys", {}).items():
                    low = 0 if channel in ("open", "round", "blink") else -1
                    if (channel not in ("open", "round", "blink", "brow", "gaze", "nod", "tilt")
                            or not isinstance(points, list) or not points
                            or any(not is_point(pair, 2) or not 0 <= pair[0] <= duration or not low <= pair[1] <= 1
                                   for pair in points)
                            or any(a[0] >= b[0] for a, b in zip(points, points[1:]))):
                        problems.append(f"{where}: invalid talk keys for {channel!r}.")
            if kind == "move":
                duration = float(action.get("seconds", 0))
                parts = action.get("parts")
                if duration <= 0 or at + duration > seconds + 1e-6:
                    problems.append(f"{where}: move needs positive seconds within the shot.")
                if not isinstance(parts, dict) or not parts:
                    problems.append(f"{where}: move needs parts mapping part names (\"\" the actor) to channels.")
                    continue
                for part, channels in parts.items():
                    if not isinstance(channels, dict):
                        problems.append(f"{where}: move part {part!r} must map channels to lists of points.")
                        continue
                    for channel, points in channels.items():
                        if (channel not in MOVE_CHANNELS or not isinstance(points, list) or not points
                                or any(not is_point(pair, 2) or not 0 <= pair[0] <= duration + 1e-6 for pair in points)
                                or any(a[0] >= b[0] for a, b in zip(points, points[1:]))):
                            problems.append(f"{where}: invalid move keys for {part!r} {channel!r} "
                                            f"(channels are {', '.join(MOVE_CHANNELS)}; [seconds, value] in time order).")
            if kind == "pose":
                if combined_pose(poses, action.get("pose")) is None:
                    problems.append(f"{where}: {name}: no pose {action.get('pose')!r} (poses: {', '.join(sorted(poses))}).")
                blend = action.get("seconds", 0.3)
                if not isinstance(blend, (int, float)) or blend < 0 or at + blend > seconds + 1e-6:
                    problems.append(f"{where}: pose {name} blends for {blend!r}s, past the shot's end.")
            if kind == "attach":
                problems += check_attach(action, name, where, placed)
            if kind in ("show", "hide") and action.get("effect") and action["effect"] not in EFFECTS and "/" not in action["effect"]:
                problems.append(f"{where}: {kind} {name}: effect {action['effect']!r} is not one of {', '.join(EFFECTS)} "
                                "or a pixelfx id like explosions/smoke-bomb.")
            if kind == "walk" and not is_point(action.get("position")):
                problems.append(f"{where}: walk {name} needs a position [x, y, z].")
            if kind == "face" and not is_point(action.get("target")):
                problems.append(f"{where}: face {name} needs a target [x, y, z].")
            if kind == "animate" or (kind == "walk" and action.get("clip")):
                clip = action.get("clip")
                clips = model_clips(placed[name])
                if kind == "animate" and not clip:
                    problems.append(f"{where}: animate {name} needs a clip.")
                elif clips and clip not in clips:
                    problems.append(f"{where}: {name} has no clip {clip!r}; it has {', '.join(clips)}.")
                elif not clips:
                    problems.append(f"{where}: {name} ({placed[name]}) has no animations to play.")
            if kind == "remove":
                placed.pop(name, None)
        title = shot.get("title")
        if title is not None and not (isinstance(title, str) or (isinstance(title, dict) and title.get("text"))):
            problems.append(f"{where}: title must be a string or {{\"text\": ...}}.")
        for sound in shot.get("sounds", []):
            if not (ROOT / str(sound.get("path", ""))).exists():
                problems.append(f"{where}: sound {sound.get('path')!r} does not exist.")
    if total > MAX_STORY_SECONDS:
        problems.append(f"The story runs {total:g}s; keep it under {MAX_STORY_SECONDS:g}s.")
    return problems


def check_attach(attach, name, where, placed):
    problems = []
    if not isinstance(attach, dict) or attach.get("to") not in placed or attach.get("to") == name:
        problems.append(f"{where}: attach {name} needs \"to\": something else on stage to hold it.")
        return problems
    names = part_names(placed[attach["to"]])
    if attach.get("part") and names is not None and attach["part"] not in names:
        problems.append(f"{where}: attach {name}: {attach['to']} has no part {attach['part']!r}.")
    if "position" in attach and not is_point(attach["position"]):
        problems.append(f"{where}: attach {name}: position must be [x, y, z].")
    if "rotation" in attach and not is_point(attach["rotation"]):
        problems.append(f"{where}: attach {name}: rotation must be [pitch, yaw, roll] in degrees.")
    return problems


def check_place(item, where, placed):
    problems = []
    name, asset = item.get("name"), item.get("asset")
    if not name:
        problems.append(f"{where}: everything placed needs a name.")
    if not asset or not asset_exists(asset):
        problems.append(f"{where}: {name}: asset {asset!r} does not exist.")
    if not is_point(item.get("position")):
        problems.append(f"{where}: {name}: position must be [x, y, z].")
    if name and asset:
        placed[name] = asset
    return problems


# ----- the command script -------------------------------------------------------------------------------------------

def retro_command(look, lines):
    if look in (None, False, "off", "Off", "none"):
        return {"type": "retro", "visible": False}
    command = {"type": "retro", "name": look if isinstance(look, str) else "Default"}
    if lines:
        command["count"] = int(lines)
    return command


def place_command(item):
    command = {"type": "place", "name": item["name"], "path": item["asset"], "position": item["position"]}
    if "yaw" in item:
        command["yaw"] = item["yaw"]
    if "scale" in item:
        command["scale"] = item["scale"]
    return command


def mouth_openings(path, fps, frames, ffmpeg):
    """Measure mono RMS at film cadence. Gate the room tone and scale against a loud syllable."""
    pcm = subprocess.check_output([ffmpeg, "-v", "error", "-i", str(ROOT / path), "-t", str(frames / fps),
                                   "-ac", "1", "-ar", "16000", "-f", "s16le", "-"])
    samples = array.array("h", pcm)
    levels = []
    for i in range(frames):
        block = samples[round(i * 16000 / fps):round((i + 1) * 16000 / fps)]
        levels.append(math.sqrt(sum(x * x for x in block) / max(1, len(block))))
    peak = max(1, max(levels) * 0.25, sorted(levels)[int(0.95 * (frames - 1))])
    levels = [min(1, max(0, (level / peak - 0.055) / 0.945) ** 0.65) for level in levels]
    padded = [0, *levels, 0]
    return [round((a + 4 * b + c) / 6, 3) for a, b, c in zip(padded, padded[1:], padded[2:])]


def sample_keys(points, time):
    if time <= points[0][0]:
        return points[0][1]
    for (start, a), (end, b) in zip(points, points[1:]):
        if time <= end:
            t = (time - start) / (end - start)
            return round(a + (b - a) * t * t * (3 - 2 * t), 4)
    return points[-1][1]


def action_command(action, fps, ffmpeg="ffmpeg"):
    kind = action["type"]
    if kind == "place":
        return place_command(action)
    command = {"type": kind, "name": action["name"]}
    if kind == "talk":
        start = action.get("at", 0)
        frames = max(1, round((start + action["seconds"]) * fps) - round(start * fps))
        keys = action.get("keys", {})
        poses = [{key: sample_keys(points, i / fps) for key, points in keys.items()} for i in range(frames)]
        if action.get("path") and "open" not in keys:
            for pose, value in zip(poses, mouth_openings(action["path"], fps, frames, ffmpeg)):
                pose["open"] = value
        command["poses"] = poses
    elif kind == "move" and "motion" in action:
        command["motion"] = action["motion"]
    elif kind == "move":
        frames = max(1, round(float(action["seconds"]) * fps))
        command["motion"] = {
            part: [[sample_keys(channels[c], i / fps) if c in channels else 0 for c in MOVE_CHANNELS]
                   for i in range(frames + 1)]
            for part, channels in action["parts"].items()}
    elif kind == "walk":
        command["position"] = action["position"]
        command["background"] = True
        if "seconds" in action:
            command["frames"] = max(1, round(float(action["seconds"]) * fps))
        if action.get("clip"):
            command["clip"] = action["clip"]
    elif kind == "face":
        command["target"] = action["target"]
        command["frames"] = max(1, round(float(action.get("seconds", 0.4)) * fps))
        command["background"] = True
    elif kind == "attach":
        command.update(attach_command(action, action["name"]))
    elif kind in ("show", "hide"):
        if action.get("effect"):
            command["effect"] = effect_id(action["effect"])
            command["scale"] = EFFECT_SCALE * float(action.get("effectScale", 1))
            if "effectOffset" in action:
                command["position"] = action["effectOffset"]
    elif kind == "animate":
        command["clip"] = action["clip"]
        if "loop" in action:
            command["loop"] = bool(action["loop"])
        if "speed" in action:
            command["speed"] = action["speed"]
    return command


def attach_command(attach, name):
    command = {"type": "attach", "name": name, "parent": attach["to"]}
    if attach.get("part"):
        command["part"] = attach["part"]
    if "position" in attach:
        command["position"] = attach["position"]
    if "rotation" in attach:
        command["rotation"] = [math.radians(v) for v in attach["rotation"]]
    if attach.get("upright"):
        command["upright"] = True
    return command


def compile_motion(shot, story, fps):
    """The shot's actions with each actor's poses and moves folded into one move from the start: poses blend into a
    base, and moves add their offsets on top (holding their last values), so none of them fights another."""
    poses = pose_library(story)
    frames = max(1, round(float(shot["seconds"]) * fps))
    assets = {item["name"]: item.get("asset", "") for item in shot.get("set", [])}
    timelines = {}
    for item in shot.get("set", []):
        if "pose" in item:
            timelines.setdefault(item["name"], {"start": item["pose"], "poses": [], "moves": []})
    others = []
    for action in shot.get("actions", []):
        if action["type"] == "pose":
            timelines.setdefault(action["name"], {"start": None, "poses": [], "moves": []})["poses"].append(action)
        elif action["type"] == "move":
            timelines.setdefault(action["name"], {"start": None, "poses": [], "moves": []})["moves"].append(action)
        else:
            others.append(action)
    for name, timeline in timelines.items():
        names = part_names(assets.get(name, ""))
        def has(part):
            return part == "" or names is None or part in names
        start = combined_pose(poses, timeline["start"]) if timeline["start"] else None
        steps = [(0.0, 0.0, start)] + sorted(
            ((float(a.get("at", 0)), float(a.get("seconds", 0.3)), combined_pose(poses, a["pose"])) for a in timeline["poses"]),
            key=lambda step: step[0])
        parts = {part for _, _, pose in steps if pose for part in pose if has(part)}
        for move in timeline["moves"]:
            parts |= set(move["parts"])
        def pose_value(pose, part, channel):
            if not pose:
                return 0.0
            return float(pose.get(part, {}).get(channel, 0.0))
        motion = {}
        for part in sorted(parts):
            track = []
            for i in range(frames + 1):
                t = i / fps
                row = []
                for channel in MOVE_CHANNELS:
                    value = pose_value(steps[0][2], part, channel)
                    for at, blend, pose in steps[1:]:
                        if t < at:
                            break
                        target = pose_value(pose, part, channel)
                        share = 1.0
                        if blend > 0 and t < at + blend:
                            share = (t - at) / blend
                            share = share * share * (3 - 2 * share)
                        value += (target - value) * share
                    for move in timeline["moves"]:
                        keys = move["parts"].get(part, {}).get(channel)
                        start = float(move.get("at", 0))
                        if keys and t >= start:
                            value += sample_keys(keys, t - start)
                    row.append(round(value, 4))
                track.append(row)
            motion[part] = track
        others.append({"type": "move", "name": name, "at": 0, "motion": motion})
    return others


def build_script(story, frames_dir, titles, ffmpeg="ffmpeg"):
    """The ManaEditor command file: each shot staged, posed, then recorded while its camera and actions play out."""
    fps = int(story["fps"])
    commands = [{"type": "gizmos", "visible": False}]
    current_level = None
    uses_exposure = "exposure" in story or any("exposure" in shot for shot in story["shots"])
    for index, shot in enumerate(story["shots"]):
        folder = frames_dir / f"{index + 1:02d}"
        if shot["level"] != current_level:
            commands += [{"type": "remove", "name": "*"}, {"type": "open_level", "path": shot["level"]},
                         {"type": "wait", "frames": int(story.get("loadFrames", 120))}]
            current_level = shot["level"]
        elif shot.get("clear"):
            commands.append({"type": "remove", "name": "*"})
        commands.append(retro_command(shot.get("retro", story.get("retro", "Default")), shot.get("lines", story.get("lines"))))
        commands += shot.get("commands", [])
        commands += [place_command(item) for item in shot.get("set", [])]
        commands += [attach_command(item["attach"], item["name"]) for item in shot.get("set", []) if "attach" in item]
        commands += [{"type": "hide", "name": item["name"]} for item in shot.get("set", []) if item.get("hidden")]

        # Exposure holds until changed, so once any shot dims, every shot says its own (0.92 is the engine's default).
        if uses_exposure:
            commands.append({"type": "lighting", "name": "exposure",
                             "value": float(shot.get("exposure", story.get("exposure", 0.92)))})
        sky = shot.get("sky")
        if sky:
            start = {"type": "sky", "name": sky.get("name", "DayNightCycle")}
            if "timeOfDay" in sky:
                start["timeOfDay"] = sky["timeOfDay"]
            commands.append(start)
        if index in titles:
            title = titles[index]
            commands.append({"type": "title", "name": "Story Title", "path": title["path"], "position": title["position"],
                             "scale": title["scale"]})
        else:
            commands.append({"type": "title", "name": "Story Title", "visible": False})

        pose = {"type": "move_camera", "position": shot["from"]["position"], "target": shot["from"]["target"]}
        if "fov" in shot:
            pose["fov"] = shot["fov"]
        commands += [pose, {"type": "wait", "frames": 20}]

        # Recording held (visible false) for the clean full-window view to settle, then let go.
        frames = max(1, round(float(shot["seconds"]) * fps))
        commands += [
            {"type": "record", "path": folder.relative_to(ROOT).as_posix(), "clean": True, "frames": fps, "visible": False},
            {"type": "wait", "frames": 4},
            {"type": "record", "clean": True},
        ]
        if sky and "toTimeOfDay" in sky:
            commands.append({"type": "sky", "name": sky.get("name", "DayNightCycle"), "timeOfDay": sky["toTimeOfDay"],
                             "frames": frames, "background": True})
        if "to" in shot:
            move = {"type": "move_camera", "position": shot["to"]["position"], "target": shot["to"]["target"],
                    "frames": frames, "background": True}
            if "fov" in shot:
                move["fov"] = shot["fov"]
            commands.append(move)

        # wait pauses on its own frame, then skips the requested number of additional frames.
        elapsed = 0
        for action in sorted(compile_motion(shot, story, fps), key=action_time):
            at = min(frames, max(0, round(float(action.get("at", 0)) * fps)))
            if at > elapsed:
                commands.append({"type": "wait", "frames": at - elapsed - 1})
                elapsed = at
            commands.append(action_command(action, fps, ffmpeg))
        if frames > elapsed:
            commands.append({"type": "wait", "frames": frames - elapsed - 1})
        commands += [{"type": "stop_record"}, {"type": "wait", "frames": 3}]
    commands.append({"type": "quit"})
    return commands


# ----- titles drawn for the engine to show in the scene -------------------------------------------------------------

def render_titles(story, out_dir):
    """Draws each shot's title to a PNG (Pillow) for the engine's title card; returns {shot index: title command fields}."""
    titles = {}
    wanted = [(index, shot["title"]) for index, shot in enumerate(story["shots"]) if shot.get("title")]
    if not wanted:
        return titles
    try:
        from PIL import Image, ImageDraw, ImageFont
    except ImportError:
        sys.exit("In-world titles need Pillow: pip install pillow")
    out_dir.mkdir(parents=True, exist_ok=True)
    for index, title in wanted:
        if isinstance(title, str):
            title = {"text": title}
        font_path = ENGINE / title.get("font", story.get("titleFont", story.get("font", DEFAULT_FONT)))
        font = ImageFont.truetype(str(font_path), 200)
        colour = tuple(title.get("color", [255, 255, 255]))
        shadow = tuple(title.get("shadow", [110, 30, 90]))
        lines = title["text"].split("\n")
        probe = ImageDraw.Draw(Image.new("RGBA", (8, 8)))
        boxes = [probe.textbbox((0, 0), line, font=font) for line in lines]
        line_height = max(box[3] - box[1] for box in boxes) + 30
        width = max(box[2] - box[0] for box in boxes) + 60
        height = line_height * len(lines) + 40
        picture = Image.new("RGBA", (width, height), (0, 0, 0, 0))
        draw = ImageDraw.Draw(picture)
        for number, (line, box) in enumerate(zip(lines, boxes)):
            x = (width - (box[2] - box[0])) // 2 - box[0]
            y = 20 + number * line_height - box[1]
            draw.text((x + 10, y + 10), line, font=font, fill=shadow + (255,))
            draw.text((x, y), line, font=font, fill=colour + (255,))
        path = out_dir / f"{index + 1:02d}.png"
        picture.save(path)
        titles[index] = {"path": path.resolve().as_posix(), "position": title.get("position", [0.0, 0.45]),
                         "scale": title.get("scale", 0.08 * len(lines))}
    return titles


# ----- running the editor -------------------------------------------------------------------------------------------

def editor_binary(rebuild):
    if HOST_DLL:
        return Path(HOST_DLL)
    output = ROOT / "Artifacts" / "AutomationBin"
    dll = output / "ManaEditor.dll"
    if rebuild or not dll.exists():
        print("Building ManaEditor into Artifacts/AutomationBin ...")
        subprocess.run(["dotnet", "build", str(ROOT / "ManaEditor"), "-o", str(output), "-v", "q", "-nologo"], check=True)
    return dll


def render(size, script_path, rebuild, timeout):
    width, height = size
    command = ["dotnet", str(editor_binary(rebuild)), "--window-size", f"{width}x{height}", "--mute",
               "--command-file", str(script_path)]
    environment = dict(os.environ)
    if sys.platform.startswith("linux") and not environment.get("DISPLAY") and not environment.get("WAYLAND_DISPLAY"):
        if not shutil.which("xvfb-run"):
            sys.exit("No display and no xvfb-run: apt-get install xvfb (see Tools/Stories/README.md).")
        command = ["xvfb-run", "-a", "-s", f"-screen 0 {width}x{height}x24"] + command
        lavapipe = Path("/usr/share/vulkan/icd.d/lvp_icd.json")
        if environment.get("MANA_STORY_SOFTWARE", "") == "1" and lavapipe.exists():
            environment["VK_ICD_FILENAMES"] = str(lavapipe)
    log_path = script_path.with_suffix(".log")
    print(f"Rendering at {width}x{height}; log in {log_path.relative_to(ROOT)}")
    started = time.time()
    with open(log_path, "w", encoding="utf-8") as log:
        result = subprocess.run(command, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT, env=environment, timeout=timeout)
    print(f"Rendered in {time.time() - started:.0f}s (exit {result.returncode})")
    errors = [line for line in log_path.read_text(encoding="utf-8", errors="replace").splitlines()
              if "Command file" in line and ("failed" in line.lower() or "error" in line.lower())]
    for line in errors[:10]:
        print(line)
    if result.returncode != 0:
        sys.exit(f"ManaEditor failed; see {log_path}")


# ----- encoding -----------------------------------------------------------------------------------------------------

def escape(text):
    return (text.replace("\\", "\\\\").replace("'", "’").replace(":", "\\:").replace(",", "\\,")
            .replace("%", "\\%"))


def wrap(text, width):
    lines, line = [], ""
    for word in text.split():
        if line and len(line) + 1 + len(word) > width:
            lines.append(line)
            line = word
        else:
            line = f"{line} {word}".strip()
    if line:
        lines.append(line)
    return lines


def ffmpeg_font(path):
    # drawtext's own escaping: a Windows drive colon must be escaped.
    return Path(path).resolve().as_posix().replace(":", "\\:")


def spoken_words(shot):
    """(start, end, word) for every word said in the shot, in shot seconds: aligned times when the transcript has them
    (voices.py speak/align), else each segment's span shared out by letters."""
    words = []
    for action in shot.get("actions", []):
        if action.get("type") != "talk" or not isinstance(action.get("dialogue"), dict):
            continue
        at = float(action.get("at", 0))
        for segment in action["dialogue"].get("transcript", []):
            timed = segment.get("words")
            if not timed:
                pieces = segment.get("text", "").split()
                total = sum(len(piece) + 1 for piece in pieces) or 1
                start, span, timed, used = float(segment["start"]), float(segment["end"]) - float(segment["start"]), [], 0
                for piece in pieces:
                    begin = start + span * used / total
                    used += len(piece) + 1
                    timed.append({"start": begin, "end": start + span * used / total, "text": piece})
            for word in timed:
                # voices.py writes [start, end, text].
                if isinstance(word, list):
                    word = {"start": word[0], "end": word[1], "text": word[2]}
                words.append((at + float(word["start"]), at + float(word["end"]), word["text"]))
    words.sort()
    return words


def word_captions(shot, font, text_size, seconds):
    """Meme-style captions: one big word at a time as it is said, popping in larger and settling."""
    words = spoken_words(shot)
    filters = []
    for number, (start, end, text) in enumerate(words):
        stop = end + 0.25
        if number + 1 < len(words) and words[number + 1][0] - end < 0.4:
            stop = min(stop, words[number + 1][0])
        stop = min(max(stop, start + 0.12), seconds)
        size = f"{text_size}*(1+0.3*max(0\\,1-(t-{start:.3f})/0.1))"
        filters.append(
            f"drawtext=fontfile='{font}':text='{escape(text.upper())}':fontsize='{size}':fontcolor=white:"
            f"x=(w-text_w)/2:y=h*0.68-text_h/2:borderw={max(4, text_size // 9)}:bordercolor=black:"
            f"shadowcolor=black@0.5:shadowx=4:shadowy=6:enable='between(t\\,{start:.3f}\\,{stop:.3f})'")
    return filters


def encode_shot(story, index, shot, folder, clip, ffmpeg, size):
    width, height = size
    fps = int(story["fps"])
    font = ffmpeg_font(ENGINE / story.get("font", DEFAULT_FONT))
    caption_size = int(story.get("captionSize", round(width * 0.062)))
    count = len(list(folder.glob("*.jpg"))) if folder.is_dir() else 0
    if count == 0:
        sys.exit(f"Shot {index + 1} has no frames in {folder}: render first.")
    seconds = count / fps
    fade = f"min(1\\,max(0\\,(t-0.25)/0.35))*min(1\\,max(0\\,({seconds:.3f}-0.2-t)/0.35))"
    filters = [f"scale={width}:{height}:flags=neighbor", "setsar=1"]
    texts = []
    if index == 0 and story.get("subtitle") and not shot.get("title"):
        texts.append((story["subtitle"], int(caption_size * 0.7), "h*0.12"))
    if shot.get("caption"):
        lines = wrap(shot["caption"], int(story.get("captionWidth", 26)))
        top = f"h*0.74-{len(lines) * caption_size * 0.6:.0f}"
        for number, line in enumerate(lines):
            texts.append((line, caption_size, f"{top}+{number * int(caption_size * 1.2)}"))
    if shot.get("captions", story.get("captions")) == "words":
        filters += word_captions(shot, font, int(caption_size * 1.6), seconds)
    for text, text_size, y in texts:
        filters.append(
            f"drawtext=fontfile='{font}':text='{escape(text)}':fontsize={text_size}:fontcolor=white:alpha='{fade}':"
            f"x=(w-text_w)/2:y={y}:box=1:boxcolor=black@0.45:boxborderw={max(8, text_size // 5)}:"
            f"shadowcolor=black@0.6:shadowx=3:shadowy=3")
    filters.append("format=yuv420p")
    subprocess.run([ffmpeg, "-y", "-hide_banner", "-loglevel", "error", "-framerate", str(fps), "-i",
                    str(folder / "%05d.jpg"), "-vf", ",".join(filters), "-r", str(fps), "-c:v", "libx264",
                    "-preset", "medium", "-crf", "16", str(clip)], check=True)
    return seconds


def audio_inputs(story, starts, total):
    """ffmpeg inputs and a filter graph mixing the music and every shot's sounds; None for a silent track."""
    inputs, parts, labels = [], [], []
    music = story.get("music")
    if music:
        if isinstance(music, str):
            music = {"path": music}
        inputs += ["-stream_loop", "-1", "-i", str(ROOT / music["path"])]
        start = float(music.get("start", 0))
        volume = float(music.get("volume", 0.6))
        parts.append(f"[{{n}}:a]atrim={start}:{start + total:.3f},asetpts=PTS-STARTPTS,aresample=44100,"
                     f"aformat=channel_layouts=stereo,volume={volume},afade=t=out:st={max(0, total - 1.5):.3f}:d=1.5[a{{n}}]")
    for index, shot in enumerate(story["shots"]):
        lines = [a for a in shot.get("actions", []) if a["type"] == "talk" and a.get("path")]
        for sound in [*shot.get("sounds", []), *lines]:
            trim = ""
            if sound.get("type") == "talk":
                # A line cut at the action's length, or starting off zero, clicks: ease both ends.
                length = float(sound["seconds"])
                trim = (f"atrim=duration={length},asetpts=PTS-STARTPTS,afade=t=in:d=0.006,"
                        f"afade=t=out:st={max(0.0, length - 0.02):.3f}:d=0.02,")
            at = starts[index] + float(sound.get("at", 0))
            delay = int(at * 1000)
            inputs += ["-i", str(ROOT / sound["path"])]
            parts.append(f"[{{n}}:a]{trim}aresample=44100,aformat=channel_layouts=stereo,volume={float(sound.get('volume', 1.0))},"
                         f"adelay={delay}|{delay}[a{{n}}]")
    if not parts:
        return None
    return inputs, parts


def encode(story, frames_dir, out_path, ffmpeg):
    size = story["size"]
    fps = int(story["fps"])
    clips_dir = frames_dir / "clips"
    clips_dir.mkdir(parents=True, exist_ok=True)
    clips = []
    for index, shot in enumerate(story["shots"]):
        clip = clips_dir / f"{index + 1:02d}.mp4"
        seconds = encode_shot(story, index, shot, frames_dir / f"{index + 1:02d}", clip, ffmpeg, size)
        clips.append((clip, seconds))
        print(f"shot {index + 1}: {seconds:.1f}s")

    fade = float(story["transition"])
    if len(clips) == 1:
        fade = 0.0
    inputs = []
    for clip, _ in clips:
        inputs += ["-i", str(clip)]
    graph, label, elapsed, starts = [], "0:v", clips[0][1], [0.0]
    for index in range(1, len(clips)):
        starts.append(elapsed - fade)
        if fade > 0:
            graph.append(f"[{label}][{index}:v]xfade=transition=fade:duration={fade}:offset={elapsed - fade:.3f}[v{index}]")
            elapsed += clips[index][1] - fade
        else:
            graph.append(f"[{label}][{index}:v]concat=n=2:v=1:a=0[v{index}]")
            elapsed += clips[index][1]
        label = f"v{index}"
    if len(clips) == 1:
        graph.append("[0:v]null[v0]")
        label = "v0"

    audio = audio_inputs(story, starts, elapsed)
    first_audio = len(clips)
    if audio is None:
        inputs += ["-f", "lavfi", "-t", f"{elapsed:.3f}", "-i", "anullsrc=channel_layout=stereo:sample_rate=44100"]
        audio_map = f"{first_audio}:a"
    else:
        extra, parts = audio
        inputs += extra
        labels = []
        for offset, part in enumerate(parts):
            n = first_audio + offset
            graph.append(part.replace("{n}", str(n)))
            labels.append(f"[a{n}]")
        graph.append(f"{''.join(labels)}amix=inputs={len(labels)}:normalize=0:duration=longest,"
                     f"atrim=0:{elapsed:.3f},alimiter=limit=0.95[mix]")
        audio_map = "[mix]"
    out_path.parent.mkdir(parents=True, exist_ok=True)
    subprocess.run([ffmpeg, "-y", "-hide_banner", "-loglevel", "error", *inputs,
                    "-filter_complex", ";".join(graph), "-map", f"[{label}]", "-map", audio_map,
                    "-r", str(fps), "-c:v", "libx264", "-preset", "slow", "-crf", "18", "-profile:v", "high",
                    "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "160k", "-t", f"{elapsed:.3f}",
                    "-movflags", "+faststart", str(out_path)], check=True)
    print(f"Wrote {out_path} ({elapsed:.1f}s, {size[0]}x{size[1]})")


# ----- the whole run ------------------------------------------------------------------------------------------------

def reserve_reel(title):
    """Reserve a new take even when two encodes finish together."""
    situation = re.sub(r"[^\w-]+", "_", title).strip("_") or "Story"
    folder = ROOT / "Artifacts" / "Reels" / f"{situation}_{date.today().isoformat()}"
    folder.mkdir(parents=True, exist_ok=True)
    numbers = [int(m[1]) for p in folder.iterdir() if (m := re.fullmatch(r"Reel_(\d+)\.mp4", p.name))]
    take = max(numbers, default=0) + 1
    while True:
        path = folder / f"Reel_{take:02d}.mp4"
        try:
            path.touch(exist_ok=False)
            return path
        except FileExistsError:
            take += 1


def make(story, *, draft=False, preview=False, out=None, script_only=False, encode_only=False, rebuild=False,
         timeout=3 * 3600, ffmpeg=None):
    problems = validate(story)
    if problems:
        sys.exit("The story has problems:\n  " + "\n  ".join(problems))
    suffix = ""
    if draft:
        suffix = "-draft"
    if preview:
        suffix = "-preview"
    name = slug(story["title"]) + suffix
    frames_dir = Path(os.environ.get("MANA_STORY_TAKES", ROOT / "Artifacts" / "Stories" / name))
    script_path = frames_dir / "script.json"
    # A draft renders at half size (a quarter of the pixels) and is scaled back up: the retro filter's blocks hide it.
    render_size = list(story["size"])
    if draft:
        render_size = [story["size"][0] // 2, story["size"][1] // 2]
    if preview:
        # The generator's look at its own shots: small and quick, frames only, no video.
        render_size = [story["size"][0] // 4, story["size"][1] // 4]

    if not encode_only:
        frames_dir.mkdir(parents=True, exist_ok=True)
        if not os.environ.get("MANA_STORY_TAKES"):
            for old in frames_dir.glob("[0-9][0-9]"):
                shutil.rmtree(old)
        titles = render_titles(story, frames_dir / "titles")
        commands = build_script(story, frames_dir, titles, ffmpeg or os.environ.get("FFMPEG") or "ffmpeg")
        script_path.write_text(json.dumps(commands, indent=1), encoding="utf-8")
        print(f"Script: {script_path.relative_to(ROOT)}")
        if script_only:
            return None
        render(render_size, script_path, rebuild, timeout)
    if preview:
        return frames_dir
    ffmpeg = ffmpeg or os.environ.get("FFMPEG") or shutil.which("ffmpeg")
    if not ffmpeg:
        sys.exit("No ffmpeg: install it, pass --ffmpeg or set FFMPEG.")
    out_path = Path(out) if out else reserve_reel(story.get("situation") or story["title"])
    try:
        encode(story, frames_dir, out_path, ffmpeg)
    except (Exception, SystemExit, KeyboardInterrupt):
        if not out:
            out_path.unlink(missing_ok=True)
        raise
    return out_path


def preview_frames(frames_dir, story, per_shot=3):
    """Paths of a few frames from each rendered shot -- its start, middle and end -- in shot order."""
    picked = []
    for index in range(len(story["shots"])):
        frames = sorted((frames_dir / f"{index + 1:02d}").glob("*.jpg"))
        if not frames:
            picked.append([])
            continue
        step = max(1, (len(frames) - 1) // max(1, per_shot - 1))
        picked.append([frames[min(len(frames) - 1, i * step)] for i in range(per_shot)])
    return picked


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("story")
    parser.add_argument("--out", help="the MP4 (default Artifacts/Reels/<situation>_YYYY-MM-DD/Reel_NN.mp4)")
    parser.add_argument("--draft", action="store_true", help="render at half size for a quick look")
    parser.add_argument("--check", action="store_true", help="only check the story")
    parser.add_argument("--script-only", action="store_true", help="write the command script and stop")
    parser.add_argument("--encode-only", action="store_true", help="encode frames already rendered")
    parser.add_argument("--rebuild", action="store_true", help="rebuild ManaEditor even if a build is there")
    parser.add_argument("--timeout", type=int, default=3 * 3600, help="seconds the render may take")
    parser.add_argument("--ffmpeg", default=None)
    options = parser.parse_args()

    story = load_story(options.story)
    if options.check:
        problems = validate(story)
        print("\n".join(problems) or "The story checks out.")
        sys.exit(1 if problems else 0)
    make(story, draft=options.draft, out=options.out, script_only=options.script_only,
         encode_only=options.encode_only, rebuild=options.rebuild, timeout=options.timeout, ffmpeg=options.ffmpeg)


if __name__ == "__main__":
    main()
