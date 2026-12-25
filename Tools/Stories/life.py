"""What a story gets without asking: characters breathe, drift their gaze and blink, legs swing while they walk, and the
camera can shake, punch in or sway handheld. story.py folds all of it into the per-frame tracks it hands the engine."""
import math
import random
import zlib

FACE_CHANNELS = ("open", "round", "blink", "brow", "gaze")
# ManaFaceRig turns the head by these for a nod or tilt of 1; a story folds them into the head's move instead.
NOD_DEGREES = math.degrees(0.18)
TILT_DEGREES = math.degrees(0.16)
DEFAULT_FOV = 55.0


def rng(*keys):
    return random.Random(zlib.crc32("/".join(str(k) for k in keys).encode("utf-8")))


def sample_keys(points, time):
    """[[seconds, value], ...] eased point to point, holding the ends."""
    if time <= points[0][0]:
        return points[0][1]
    for (start, a), (end, b) in zip(points, points[1:]):
        if time <= end:
            t = (time - start) / (end - start)
            return round(a + (b - a) * t * t * (3 - 2 * t), 4)
    return points[-1][1]


def smooth(t):
    t = min(1.0, max(0.0, t))
    return t * t * (3 - 2 * t)


# ----- idle life ----------------------------------------------------------------------------------------------------

def is_character(names):
    return names is not None and "Head" in names


def idle_offsets(name, names, t, strength=1.0):
    """Additive [x, y, z, pitch, yaw, roll] per part at time t: breath, a wandering gaze, a dog's tail sway."""
    r = rng(name, "idle")
    phases = [r.uniform(0, math.tau) for _ in range(6)]
    breath = math.sin(math.tau * t / r.uniform(3.4, 4.2) + phases[0])
    out = {}
    if "Head" in names:
        out["Head"] = [0, 0, 0,
                       strength * (1.2 * breath),
                       strength * (3.0 * math.sin(math.tau * t / r.uniform(7.5, 9.5) + phases[1])
                                   + 1.2 * math.sin(math.tau * t / r.uniform(2.8, 3.6) + phases[2])),
                       strength * 1.0 * math.sin(math.tau * t / r.uniform(5.5, 7.0) + phases[3])]
    # Arms ease out a touch on each breath in.
    lift = strength * 1.6 * (breath + 1) / 2
    if "Left Arm" in names:
        out["Left Arm"] = [0, 0, 0, 0, 0, -lift]
    if "Right Arm" in names:
        out["Right Arm"] = [0, 0, 0, 0, 0, lift]
    if "Tail" in names:
        out["Tail"] = [0, 0, 0, 0, 0, strength * 7.0 * math.sin(math.tau * t / r.uniform(1.1, 1.5) + phases[4])]
    return out


def blink_times(name, seconds):
    r = rng(name, "blink")
    times, t = [], r.uniform(0.6, 1.8)
    while t < seconds:
        times.append(t)
        # Now and then a double blink.
        if r.random() < 0.15:
            times.append(t + 0.22)
        t += r.uniform(2.2, 4.6)
    return times


def blink_at(times, t):
    for start in times:
        u = (t - start) / 0.14
        if 0 <= u <= 1:
            return 1 - abs(2 * u - 1)
    return 0.0


# ----- walk cycles --------------------------------------------------------------------------------------------------

def walks(timeline_walks, start_position):
    """[(start, end, distance)] for an actor's walks, in order, following on from where it stands."""
    spans, at_position = [], start_position
    for action in sorted(timeline_walks, key=lambda a: float(a.get("at", 0))):
        to = action["position"]
        distance = 0.0
        if at_position is not None:
            distance = math.dist(at_position, to)
        if "seconds" in action:
            seconds = float(action["seconds"])
        else:
            seconds = max(1, round(distance / 1.4 * 30)) / 30
        start = float(action.get("at", 0))
        spans.append((start, start + seconds, distance))
        at_position = to
    return spans


def fitted_poses(root):
    """Poses worked out from a rig's own proportions: a dog's lie_down (belly on the floor, front legs stretched out
    ahead, hind legs folded along its sides with the feet forward). Empty for anything else."""
    if not isinstance(root, dict):
        return {}
    body = next((child for child in root.get("children", []) if child.get("name") == "Body"), None)
    if body is None:
        return {}
    parts = {child.get("name"): child for child in body.get("children", []) if child.get("kind") == "Shape"}
    if "Left Front leg" not in parts:
        return {}
    scale = body.get("scale", [1, 1, 1])[1]

    def bottom(node):
        return node["position"][1] - node["size"][1] / 2

    legs = ("leg", "paw", "fringe")
    torso = [bottom(node) for name, node in parts.items() if not any(name.endswith(piece) for piece in legs)]
    if not torso:
        return {}
    floor = max(0.0, min(torso))
    # The whole body drops until its lowest fur meets the floor; legs then lie in Body's own units on that floor.
    pose = {"Body": {"y": round(-floor * scale, 4)}}
    for side, sign in (("Left", -1), ("Right", 1)):
        for end in ("Front", "Back"):
            leg = parts.get(f"{side} {end} leg")
            paw = parts.get(f"{side} {end} paw")
            if leg is None:
                continue
            x, y, z = leg["position"]
            width, length, depth = leg["size"]
            out = 0.0
            if end == "Back":
                out = sign * width * 0.35
            # Turned flat along the floor, pointing forward, its far end out past where it stood.
            lie_z = z + length * 0.35
            if end == "Back":
                lie_z = z + length * 0.15
            pose[leg["name"]] = {"x": round(out, 4), "y": round(floor + depth / 2 + 0.003 - y, 4),
                                 "z": round(lie_z - z, 4), "pitch": 90}
            if paw is not None:
                px, py, pz = paw["position"]
                pose[paw["name"]] = {"x": round(out, 4), "y": round(floor + paw["size"][1] / 2 + 0.004 - py, 4),
                                     "z": round(lie_z + length / 2 + paw["size"][2] * 0.25 - pz, 4)}
        fringe = parts.get(f"{side} Leg fringe")
        if fringe is not None:
            pose[fringe["name"]] = {"x": round(sign * fringe["size"][0] * 0.3, 4),
                                    "y": round(floor + fringe["size"][1] / 2 - fringe["position"][1], 4)}
    tail = parts.get("Tail")
    if tail is not None:
        # The tail drops to rest along the floor behind.
        pose["Tail"] = {"y": round(floor + tail["size"][2] - tail["position"][1] + 0.1, 4), "pitch": -40}
    return {"lie_down": pose}


def walk_offsets(names, positions, spans, t, scale=1.0):
    """Additive limb swing for whichever walk is under way at time t: a biped's legs and arms, or a dog's trot."""
    out = {}
    for start, end, distance in spans:
        if not start <= t <= end or end <= start:
            continue
        ease = min(1.0, (t - start) / 0.15, (end - t) / 0.15)
        travelled = distance * (t - start) / (end - start)
        if "Left Leg" in names and "Right Leg" in names:
            leg = positions.get("Left Leg", [0, 0.58, 0])[1] * scale
            phase = math.tau * travelled / max(0.3, 2.4 * leg)
            swing = 26 * ease * math.sin(phase)
            out["Left Leg"] = [0, 0, 0, -swing, 0, 0]
            out["Right Leg"] = [0, 0, 0, swing, 0, 0]
            if "Left Arm" in names:
                out["Left Arm"] = [0, 0, 0, 0.6 * swing, 0, 0]
            if "Right Arm" in names:
                out["Right Arm"] = [0, 0, 0, -0.6 * swing, 0, 0]
            if "Head" in names:
                out["Head"] = [0, 0, 0, 1.5 * ease * abs(math.sin(phase)), 0, 0]
        elif "Left Front leg" in names:
            leg = positions.get("Left Front leg", [0, 0.32, 0])[1] * scale
            phase = math.tau * travelled / max(0.2, 2.6 * leg)
            s = math.sin(phase)
            # Diagonal pairs trot together: each lifts and reaches forward on its half of the cycle.
            for side, front, sign in (("Left", "Front", 1), ("Right", "Back", 1), ("Right", "Front", -1), ("Left", "Back", -1)):
                lift = 0.2 * leg * ease * max(0.0, sign * s)
                reach = 0.12 * leg * ease * sign * math.cos(phase)
                for piece in ("leg", "paw"):
                    part = f"{side} {front} {piece}"
                    if part in names:
                        out[part] = [0, lift, reach, 0, 0, 0]
            if "Head" in names:
                out["Head"] = [0, 0, 0, 3 * ease * math.sin(2 * phase), 0, 0]
            if "Tail" in names:
                out["Tail"] = [0, 0, 0, 0, 0, 16 * ease * math.sin(2 * phase)]
    return out


# ----- faces --------------------------------------------------------------------------------------------------------

def face_track(name, talks, frames, fps, blinks, openings):
    """One face pose a frame for the whole shot -- every line's keys and mouth plus idle blinks -- and the nod and tilt
    taken out as head [pitch, roll] degrees a frame, for the head's move."""
    poses, head = [], []
    for i in range(frames):
        t = i / fps
        pose = {channel: 0.0 for channel in FACE_CHANNELS}
        nod = tilt = 0.0
        for talk, mouth in zip(talks, openings):
            start = round(float(talk.get("at", 0)) * fps)
            length = max(1, round((float(talk.get("at", 0)) + float(talk["seconds"])) * fps) - start)
            local = i - start
            if not 0 <= local < length:
                continue
            keys = talk.get("keys", {})
            for channel in FACE_CHANNELS:
                if channel in keys:
                    pose[channel] = sample_keys(keys[channel], local / fps)
            if "nod" in keys:
                nod = sample_keys(keys["nod"], local / fps)
            if "tilt" in keys:
                tilt = sample_keys(keys["tilt"], local / fps)
            if mouth is not None and "open" not in keys and local < len(mouth):
                pose["open"] = mouth[local]
        if blinks is not None:
            pose["blink"] = max(pose["blink"], blink_at(blinks, t))
        poses.append({k: round(v, 3) for k, v in pose.items() if abs(v) > 1e-4})
        head.append((NOD_DEGREES * max(-1, min(1, nod)), TILT_DEGREES * max(-1, min(1, tilt))))
    return poses, head


# ----- the camera ---------------------------------------------------------------------------------------------------

def wants_camera_track(shot, story):
    return bool(shot.get("shake") or shot.get("zoom") or shot.get("handheld", story.get("handheld", 0)))


def camera_track(shot, story, fps):
    """[x, y, z, tx, ty, tz, fov] a frame (frames + 1 rows): the from-to glide eased as move_camera eases it, with zooms
    (fov changes), shakes that die away, and a slow handheld sway on top."""
    frames = max(1, round(float(shot["seconds"]) * fps))
    start, end = shot["from"], shot.get("to", shot["from"])
    base_fov = float(shot.get("fov", DEFAULT_FOV))
    handheld = float(shot.get("handheld", story.get("handheld", 0)))
    zooms = sorted(shot.get("zoom", []), key=lambda z: float(z.get("at", 0)))
    shakes = shot.get("shake", [])
    r = rng(shot.get("level", ""), shot["seconds"], "camera")
    waves = [(r.uniform(0.25, 0.6), r.uniform(0, math.tau)) for _ in range(6)]
    jitter = [(r.uniform(14, 22), r.uniform(23, 31), r.uniform(0, math.tau), r.uniform(0, math.tau)) for _ in range(4)]
    rows = []
    for i in range(frames + 1):
        t = i / fps
        u = smooth(i / frames)
        position = [a + (b - a) * u for a, b in zip(start["position"], end["position"])]
        target = [a + (b - a) * u for a, b in zip(start["target"], end["target"])]
        reach = math.dist(position, target)

        fov = base_fov
        for zoom in zooms:
            at = float(zoom.get("at", 0))
            if t < at:
                break
            goal = float(zoom.get("fov", base_fov / max(0.05, float(zoom.get("amount", 1)))))
            fov += (goal - fov) * smooth((t - at) / max(1e-3, float(zoom.get("seconds", 0.25))))

        sway = [0.0] * 4
        if handheld:
            for axis in range(4):
                (f1, p1), (f2, p2) = waves[axis], waves[(axis + 2) % 6]
                sway[axis] = handheld * (math.sin(math.tau * f1 * t + p1) + 0.5 * math.sin(math.tau * f2 * 1.7 * t + p2))
        shake = [0.0] * 4
        for event in shakes:
            at, seconds = float(event.get("at", 0)), float(event.get("seconds", 0.5))
            if not at <= t <= at + seconds:
                continue
            amp = float(event.get("strength", 1)) * (1 - (t - at) / seconds) ** 2
            for axis, (fa, fb, pa, pb) in enumerate(jitter):
                shake[axis] += amp * (math.sin(math.tau * fa * t + pa) + 0.6 * math.sin(math.tau * fb * t + pb))
        # Position moves by centimetres; the aim by a share of how far away it looks, so it reads as a turn.
        position[0] += 0.012 * sway[0] + 0.03 * shake[0]
        position[1] += 0.012 * sway[1] + 0.03 * shake[1]
        target[0] += reach * (0.006 * sway[2] + 0.012 * shake[2])
        target[1] += reach * (0.006 * sway[3] + 0.012 * shake[3])
        rows.append([round(v, 4) for v in (*position, *target)] + [round(fov, 3)])
    return rows
