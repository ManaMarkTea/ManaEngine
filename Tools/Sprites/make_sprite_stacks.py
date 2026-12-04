"""Builds the sprite stack samples in Content/Sprites/Stacks: small voxel models cut into horizontal slices,
saved as one sheet per model (slices left to right, bottom first) with a .manasheet for the SpriteStack script.
Ids come from the names, so running it again keeps every reference. python Tools/Sprites/make_sprite_stacks.py"""
import hashlib, json, os
import numpy as np
from PIL import Image

OUT_DIR = os.path.join(os.path.dirname(__file__), "..", "..", "Content", "Sprites", "Stacks")
PPU = 16  # a voxel is 1/16 m


def rgba(hex_colour):
    h = hex_colour.lstrip("#")
    return np.array([int(h[i:i + 2], 16) for i in (0, 2, 4)] + [255], dtype=np.uint8)


class Model:
    """Voxels as [height, depth, width]: depth row 0 is the far side, the top of each slice picture."""

    def __init__(self, width, depth, height):
        self.v = np.zeros((height, depth, width, 4), dtype=np.uint8)

    def box(self, x0, x1, y0, y1, z0, z1, colour):
        """Fills x in [x0, x1), depth [y0, y1), height [z0, z1)."""
        self.v[z0:z1, y0:y1, x0:x1] = rgba(colour)

    def cylinder(self, cx, cy, radius, z0, z1, colour, shell=None):
        h, d, w, _ = self.v.shape
        ys, xs = np.mgrid[0:d, 0:w]
        dist = np.hypot(xs + 0.5 - cx, ys + 0.5 - cy)
        inside = dist <= radius
        for z in range(z0, z1):
            self.v[z][inside] = rgba(colour)
            if shell is not None:
                self.v[z][inside & (dist > radius - 1.0)] = rgba(shell)

    def cone(self, cx, cy, r0, r1, z0, z1, colour, tip=None):
        for z in range(z0, z1):
            t = (z - z0) / max(1, z1 - z0 - 1)
            self.cylinder(cx, cy, r0 + (r1 - r0) * t, z, z + 1, colour)
        if tip is not None:
            self.v[z1 - 1, int(cy), int(cx)] = rgba(tip)

    def shade(self):
        """Lighter toward the top, and a darker rim round each slice's outline, so layers read as a solid."""
        h = self.v.shape[0]
        out = self.v.copy()
        for z in range(h):
            layer = self.v[z].astype(np.float32)
            solid = layer[..., 3] > 0
            light = 0.78 + 0.22 * z / max(1, h - 1)
            pad = np.pad(solid, 1)
            edge = solid & ~(pad[:-2, 1:-1] & pad[2:, 1:-1] & pad[1:-1, :-2] & pad[1:-1, 2:])
            factor = np.where(edge, light * 0.8, light)
            layer[..., :3] *= factor[..., None]
            out[z] = np.clip(layer, 0, 255).astype(np.uint8)
        return out


def car():
    m = Model(14, 26, 11)
    m.box(1, 13, 2, 24, 2, 5, "#d8413a")          # body
    m.box(2, 12, 7, 18, 5, 9, "#d8413a")          # cabin
    m.box(3, 11, 6, 8, 5, 8, "#7fc8e8")           # windscreen (front is the far side)
    m.box(3, 11, 17, 19, 5, 8, "#7fc8e8")         # back window
    m.box(1, 2, 9, 16, 5, 8, "#7fc8e8")           # side windows
    m.box(12, 13, 9, 16, 5, 8, "#7fc8e8")
    m.box(3, 11, 8, 17, 9, 10, "#e85a50")         # roof
    m.box(2, 5, 1, 2, 3, 5, "#fff3b0")            # headlights
    m.box(9, 12, 1, 2, 3, 5, "#fff3b0")
    m.box(2, 5, 24, 25, 3, 5, "#ff5a5a")          # tail lights
    m.box(9, 12, 24, 25, 3, 5, "#ff5a5a")
    for y in (4, 19):
        m.box(0, 2, y, y + 4, 0, 4, "#2a2a33")    # wheels
        m.box(12, 14, y, y + 4, 0, 4, "#2a2a33")
    m.box(2, 12, 2, 24, 1, 2, "#3a3a44")          # underside
    return m


def pine():
    m = Model(18, 18, 30)
    m.cylinder(9, 9, 1.6, 0, 9, "#7a5034")
    m.cone(9, 9, 8.5, 4.5, 6, 13, "#2f7d46")
    m.cone(9, 9, 7.0, 3.0, 12, 20, "#3b9152")
    m.cone(9, 9, 5.0, 1.0, 19, 29, "#4caa60", tip="#fff1a8")
    return m


def crate():
    m = Model(12, 12, 12)
    m.box(0, 12, 0, 12, 0, 12, "#c58a4a")
    m.box(1, 11, 1, 11, 1, 11, "#a86f35")
    for z in (0, 11):
        m.box(0, 12, 0, 12, z, z + 1, "#e0a862")
    for x, y in ((0, 0), (11, 0), (0, 11), (11, 11)):
        m.box(x, x + 1, y, y + 1, 0, 12, "#e0a862")
    m.box(1, 11, 0, 12, 1, 11, "#a86f35")
    m.box(0, 12, 1, 11, 1, 11, "#a86f35")
    for i in range(1, 11):                        # diagonal braces on the four sides
        m.box(i, i + 1, 0, 1, i, i + 1, "#e0a862")
        m.box(i, i + 1, 11, 12, i, i + 1, "#e0a862")
        m.box(0, 1, i, i + 1, i, i + 1, "#e0a862")
        m.box(11, 12, i, i + 1, i, i + 1, "#e0a862")
    return m


def cottage():
    m = Model(24, 22, 26)
    m.box(2, 22, 3, 19, 0, 1, "#8d8d96")          # step and floor
    m.box(3, 21, 4, 18, 1, 13, "#efe2c4")         # walls
    m.box(3, 4, 4, 18, 1, 13, "#c9b48a")
    m.box(20, 21, 4, 18, 1, 13, "#c9b48a")
    m.box(10, 14, 17, 18, 1, 9, "#7a4b2e")        # door, on the near side
    m.box(5, 8, 17, 18, 5, 9, "#6fb6d9")          # windows
    m.box(16, 19, 17, 18, 5, 9, "#6fb6d9")
    m.box(5, 8, 4, 5, 5, 9, "#6fb6d9")
    m.box(16, 19, 4, 5, 5, 9, "#6fb6d9")
    m.box(3, 4, 9, 13, 5, 9, "#6fb6d9")
    m.box(20, 21, 9, 13, 5, 9, "#6fb6d9")
    for z in range(13, 24):                       # gable roof ridged along the depth, overhanging
        inset = z - 13
        x0, x1 = 1 + inset, 23 - inset
        m.box(x0, x1, 2, 20, z, z + 1, "#c4553f")
        if x1 - x0 > 2:                           # the gable ends, cream inside the roof's edge
            m.box(x0 + 1, x1 - 1, 3, 4, z, z + 1, "#efe2c4")
            m.box(x0 + 1, x1 - 1, 18, 19, z, z + 1, "#efe2c4")
    m.box(16, 18, 7, 9, 16, 25, "#8a8a92")        # chimney
    m.box(16, 18, 7, 9, 25, 26, "#5a5a62")
    return m


def stable_id(name):
    return hashlib.md5(("sprite-stack:" + name).encode()).hexdigest()


def save(name, model):
    voxels = model.shade()
    height, depth, width, _ = voxels.shape
    sheet = np.zeros((depth, width * height, 4), dtype=np.uint8)
    for z in range(height):
        sheet[:, z * width:(z + 1) * width] = voxels[z]
    picture = f"{name}.png"
    Image.fromarray(sheet, "RGBA").save(os.path.join(OUT_DIR, picture))
    asset = {
        "format": "mana-sprite-sheet", "version": 1, "id": stable_id(name), "name": name,
        "source": "Tools/Sprites/make_sprite_stacks.py", "frames": [],
        "texture": f"Content/Sprites/Stacks/{picture}", "columns": height, "rows": 1,
        "normalMap": "", "light": "", "pixelsPerUnit": PPU, "pivot": [0.5, 0.5], "animations": [],
    }
    with open(os.path.join(OUT_DIR, f"{name}.manasheet"), "w", newline="\n") as f:
        json.dump(asset, f, indent=2)
        f.write("\n")
    print(f"{name}: {width} x {depth}, {height} slices, id {asset['id']}")


if __name__ == "__main__":
    os.makedirs(OUT_DIR, exist_ok=True)
    for name, build in (("Car", car), ("Pine", pine), ("Crate", crate), ("Cottage", cottage)):
        save(name, build())
