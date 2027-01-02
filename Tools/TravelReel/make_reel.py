#!/usr/bin/env python3
"""A year of travel as a reel: writes what ManaEngine films it from (README.md here).

make_reel.py trips.json out/ [--parts 4] [--beats 36 60] [--every 16] [--framing] [--level path]
  out/story.json         the story: its size, music and sounds, for --story --encode-only
  out/takes/script.json  the command file: one unbroken take, camera, routes, craft and type keyed to the music's beats
  out/routes/*.glb       each leg as a glowing tube, whole and in pieces (a piece a frame, so it draws itself behind the plane)
"""
import argparse, json, math, struct
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont
from scipy.interpolate import PchipInterpolator
from scipy.ndimage import gaussian_filter1d

HERE = Path(__file__).resolve().parent
FONTS = HERE.parents[1] / "Assets/Fonts/Barlow_Condensed"
RADIUS = 6371000.0
W, H, FPS, FOV = 1080, 1920, 30, 55.0

# One palette: cream type, and a colour for each way of travelling.
CREAM, DIM = (255, 246, 230), (192, 208, 224)
MODES = {
    "air": {"rgb": (255, 176, 84), "glow": (1.0, 0.50, 0.15), "strength": 2.1},
    "sea": {"rgb": (96, 228, 226), "glow": (0.25, 0.92, 0.90), "strength": 1.8},
    "road": {"rgb": (255, 246, 230), "glow": (1.0, 0.90, 0.74), "strength": 1.5},
}
LAG = 2  # frames the line stays behind the craft, so it comes out of the tail
THIN = [0.72 ** i for i in range(-5, 9)]
# What travels a leg (its "craft", or its mode's first): the asset, its length on screen in pixels, its length placed at
# scale 1 in metres, and which way its nose points along z.
MODELS = HERE / "Models"
CRAFT = {
    "plane": ("Prefabs/Aircraft/Airliner.manaprefab", 112, 37.8, -1),
    "ship": ("zip:kenney_watercraft-pack.zip/Models/GLB format/ship-ocean-liner.glb", 92, 21.3, 1),
    "car": (str(MODELS / "Blue Sedan.glb"), 140, 4.7, 1),
    "bus": (str(MODELS / "Touring Coach.glb"), 150, 12.1, 1),
}
REHEARSE = 2  # frames between the poses loaded before filming
ATLAS = 4096  # StoryOverlay.AtlasSize
GROW = 9      # frames a craft takes to grow as it sets off, and to shrink as it arrives
CRAFT_OF = {"air": "plane", "sea": "ship", "road": "car"}


# ---- the globe (ManaGeoTools' LatLong.ToUnitSphere: north is +Y, longitude 0 faces -Z)
def on_globe(lat, lon):
    la, lo = math.radians(lat), math.radians(lon)
    return np.array([-math.sin(lo) * math.cos(la), math.sin(la), -math.cos(lo) * math.cos(la)])


def unit(v):
    return v / np.linalg.norm(v)


def smooth(t):
    t = np.clip(t, 0.0, 1.0)
    return t * t * (3 - 2 * t)


class Camera:
    """Keys of [beat, latitude, longitude, distance km, tilt degrees, drop] about a ground point, eased through. Drop
    lowers the globe in the picture, as a share of its height. The sun goes along, over the camera's left shoulder."""

    def __init__(self, keys, frame_of, frames):
        k = np.array([[*key, 0][:6] for key in keys], float)
        f = np.array([frame_of(b) for b in k[:, 0]])
        values = np.column_stack([k[:, 1], k[:, 2], np.log(k[:, 3]), k[:, 4], k[:, 5]])
        at = np.clip(np.arange(frames + 1), f[0], f[-1])
        self.track = gaussian_filter1d(PchipInterpolator(f, values)(at), 7, axis=0, mode="nearest")
        self.rows, self.frame, self.sun = [], [], []
        for lat, lon, log_km, tilt, drop in self.track:
            up = on_globe(lat, lon)
            south = -unit(np.array([0, 1, 0]) - up * up[1])
            distance = math.exp(log_km) * 1000
            target = up * RADIUS
            eye = target + distance * (math.cos(math.radians(tilt)) * up + math.sin(math.radians(tilt)) * south)
            forward = unit(target - eye)
            right = unit(np.cross(forward, self.up(eye)))
            if abs(drop) > 1e-4:
                target = target + np.cross(right, forward) * distance * 2 * math.tan(math.radians(FOV / 2)) * drop
                forward = unit(target - eye)
                right = unit(np.cross(forward, self.up(eye)))
            light = unit(-up * 0.80 + right * 0.55 - np.cross(right, up) * -0.45)
            self.sun.append(light)
            self.rows.append([*eye, *target, FOV])
            self.frame.append((eye, right, np.cross(right, forward), forward))

    @staticmethod
    def up(eye):
        """PlanetCameraFit.Up: the way out from the planet near it, world +Y far off."""
        out = unit(eye)
        share = (np.linalg.norm(eye) - RADIUS) / RADIUS
        t = float(smooth((0.5 - share) / 0.4))
        angle = math.acos(max(-1.0, min(1.0, out[1]))) * t
        axis = unit(np.cross([0, 1, 0], out))
        y = np.array([0, 1.0, 0])
        return y * math.cos(angle) + np.cross(axis, y) * math.sin(angle)

    def see(self, f, point):
        """Frame pixels of a world point, and whether the globe hides it."""
        eye, right, up, forward = self.frame[min(f, len(self.frame) - 1)]
        d = point - eye
        z = d @ forward
        k = H / 2 / math.tan(math.radians(FOV / 2))
        return W / 2 + k * (d @ right) / z, H / 2 - k * (d @ up) / z, (eye - point) @ point > 0

    def metres_a_pixel(self, f, point):
        eye = self.frame[min(f, len(self.frame) - 1)][0]
        return np.linalg.norm(point - eye) * 2 * math.tan(math.radians(FOV / 2)) / H


# ---- routes
def great_circle(a, b, n):
    w = math.acos(max(-1.0, min(1.0, a @ b)))
    t = np.linspace(0, 1, n)[:, None]
    return (np.sin((1 - t) * w) * a + np.sin(t * w) * b) / math.sin(w)


class Route:
    """The line between two places: evenly spaced samples, and its width, which suits how close the camera is there."""

    def __init__(self, points, mode, lift):
        ends = [on_globe(*p) for p in points]
        angles = [math.acos(max(-1.0, min(1.0, a @ b))) for a, b in zip(ends, ends[1:])]
        parts = [great_circle(a, b, max(3, round(600 * w / sum(angles)))) for a, b, w in zip(ends, ends[1:], angles)]
        line = np.vstack([parts[0]] + [p[1:] for p in parts[1:]])
        if len(points) > 2:
            line = gaussian_filter1d(line, 5, axis=0, mode="nearest")
            line[0], line[-1] = ends[0], ends[-1]
        self.length = sum(angles) * RADIUS
        t = np.linspace(0, 1, len(line))
        height = lift + (0.085 * self.length * np.sin(math.pi * t) if mode == "air" else 0)
        self.points = line / np.linalg.norm(line, axis=1)[:, None] * (RADIUS + height)[:, None] \
            if np.ndim(height) else line / np.linalg.norm(line, axis=1)[:, None] * (RADIUS + height)
        self.centre = self.points.mean(0)
        self.widths = None

    def at(self, t):
        x = np.clip(t, 0, 1) * (len(self.points) - 1)
        return np.array([np.interp(x, np.arange(len(self.points)), self.points[:, i]) for i in range(3)])

    def radius_at(self, t):
        return float(np.interp(t, np.linspace(0, 1, len(self.widths)), self.widths))


def tube(route, t0, t1, sides=6, thin=1.0):
    n = max(2, int(math.ceil((t1 - t0) * 90)) + 1)
    ts = np.linspace(t0, t1, n)
    positions, normals, indices = [], [], []
    for i, t in enumerate(ts):
        p = route.at(t)
        along = unit(route.at(min(1, t + 0.004)) - route.at(max(0, t - 0.004)))
        side = unit(np.cross(along, p))
        out = np.cross(side, along)
        r = route.radius_at(t) * thin
        for s in range(sides):
            a = 2 * math.pi * s / sides
            normal = side * math.cos(a) + out * math.sin(a)
            normals.append(normal)
            positions.append(p + normal * r - route.centre)
        if i:
            for s in range(sides):
                a, b = (i - 1) * sides + s, (i - 1) * sides + (s + 1) % sides
                indices += [a, b, a + sides, b, b + sides, a + sides]
    return np.array(positions, np.float32), np.array(normals, np.float32), np.array(indices, np.uint32)


def write_glb(path, pieces, glow):
    """Named meshes sharing one glowing material."""
    blob, views, accessors, meshes, nodes = b"", [], [], [], []

    def add(data, target, component, kind, bounds=False):
        nonlocal blob
        views.append({"buffer": 0, "byteOffset": len(blob), "byteLength": data.nbytes, "target": target})
        entry = {"bufferView": len(views) - 1, "componentType": component, "count": len(data), "type": kind}
        if bounds:
            entry |= {"min": data.min(0).tolist(), "max": data.max(0).tolist()}
        accessors.append(entry)
        blob += data.tobytes()
        return len(accessors) - 1

    for name, (positions, normals, indices) in pieces:
        attributes = {"POSITION": add(positions, 34962, 5126, "VEC3", True), "NORMAL": add(normals, 34962, 5126, "VEC3")}
        meshes.append({"name": name, "primitives": [{"attributes": attributes, "indices": add(indices, 34963, 5125, "SCALAR"), "material": 0}]})
        nodes.append({"name": name, "mesh": len(meshes) - 1})
    doc = {
        "asset": {"version": "2.0"}, "scene": 0, "scenes": [{"nodes": [len(nodes)]}],
        "nodes": nodes + [{"name": "Route", "children": list(range(len(nodes)))}], "meshes": meshes, "accessors": accessors,
        "bufferViews": views, "buffers": [{"byteLength": len(blob)}],
        "materials": [{"name": "Route", "emissiveFactor": list(glow), "pbrMetallicRoughness": {"baseColorFactor": [1, 1, 1, 1], "metallicFactor": 0, "roughnessFactor": 1}}],
    }
    text = json.dumps(doc).encode()
    text += b" " * (-len(text) % 4)
    path.write_bytes(struct.pack("<4sII", b"glTF", 2, 28 + len(text) + len(blob)) + struct.pack("<I4s", len(text), b"JSON") + text
                     + struct.pack("<I4s", len(blob), b"BIN\0") + blob)


def heading(route, t, backwards, nose):
    """Where a craft sits on a route and its turn in degrees (Mana: roll, then pitch, then yaw), its nose at local +Z or -Z."""
    p = route.at(t)
    forward = unit(route.at(min(1, t + 0.004)) - route.at(max(0, t - 0.004)))
    if backwards:
        forward = -forward
    up = unit(p - forward * (p @ forward))
    forward = forward * nose
    pitch, yaw = math.asin(-max(-1, min(1, forward[1]))), math.atan2(forward[0], forward[2])
    right0 = np.array([math.cos(yaw), 0, -math.sin(yaw)])
    roll = math.atan2(-(up @ right0), up @ np.cross(forward, right0))
    return p, [math.degrees(a) for a in (pitch, yaw, roll)]


# ---- type
def font(weight, size):
    return ImageFont.truetype(str(FONTS / f"BarlowCondensed-{weight}.ttf"), size)


def type_picture(path, text, face, colour, spacing=0, width=None, shadow=10):
    """A line of type on a soft dark halo, so it reads over any ground. Returns the picture's size."""
    advance = [face.getlength(c) + spacing for c in text]
    wide = width or sum(advance) - spacing
    ascent, descent = face.getmetrics()
    pad = shadow * 2 + 4
    size = (int(wide + pad * 2), ascent + descent + pad * 2)
    ink = Image.new("L", size, 0)
    draw = ImageDraw.Draw(ink)
    x = pad + (wide - (sum(advance) - spacing)) / 2
    for c, step in zip(text, advance):
        draw.text((x, pad), c, font=face, fill=255)
        x += step
    dark = ink.filter(ImageFilter.GaussianBlur(shadow * 0.7)).point(lambda v: min(215, int(v * 1.5)))
    picture = Image.new("RGBA", size, (3, 9, 20, 0))
    picture.putalpha(dark)
    picture = Image.alpha_composite(picture, Image.merge("RGBA", [Image.new("L", size, c) for c in colour] + [ink]))
    picture.save(path)
    return size


class Reel:
    def __init__(self, trips, out, level, window, every=1):
        self.trips, self.out, self.level = trips, out, level
        self.beat = 60.0 / trips["bpm"]
        self.every = every
        self.first = self.frame_of(window[0])
        self.frames = self.frame_of(window[1])
        self.events = []
        self.setup = []
        self.sounds = []
        self.camera = Camera(trips["camera"], self.frame_of, self.frame_of(trips["beats"]))
        self.pictures = {}
        for folder in ("routes", "type", "takes"):
            (out / folder).mkdir(parents=True, exist_ok=True)

    def frame_of(self, beat):
        return round(beat * self.beat * FPS)

    def at(self, frame, **command):
        self.events.append((frame, command))

    # ---- overlays: rows of [x, y, scale, opacity], a frame each, from a frame on
    def overlay(self, name, picture, size, start, rows):
        end = start + len(rows)
        if end <= self.first or start >= self.frames:
            return
        if start < self.first:
            rows, start = rows[self.first - start:], self.first
        rows = [[round(float(x), 1), round(float(y), 1), round(float(s), 3), round(float(o), 3)] for x, y, s, o in rows]
        rows[-1][3] = rows[-1][3] if end >= self.frames else 0
        picture = Path(picture)
        with Image.open(picture) as whole:
            if whole.size == tuple(size):
                # Cut to its ink, evenly so its centre holds: the overlays share one atlas, which empty edges would fill.
                left, top, right, bottom = whole.getchannel("A").getbbox()
                x, y = min(left, whole.width - right), min(top, whole.height - bottom)
                size = (whole.width - 2 * x, whole.height - 2 * y)
                picture = picture.with_name(picture.stem + "-cut.png")
                whole.crop((x, y, x + size[0], y + size[1])).save(picture)
        self.at(start, type="overlay", name=name, path=str(picture), position=list(size), size=[W, H], motion={"overlay": rows})

    def words(self, key, text, face, colour, **style):
        if key not in self.pictures:
            path = self.out / "type" / f"{key}.png"
            self.pictures[key] = (path, type_picture(path, text, face, colour, **style))
        return self.pictures[key]

    def pop(self, name, key, x, y, start, end, anchor="centre", rise=26, hold=False):
        """Type that springs up into place at one frame and fades by another. x is its centre, or its left ink edge."""
        path, size = self.pictures[key]
        if anchor == "left":
            x += size[0] / 2 - 24
        if anchor == "right":
            x -= size[0] / 2 - 24
        rows = []
        for f in range(start, end + 1):
            t = (f - start) / 9
            ease = 1 - (1 - min(1, t)) ** 3
            fade = min(1, t * 1.6) * (1 if hold else min(1, (end - f) / 6))
            rows.append([x, y + rise * (1 - ease), 1, fade])
        self.overlay(name, path, size, start, rows)

    # ---- the routes and what travels them
    def build_routes(self):
        t = self.trips
        places = t["places"]
        self.place = {k: on_globe(v[1], v[2]) * RADIUS for k, v in places.items()}
        self.routes, self.legs = {}, []
        beats = [leg["at"] for trip in t["trips"] for leg in trip["legs"]]
        for before, after in zip(beats, beats[1:]):
            if after[0] < before[1]:
                raise SystemExit(f"The leg at beat {after[0]} leaves before the one before it lands, at {before[1]}.")
        for trip in t["trips"]:
            for leg in trip["legs"]:
                mode = leg.get("mode", "air")
                pair = (*sorted((leg["from"], leg["to"])), mode)
                start, end = (self.frame_of(b) for b in leg["at"])
                new = pair not in self.routes
                if new:
                    line = [places[leg["from"]][1:], *leg.get("via", []), places[leg["to"]][1:]]
                    route = Route(line, mode, {"air": 0, "sea": 1500, "road": 4500}[mode])
                    # As wide as it should look from where the camera is when it is drawn, each end for its own moment.
                    settle = min(self.frames, end + self.frame_of(1.2))
                    ts = np.linspace(0, 1, 60)
                    pixels = {"air": 2.6, "sea": 2.8, "road": 2.6}[mode]
                    near = [self.camera.metres_a_pixel(int(start + (settle - start) * x), route.at(x)) for x in ts]
                    route.widths = pixels * gaussian_filter1d(np.array(near), 3, mode="nearest")
                    route.name = f"R{len(self.routes)}"
                    route.origin, route.mode = leg["from"], mode
                    self.routes[pair] = route
                route = self.routes[pair]
                self.legs.append({"route": route, "mode": mode, "craft": leg.get("craft", CRAFT_OF[mode]), "start": start, "end": end, "new": new,
                                  "back": leg["from"] != route.origin, "miles": leg["miles"], "to": leg["to"], "from": leg["from"]})

    def thinness(self, route):
        """Which of THIN to show a finished line at, for each frame: a line drawn for the whole globe is a pipe up close."""
        ts = np.linspace(0, 1, 120)
        points = np.array([route.at(t) for t in ts])
        radii = np.array([route.radius_at(t) for t in ts])
        k = H / 2 / math.tan(math.radians(FOV / 2))
        wanted = np.ones(self.frames + 1)
        for f in range(self.frames + 1):
            eye, right, up, forward = self.camera.frame[f]
            d = points - eye
            z = d @ forward
            seen = (z > 0) & (np.abs(d @ right) < z * W / 2 / k) & (np.abs(d @ up) < z * H / 2 / k) & (-(d * points).sum(1) > 0)
            if seen.any():
                pixels = radii[seen] * k / z[seen]
                wanted[f] = min(3.4 / pixels.max(), max(1, 1.9 / np.median(pixels)))
        wanted = gaussian_filter1d(np.log(wanted), 5, mode="nearest")
        return np.abs(wanted[:, None] - np.log(THIN)[None]).argmin(1)

    @staticmethod
    def along(f, start, end):
        x = np.clip((f - start) / max(1, end - start), 0, 1)
        return float(0.45 * x + 0.55 * smooth(x))

    def stage_routes(self):
        rewind = [self.frame_of(b) for b in self.trips["rewind"]]
        finale = self.frame_of(self.trips["finale"])
        order = list(self.routes.values())
        for index, route in enumerate(order):
            leg = next(l for l in self.legs if l["route"] is route and l["new"])
            start, end = leg["start"], leg["end"]
            cuts = [self.along(f, start, end) for f in range(start, end + 1)]
            count = len(cuts) - 1
            look = MODES[route.mode]
            finished = [(max(end, self.first), self.frames)] + ([(self.first, rewound := round(rewind[0] + (rewind[1] - rewind[0] - 14) * (len(order) - 1 - index) / len(order)))] if self.first < rewind[1] else [])
            finished = [(a, min(b, self.frames)) for a, b in finished]
            levels = self.thinness(route)
            used = sorted({int(levels[f]) for a, b in finished for f in range(a, b)})
            for level in used:
                write_glb(self.out / "routes" / f"{route.name}w{level}.glb", [("whole", tube(route, 0, 1, thin=THIN[level]))], look["glow"])
            write_glb(self.out / "routes" / f"{route.name}p.glb", [(f"s{i}", tube(route, cuts[i], cuts[i + 1])) for i in range(count)], look["glow"])
            for suffix in [f"w{level}" for level in used] + ["p"]:
                self.setup.append({"type": "place", "name": route.name + suffix, "path": str(self.out / "routes" / f"{route.name}{suffix}.glb"),
                                   "position": [round(float(v), 1) for v in route.centre]})
                self.setup.append({"type": "emission", "name": route.name + suffix, "position": list(look["glow"]), "frames": int(look["strength"] * 100)})
                self.setup.append({"type": "hide", "name": route.name + suffix})
            # Everywhere at once to open on, wound back to January before the first beat drops.
            if self.first < rewind[1]:
                r0 = rewound
                self.at(r0, type="show", name=route.name + "p")
                steps = 14
                for i in range(count):
                    self.at(r0 + 1 + (count - 1 - i) * steps // count, type="hide", name=f"{route.name}p/s{i}")
            # Drawn a piece a frame behind the craft, then swapped for the whole.
            if start < self.first < end:
                self.setup += [{"type": "show", "name": f"{route.name}p/s{i}"} for i in range(max(0, self.first - start - LAG))]
            for i in range(count):
                f = min(start + i + LAG, end)
                if f >= self.first:
                    self.at(f, type="show", name=f"{route.name}p/s{i}")
            if end >= self.first:
                self.at(end, type="hide", name=route.name + "p")
            for a, b in finished:
                shown = None
                for f in range(a, b):
                    if levels[f] != shown:
                        if f == self.first:
                            self.setup.append({"type": "show", "name": f"{route.name}w{levels[f]}"})
                        else:
                            self.at(f, type="show", name=f"{route.name}w{levels[f]}")
                        if shown is not None:
                            self.at(f, type="hide", name=f"{route.name}w{shown}")
                        shown = levels[f]
                if b < self.frames and shown is not None:
                    self.at(b, type="hide", name=f"{route.name}w{shown}")

    def stage_craft(self):
        for number, leg in enumerate(self.legs):
            if leg["end"] <= self.first or leg["start"] >= self.frames:
                continue
            route, name = leg["route"], f"Craft {number}"
            a = max(leg["start"], self.first)
            ts = [self.along(f, leg["start"], leg["end"]) for f in range(a, leg["end"] + 1)]
            if leg["back"]:
                ts = [1 - x for x in ts]
            far = np.median([self.camera.metres_a_pixel(a + i, route.at(x)) for i, x in enumerate(ts)])
            asset, pixels, length, nose = CRAFT[leg["craft"]]
            rows = []
            grow = min(GROW, (leg["end"] - leg["start"]) / 3)
            for i, x in enumerate(ts):
                p, turn = heading(route, x, leg["back"], nose)
                near = min(a + i - leg["start"] + 1, leg["end"] - a - i + 1) / grow      # frames from the nearer end
                size = smooth(min(1, near))
                rows.append([round(float(v), 1) for v in p] + [round(v, 3) for v in turn] + [round(size, 3)])
            self.setup.append({"type": "place", "name": name, "path": asset, "position": [0, 0, 0], "scale": round(float(far * pixels / length), 2)})
            self.setup.append({"type": "hide", "name": name})
            self.at(a, type="move", name=name, motion={"": rows})
            self.at(a, type="show", name=name)
            self.at(leg["end"], type="hide", name=name)

    # ---- pins: a dot and a name at each place, tracked on the globe
    def stage_pins(self):
        t = self.trips
        dot = self.out / "type" / "dot.png"
        big = Image.new("RGBA", (120, 120), (0, 0, 0, 0))
        d = ImageDraw.Draw(big)
        d.ellipse((12, 12, 108, 108), fill=(3, 9, 20, 190))
        d.ellipse((28, 28, 92, 92), fill=(*CREAM, 255))
        big.resize((30, 30), Image.LANCZOS).save(dot)
        ring = self.out / "type" / "ring.png"
        big = Image.new("RGBA", (640, 640), (0, 0, 0, 0))
        ImageDraw.Draw(big).ellipse((16, 16, 624, 624), outline=(*CREAM, 255), width=18)
        big.resize((160, 160), Image.LANCZOS).save(ring)
        finale, rewind = self.frame_of(t["finale"]), self.frame_of(t["rewind"][0])
        face = font("SemiBold", 46)
        first = {t["home"]: self.frame_of(t["trips"][0]["from"] - 0.4)}
        arrivals = []
        for leg in self.legs:
            arrivals.append((leg["end"], leg["to"]))
            first[leg["to"]] = min(first.get(leg["to"], 10 ** 9), leg["end"])
        last = self.frame_of(t["beats"])
        for key, start in first.items():
            rows = []
            for f in range(start, last + 1):
                x, y, seen = self.camera.see(f, self.place[key])
                grow = min(1, (f - start) / 5)
                rows.append([x, y, 0.25 + 0.75 * grow, grow if seen else 0])
            self.overlay(f"dot {key}", dot, (30, 30), start, rows)
        if self.first < rewind:
            for key in first:
                rows = []
                for f in range(0, rewind + 24):
                    x, y, seen = self.camera.see(f, self.place[key])
                    rows.append([x, y, 0.85, (max(0, min(1, (rewind + 18 - f) / 14))) if seen else 0])
                self.overlay(f"open {key}", dot, (30, 30), 0, rows)
        for number, (start, key) in enumerate(arrivals):
            if key == t["home"]:
                continue
            rows = []
            for i in range(20):
                x, y, seen = self.camera.see(start + i, self.place[key])
                rows.append([x, y, 0.2 + 1.0 * (1 - (1 - i / 19) ** 2), (1 - i / 19) * 0.9 if seen else 0])
            self.overlay(f"ring {number}", ring, (160, 160), start, rows)
        # Names: each stays for the trip that reaches it. Home is named throughout the American part.
        named = []
        for trip in t["trips"]:
            until = self.frame_of(trip["to"])
            for leg in [l for l in self.legs if self.frame_of(trip["from"]) <= l["start"] < until and l["to"] != t["home"]]:
                if not any(n[0] == leg["to"] and n[2] >= leg["end"] for n in named):
                    named.append([leg["to"], leg["end"], max(until, leg["end"] + 20)])
        named.append([t["home"], first[t["home"]], self.frame_of(t["trips"][0]["to"])])
        sides = t.get("labelSides", {})
        for number, (key, start, end) in enumerate(named):
            path, size = self.words(f"pin-{key}", t["places"][key][0], face, CREAM, spacing=1, shadow=8)
            rows = []
            for f in range(start, end + 1):
                x, y, seen = self.camera.see(f, self.place[key])
                fade = min(1, (f - start) / 6) * min(1, (end - f) / 6)
                side = sides.get(key, "right")
                dx, dy = {"right": (size[0] / 2 - 2, 0), "left": (-size[0] / 2 + 2, 0), "up": (0, -44), "down": (0, 44)}[side]
                # One above or below its dot slides along to stay in the picture, as far as it still reads as the dot's.
                if dx == 0:
                    dx = max(-size[0] / 2 + 40, min(size[0] / 2 - 40, min(0, W - 24 - size[0] / 2 - x) + max(0, 24 + size[0] / 2 - x)))
                rows.append([x + dx, y + dy, 1, fade if seen else 0])
            self.overlay(f"name {number}", path, size, start, rows)

    # ---- the heads-up type: months, miles and the trip's card
    def stage_type(self):
        t = self.trips
        last, finale = self.frame_of(t["beats"]), self.frame_of(t["finale"])
        begin = self.frame_of(t["trips"][0]["from"])
        for name, top in (("top", True), ("bottom", False)):
            path = self.out / "type" / f"shade-{name}.png"
            tall = 620 if top else 800
            ramp = np.linspace(1, 0, tall // 4) ** 1.5 * (200 if top else 215)
            if not top:
                ramp = ramp[::-1]
            shade = np.zeros((tall // 4, (W + 8) // 4, 4), np.uint8)
            shade[..., :3] = (2, 7, 17)
            shade[..., 3] = ramp[:, None]
            Image.fromarray(shade).save(path)
            # A quarter size, drawn large: a soft ramp needs no pixels.
            rows = [[W / 2, tall / 2 if top else H - tall / 2, 1, min(1, max(0, (f - begin + 12) / 12)) * (min(1, max(0, (finale - f) / 10)) if not top else 1)]
                    for f in range(0, last + 1)]
            self.overlay(f"shade {name}", path, (W + 8, tall), 0, rows)

        # the year as its twelve months, the one in hand lit
        small, bright = font("SemiBold", 40), font("Bold", 46)
        month_of = [(self.frame_of(x["from"]), x["month"]) for x in t["trips"]]
        for m, name in enumerate("JAN FEB MAR APR MAY JUN JUL AUG SEP OCT NOV DEC".split()):
            x = W / 2 + (m - 5.5) * 82
            path, size = self.words(f"m{m}", name, small, DIM, shadow=5)
            lit = [next((month for start, month in reversed(month_of) if f >= start), 0) == m + 1 for f in range(begin, finale + 1)]
            glow = gaussian_filter1d(np.array(lit, float), 2)
            # Gone while the lit one stands in its place, or it shows round its edges.
            self.overlay(f"m{m}", path, size, begin, [[x, 236, 1, min(1, (f - begin) / 8) * 0.85 * (1 - g) * min(1, (finale - f) / 8)]
                                                      for f, g in zip(range(begin, finale + 1), glow)])
            if any(lit):
                path, size = self.words(f"lit{m}", name, bright, MODES["air"]["rgb"], shadow=5)
                self.overlay(f"lit{m}", path, size, begin, [[x, 236, 1 + 0.12 * g, g * min(1, (finale - f) / 8)] for f, g in zip(range(begin, finale + 1), glow)])

        # the odometer: a picture for each digit in each column, shown one at a time
        miles = np.zeros(last + 1)
        flights = np.zeros(last + 1, int)
        for leg in self.legs:
            f = np.arange(last + 1)
            miles += leg["miles"] * np.clip((f - leg["start"]) / (leg["end"] - leg["start"]), 0, 1)
            flights += (f >= leg["start"]) & (leg["mode"] == "air")
        big = font("ExtraBold", 168)
        cell = max(big.getlength(c) for c in "0123456789") + 2
        for d in range(10):
            self.words(f"d{d}", str(d), big, CREAM, width=cell, shadow=12)
        self.words("comma", ",", big, CREAM, shadow=12)
        size = self.pictures["d0"][1]
        comma = self.pictures["comma"][1]
        rows_of = {}
        for f in range(begin, last + 1):
            whole = f"{int(round(miles[f])):,}"
            # the finale's odometer is the same one, grown and brought down the frame
            g = float(smooth((f - finale) / 20))
            scale, y = 1 + 0.42 * g, 346 + 214 * g
            widths = [0.42 * cell if c == "," else cell for c in whole]
            x = W / 2 - sum(widths) * scale / 2
            shown = min(1, (f - begin) / 8)
            for place, (c, w) in enumerate(zip(whole[::-1], widths[::-1])):
                right = W / 2 + sum(widths) * scale / 2 - sum(widths[::-1][:place]) * scale
                rows_of.setdefault((place, c), {})[f] = [right - w * scale / 2, y, scale, shown]
        for (place, c), rows in rows_of.items():
            a, b = min(rows), max(rows)
            hidden = [W / 2, 346, 1, 0]
            picture = self.pictures["comma" if c == "," else f"d{c}"]
            self.overlay(f"odo {place}{c}", picture[0], picture[1], a, [rows.get(f, hidden) for f in range(a, b + 2)])
        path, size = self.words("miles", "MILES", font("SemiBold", 44), DIM, spacing=14, shadow=6)
        self.overlay("miles", path, size, begin, [[W / 2, 450 + 262 * float(smooth((f - finale) / 20)), 1, min(1, (f - begin) / 8)] for f in range(begin, last + 1)])

        # each trip's card, low on the left, clear of the app's own buttons
        for number, trip in enumerate(t["trips"]):
            a, b = self.frame_of(trip["from"]) + 2, self.frame_of(trip["to"]) - 1
            mode = next((l["mode"] for l in self.legs if l["start"] >= self.frame_of(trip["from"]) and l["mode"] != "air"), "air") \
                if any(l.get("mode") for l in trip["legs"]) and len(trip["legs"]) < 5 else "air"
            colour = MODES[mode]["rgb"]
            name = trip["name"]
            # what the trip was for has a line of its own, and the card stands that much higher
            lift = 74 if trip.get("occasion") else 0
            face = font("ExtraBold", 190)
            while face.getlength(name) > 860:
                face = font("ExtraBold", face.size - 6)
            self.words(f"card{number}", name, face, CREAM, shadow=14)
            self.pop(f"card{number}", f"card{number}", 84, 1440 - lift, a, b, "left", rise=60)
            self.words(f"when{number}", trip["when"], font("Bold", 58), colour, spacing=3, shadow=8)
            self.pop(f"when{number}", f"when{number}", 84, 1308 - lift, a + 3, b, "left")
            if lift:
                self.words(f"occasion{number}", trip["occasion"], font("Bold", 58), CREAM, spacing=3, shadow=8)
                self.pop(f"occasion{number}", f"occasion{number}", 84, 1566 - lift, a + 5, b, "left")
            notes = trip.get("stops") or [[trip["from"], trip["to"], trip["note"]]]
            if trip.get("stops"):
                notes = [[trip["from"], notes[0][0], trip["note"]]] + notes
            for i, (s, e, text) in enumerate(notes):
                self.words(f"note{number}-{i}", text, font("SemiBold", 54), CREAM if trip.get("stops") and i else DIM, spacing=5, shadow=8)
                self.pop(f"note{number}-{i}", f"note{number}-{i}", 84, 1566, self.frame_of(s) + (6 if i == 0 else 0), min(b, self.frame_of(e)), "left")

        # the opening title
        gone = self.frame_of(t["rewind"][1]) - 8
        self.words("year", t["year"], font("Black", 430), CREAM, spacing=4, shadow=22)
        self.words("headline", t["headline"], font("SemiBold", 74), MODES["air"]["rgb"], spacing=14, shadow=10)
        for key, y, start in (("year", 560, -12), ("headline", 800, -12)):
            self.pop(key, key, W / 2, y, start, gone)

        # the finale: what it all came to, a beat apart
        stats = t["stats"]
        self.words("around", stats["around"], font("SemiBold", 56), MODES["air"]["rgb"], spacing=5, shadow=9)
        self.pop("around", "around", W / 2, 800, self.frame_of(t["finale"] + 2.5), last, hold=True)
        for i, (figure, label) in enumerate(stats["columns"]):
            x, start = W / 2 + (i - 1) * 320, self.frame_of(t["finale"] + 3.5 + i)
            self.words(f"figure{i}", figure, font("ExtraBold", 190), CREAM, shadow=14)
            self.words(f"label{i}", label, font("SemiBold", 44), DIM, spacing=6, shadow=7)
            self.pop(f"figure{i}", f"figure{i}", x, 1310, start, last, rise=60, hold=True)
            self.pop(f"label{i}", f"label{i}", x, 1432, start + 3, last, hold=True)
        self.words("sum", f"{t['headline'].split(',')[0]} IN {t['year']}" if False else t["year"], font("Bold", 84), DIM, spacing=18, shadow=8)
        self.pop("sum", "sum", W / 2, 390, self.frame_of(t["finale"] + 1), last, hold=True)

    def stage_sun(self):
        """A light keeps its direction whatever its node does, so the level filmed is a copy with the Sun repeated a degree
        apart along its way, each lit in turn."""
        level = json.loads(self.level.read_text(encoding="utf-8"))
        authored = next(n for n in level["nodes"] if n["name"] == "Sun")
        level["nodes"].remove(authored)
        held, count = None, 0
        for f in range(self.first, self.frames + 1):
            light = self.camera.sun[f]
            if held is not None and light @ held > math.cos(math.radians(1.0)):
                continue
            held = light
            sun = json.loads(json.dumps(authored))
            sun |= {"id": f"{0x5a0000000000 + count:032x}", "name": f"Sun {count}"}
            sun["scripts"][0]["id"] = f"{0x5b0000000000 + count:032x}"
            sun["scripts"][0]["properties"] |= {"direction": [round(float(v), 5) for v in light], "enabled": count == 0}
            level["nodes"].append(sun)
            if count:
                self.at(f, type="show", name=f"Sun {count}")
                self.at(f, type="hide", name=f"Sun {count - 1}")
            count += 1
        self.level = self.out / self.level.name
        self.level.write_text(json.dumps(level, indent=2))

    def stage_sounds(self):
        seconds = lambda f: round((f - self.first) / FPS, 3)
        def sound(f, name, volume):
            if self.first <= f < self.frames:
                self.sounds.append({"sound": name, "at": seconds(f), "volume": volume})
        for leg in self.legs:
            if leg["new"] and leg["mode"] == "air":
                sound(leg["start"], "whoosh", 0.22)
        for trip in self.trips["trips"]:
            out = next(l for l in reversed([l for l in self.legs if self.frame_of(trip["from"]) <= l["start"] < self.frame_of(trip["to"]) - 20]) if l["to"] != self.trips["home"])
            sound(out["end"], "pop", 0.3)
        for i in range(3):
            sound(self.frame_of(self.trips["finale"] + 3.5 + i), "pop", 0.4)
        sound(self.frame_of(self.trips["finale"] + 2.5), "sparkle", 0.35)

    # ---- the files
    def write(self, take=None):
        self.build_routes()
        self.stage_routes()
        self.stage_craft()
        self.stage_pins()
        self.stage_type()
        self.stage_sun()
        self.stage_sounds()
        take = take or self.out / "takes" / "01"
        rows = [[round(float(v), 1) for v in r] for r in self.camera.rows[self.first:self.frames + 1:self.every]]
        clean = {"type": "record", "clean": True, "visible": False}
        commands = [{"type": "gizmos", "visible": False}, {"type": "floor", "visible": False}, clean,
                    {"type": "wait", "frames": 30},
                    {"type": "sky", "name": "Day"}, {"type": "retro", "visible": False}]
        commands += self.setup
        commands += [{"type": "move_camera", "position": rows[0][:3], "target": rows[0][3:6], "fov": FOV}, {"type": "wait", "seconds": 12},
                     # the whole flight once first, so the ground stays as sharp from start to end
                     {"type": "rehearse", "motion": {"camera": [*rows[::REHEARSE], rows[-1]]}},
                     # settle: each frame waits for its ground, outlines and pictures, so nothing pops in
                     {"type": "record", "path": str(take), "clean": True, "frames": FPS, "settle": True, "visible": False}, {"type": "wait", "frames": 4},
                     {"type": "record", "clean": True}, {"type": "camera_track", "motion": {"camera": rows}}]
        elapsed = 0
        total = (self.frames - self.first) // self.every
        events = []
        for frame, command in sorted(((max(f, self.first) - self.first, c) for f, c in self.events if f < self.frames), key=lambda e: e[0]):
            step = -(-frame // self.every)
            if "motion" in command and self.every > 1:
                command = command | {"motion": {k: v[step * self.every - frame::self.every] + v[-1:] for k, v in command["motion"].items()}}
                if not all(command["motion"].values()):
                    continue
            events.append((step, command))
        atlas = self.check_atlas(events)
        for frame, command in events:
            if frame > elapsed:
                commands.append({"type": "wait", "frames": frame - elapsed - 1})
                elapsed = frame
            commands.append(command)
        if total > elapsed:
            commands.append({"type": "wait", "frames": total - elapsed - 1})
        commands += [{"type": "stop_record"}, {"type": "wait", "frames": 3}, {"type": "quit"}]
        (self.out / "takes" / "script.json").write_text(json.dumps(commands))
        music = dict(self.trips["music"])
        music["start"] = round(music["start"] + self.first / FPS, 3)
        story = {"title": self.trips["title"], "size": [W, H], "fps": FPS, "retro": "off", "transition": 0, "music": music,
                 "shots": [{"level": str(self.level), "from": {"position": rows[0][:3], "target": rows[0][3:6]}, "fov": FOV,
                            "continuous": True, "seconds": (self.frames - self.first) / FPS, "sounds": self.sounds}]}
        (self.out / "story.json").write_text(json.dumps(story, indent=2))
        print(f"{self.frames - self.first} frames, {len(commands)} commands, {len(self.routes)} routes, {len(self.pictures)} pictures, atlas {atlas}/{ATLAS}")
        return story

    @staticmethod
    def check_atlas(events):
        """The engine's overlay atlas (4096 square, packed in shelves) leaves out whatever doesn't fit, without a word."""
        x, y, tall, packed = 4, 0, 4, set()
        for _, command in events:
            path = command.get("path")
            if command["type"] != "overlay" or path in packed:
                continue
            packed.add(path)
            with Image.open(path) as picture:
                w, h = picture.width + 2, picture.height + 2
            if x + w > ATLAS:
                x, y, tall = 0, y + tall, 0
            if y + h > ATLAS:
                raise SystemExit(f"The overlay atlas is full at {path}: its type is too big or there are too many pictures.")
            x, tall = x + w, max(tall, h)
        return y + tall

    def framing(self):
        """Each leg's ends as it leaves and lands, marked when outside the picture's clear middle."""
        self.build_routes()
        for leg in self.legs:
            words = []
            for label, f, key in (("leaves", leg["start"], leg["from"]), ("lands", leg["end"], leg["to"])):
                x, y, seen = self.camera.see(f, self.place[key])
                clear = seen and 70 < x < 960 and 500 < y < 1240
                words.append(f"{label} {key:5}{x:6.0f}{y:6.0f} {'  ' if clear else '!!'}")
            print(f"{leg['start'] / FPS / self.beat:5.1f}-{leg['end'] / FPS / self.beat:5.1f} {leg['mode']:5}", "   ".join(words))


def main():
    options = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    options.add_argument("trips", type=Path)
    options.add_argument("out", type=Path)
    options.add_argument("--beats", type=float, nargs=2, help="only this part, to look at it quickly")
    options.add_argument("--every", type=int, default=1, help="film only every so many frames, to look the whole thing over quickly")
    options.add_argument("--parts", type=int, default=1, help="film it in this many parts at once, a shot of the story each")
    options.add_argument("--framing", action="store_true", help="print where each leg's ends fall on screen, and film nothing")
    options.add_argument("--level", type=Path, default=HERE / "Travel Globe.manalevel")
    chosen = options.parse_args()
    trips = json.loads(chosen.trips.read_text(encoding="utf-8"))
    out, level = chosen.out.resolve(), chosen.level.resolve()
    first, last = chosen.beats or (0, trips["beats"])
    if chosen.framing:
        Reel(trips, out, level, (first, last), chosen.every).framing()
    elif chosen.parts == 1:
        Reel(trips, out, level, (first, last), chosen.every).write()
    else:
        cuts = [first + (last - first) * i / chosen.parts for i in range(chosen.parts + 1)]
        stories = [Reel(trips, out / f"part{i + 1}", level, (cuts[i], cuts[i + 1]), chosen.every).write(out / "takes" / f"{i + 1:02d}")
                   for i in range(chosen.parts)]
        story = stories[0] | {"shots": [shot for story in stories for shot in story["shots"]]}
        (out / "story.json").write_text(json.dumps(story, indent=2))


if __name__ == "__main__":
    main()
