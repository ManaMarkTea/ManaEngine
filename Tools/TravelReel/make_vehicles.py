#!/usr/bin/env python3
"""Models the reel's road vehicles, nose at +Z, wheels on y = 0, in metres: a touring coach and a blue electric sedan
with a black glass roof. Writes Models/*.glb beside it. Needs numpy."""
import json, math, struct
from pathlib import Path

import numpy as np

OUT = Path(__file__).resolve().parent / "Models"
# colour (linear), metallic, roughness, glow
LOOKS = {
    "blue": ((0.10, 0.45, 1.0), 0.0, 0.4, (0.02, 0.13, 0.42)), "white": ((0.9, 0.92, 0.95), 0, 0.4, (0.05, 0.05, 0.06)),
    "stripe": ((0.03, 0.25, 0.8), 0, 0.4, (0, 0.03, 0.12)), "glass": ((0.012, 0.016, 0.025), 0.1, 0.12, None),
    "tyre": ((0.015, 0.015, 0.018), 0, 0.9, None), "rim": ((0.45, 0.47, 0.5), 0.6, 0.4, None),
    "lamp": ((1, 1, 0.95), 0, 0.3, (1.0, 0.95, 0.8)), "tail": ((0.8, 0.02, 0.02), 0, 0.3, (0.9, 0.03, 0.02)),
}


class Model:
    def __init__(self):
        self.faces = {}

    def face(self, look, *points):
        for i in range(1, len(points) - 1):
            self.faces.setdefault(look, []).append([points[0], points[i], points[i + 1]])

    def loft(self, look, stations, ends=(None, None)):
        """Skin over sections along z: [z, [(x, y), ...]], each going round the same way, right side up to the left."""
        rings = [[(x, y, z) for x, y in section] for z, section in stations]
        for a, b in zip(rings, rings[1:]):
            for i in range(len(a)):
                j = (i + 1) % len(a)
                self.face(look, a[i], a[j], b[j], b[i])
        self.face(ends[0] or look, *rings[0][::-1])
        self.face(ends[1] or look, *rings[-1])

    def box(self, look, x, y, z):
        section = [(x[1], y[0]), (x[1], y[1]), (x[0], y[1]), (x[0], y[0])]
        self.loft(look, [(z[0], section), (z[1], section)])

    def wheel(self, x, z, radius, width):
        side = 1 if x > 0 else -1
        for look, r, a, b in (("tyre", radius, x - side * width, x), ("rim", radius * 0.66, x, x + side * 0.02)):
            turn = [(math.cos(t) * r + radius, math.sin(t) * r + z) for t in np.linspace(0, 2 * math.pi, 21)[:-1]]
            near, far = [(a, *p) for p in turn], [(b, *p) for p in turn]
            for i in range(20):
                j = (i + 1) % 20
                self.face(look, near[i], near[j], far[j], far[i])
            self.face(look, *far)
            self.face(look, *near)

    def write(self, path):
        blob, views, accessors, primitives, materials = b"", [], [], [], []
        for look, triangles in self.faces.items():
            p = np.array(triangles, np.float32)
            n = np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0])
            p, n = p[np.linalg.norm(n, axis=1) > 1e-9], n[np.linalg.norm(n, axis=1) > 1e-9]
            n = np.repeat(n / np.linalg.norm(n, axis=1)[:, None], 3, axis=0).astype(np.float32)
            at = []
            for data in (p.reshape(-1, 3), n):
                views.append({"buffer": 0, "byteOffset": len(blob), "byteLength": data.nbytes, "target": 34962})
                accessors.append({"bufferView": len(views) - 1, "componentType": 5126, "count": len(data), "type": "VEC3",
                                  "min": data.min(0).tolist(), "max": data.max(0).tolist()})
                blob += data.tobytes()
                at.append(len(accessors) - 1)
            order = np.arange(len(n), dtype=np.uint32)  # the engine draws nothing for a mesh without indices
            views.append({"buffer": 0, "byteOffset": len(blob), "byteLength": order.nbytes, "target": 34963})
            accessors.append({"bufferView": len(views) - 1, "componentType": 5125, "count": len(order), "type": "SCALAR"})
            blob += order.tobytes()
            colour, metallic, rough, glow = LOOKS[look]
            materials.append({"name": look, "doubleSided": True, "emissiveFactor": list(glow or (0, 0, 0)),
                              "pbrMetallicRoughness": {"baseColorFactor": [*colour, 1], "metallicFactor": metallic, "roughnessFactor": rough}})
            primitives.append({"attributes": {"POSITION": at[0], "NORMAL": at[1]}, "indices": len(accessors) - 1, "material": len(materials) - 1})
        text = json.dumps({"asset": {"version": "2.0"}, "scene": 0, "scenes": [{"nodes": [0]}], "nodes": [{"name": path.stem, "mesh": 0}],
                           "meshes": [{"name": path.stem, "primitives": primitives}], "materials": materials, "accessors": accessors,
                           "bufferViews": views, "buffers": [{"byteLength": len(blob)}]}).encode()
        text += b" " * (-len(text) % 4)
        path.write_bytes(struct.pack("<4sII", b"glTF", 2, 28 + len(text) + len(blob)) + struct.pack("<I4s", len(text), b"JSON") + text
                         + struct.pack("<I4s", len(blob), b"BIN\0") + blob)


def section(half, low, high, shoulder=0.12, top=None):
    """A body section: straight sides, shoulders cut off, narrower at the top when asked."""
    top = half if top is None else top
    return [(half * 0.94, low), (half, low + 0.15), (half, max(low + 0.16, high - shoulder * 1.6)), (top - shoulder, high),
            (-top + shoulder, high), (-half, max(low + 0.16, high - shoulder * 1.6)), (-half, low + 0.15), (-half * 0.94, low)]


def sedan():
    m = Model()
    m.loft("blue", [(z, section(w, 0.2, h)) for z, w, h in (
        (-2.35, 0.74, 0.86), (-2.22, 0.86, 1.02), (-1.7, 0.92, 1.05), (-0.6, 0.925, 0.97), (0.7, 0.925, 0.95),
        (1.3, 0.92, 0.9), (1.95, 0.88, 0.76), (2.25, 0.78, 0.66), (2.36, 0.62, 0.55))])
    # One sweep of dark glass from the windscreen's foot over the roof to the boot.
    m.loft("glass", [(z, [(w, y), (t, h), (-t, h), (-w, y)]) for z, w, t, y, h in (
        (-1.95, 0.70, 0.62, 1.0, 1.06), (-1.2, 0.82, 0.62, 0.95, 1.32), (-0.35, 0.86, 0.62, 0.93, 1.45),
        (0.25, 0.86, 0.61, 0.92, 1.42), (1.25, 0.78, 0.66, 0.88, 0.95))])
    for s in (-1, 1):
        # The blue pillars and rail that frame the side windows.
        for a, b in (((0.64, 1.47, 0.25), (0.69, 0.96, 1.27)), ((0.64, 1.47, 0.25), (0.65, 1.49, -0.35)),
                     ((0.65, 1.49, -0.35), (0.66, 1.35, -1.2)), ((0.66, 1.35, -1.2), (0.68, 1.07, -1.95))):
            m.face("blue", *((s * (x + d), y - d * 0.5, z) for (x, y, z), d in ((a, 0), (a, 0.1), (b, 0.1), (b, 0))))
        for z in (-1.45, 1.43):
            m.wheel(s * 0.94, z, 0.34, 0.25)
        m.box("lamp", sorted((s * 0.5, s * 0.82)), (0.64, 0.71), (1.9, 2.22))
        m.box("tail", sorted((s * 0.42, s * 0.84)), (0.84, 0.95), (-2.3, -2.2))
    return m


def coach():
    m = Model()
    m.loft("white", [(z, section(w, 0.4, h, 0.2)) for z, w, h in ((-6, 1.18, 3.3), (-5.8, 1.27, 3.45), (5.3, 1.27, 3.45), (5.85, 1.2, 3.25), (6.05, 1.12, 2.9))])
    m.box("glass", (-1.3, 1.3), (1.75, 2.8), (-5.5, 5.2))
    for z in np.arange(-3.9, 5, 1.65):
        m.box("white", (-1.31, 1.31), (1.7, 2.85), (z, z + 0.14))
    m.loft("glass", [(5.3, section(1.29, 1.35, 3.1, 0.2)), (5.95, section(1.2, 1.35, 3.0, 0.2)), (6.12, section(1.1, 1.35, 2.8, 0.2))])
    m.box("glass", (-0.95, 0.95), (2.0, 2.9), (-6.03, -5.9))
    m.box("stripe", (-1.29, 1.29), (1.15, 1.5), (-5.8, 5.3))
    # Seen mostly from above: a stripe each side of the roof, its hatches and the air conditioning.
    for s in (-1, 1):
        m.box("stripe", sorted((s * 0.72, s * 0.98)), (3.4, 3.48), (-5.6, 5.1))
        for z in (-3.9, -2.75, 3.7):
            m.wheel(s * 1.29, z, 0.5, 0.35)
        m.box("lamp", sorted((s * 0.65, s * 1.0)), (0.8, 1.05), (5.9, 6.13))
        m.box("tail", sorted((s * 0.85, s * 1.1)), (1.0, 1.6), (-6.05, -5.9))
    m.box("rim", (-0.6, 0.6), (3.4, 3.68), (-3.6, -1.4))
    m.box("glass", (-0.4, 0.4), (3.4, 3.5), (1.6, 2.5))
    return m


if __name__ == "__main__":
    OUT.mkdir(parents=True, exist_ok=True)
    sedan().write(OUT / "Blue Sedan.glb")
    coach().write(OUT / "Touring Coach.glb")
