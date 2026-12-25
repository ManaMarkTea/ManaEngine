// Writes what pixelfx itself draws, as references for the C# port (ManaPixelFx): for every frame of one run at the
// effect's fps -- as its sheet renderer plays it, light eased off the edges -- a hash of the colour buffer and of the
// light buffer, and a coarse look at each ("looks": lit pixels, channel totals and a 4 x 4 grid of where they are).
// PixelFxParityChecks plays the port the same way and compares, frame by frame: the hashes first, then -- as V8 and
// .NET round sin, cos and exp differently from one platform to the next, and a last bit can move a pixel frames
// later -- the looks, within a small tolerance.
//
//   node Tools/PixelFx/parity.mjs fire/torch fire/campfire      (or a category: fire)
//
// Options: --pixelfx DIR (a pixelfx checkout; default ../References/pixelfx, then ../pixelfx, or PIXELFX).
// Writes ManaTests/Data/PixelFx/<category>/<name>.json. Run it for every effect ported, and again when one changes.

import { existsSync, mkdirSync, writeFileSync } from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const REPO = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..");
const args = process.argv.slice(2), flags = {}, ids = [];
for (let i = 0; i < args.length; i++) {
  if (args[i].startsWith("--")) {
    flags[args[i].slice(2)] = args[i + 1];
    i++;
  } else {
    ids.push(args[i]);
  }
}
if (ids.length === 0) {
  console.error("usage: node Tools/PixelFx/parity.mjs <id|category|pattern>... [--pixelfx DIR]");
  process.exit(2);
}
const besideRepo = [join(REPO, "..", "References", "pixelfx"), join(REPO, "..", "pixelfx")].find(dir => existsSync(dir));
const pixelfx = resolve(flags.pixelfx ?? process.env.PIXELFX ?? besideRepo ?? join(REPO, "..", "References", "pixelfx"));
if (!existsSync(join(pixelfx, "tools", "lib", "fxlib.mjs"))) {
  console.error(`no pixelfx checkout at ${pixelfx}: git clone https://github.com/patch-gg/pixelfx into ../References/pixelfx, or pass --pixelfx`);
  process.exit(2);
}
const { resolveIds, loadEffect, renderFrames } = await import(pathToFileURL(join(pixelfx, "tools", "lib", "fxlib.mjs")).href);

// 32-bit FNV-1a over a buffer's bytes, as hex: the C# side hashes its buffers the same way.
function fnv(words) {
  const bytes = new Uint8Array(words.buffer, words.byteOffset, words.byteLength);
  let h = 0x811c9dc5;
  for (let i = 0; i < bytes.length; i++) {
    h ^= bytes[i];
    h = Math.imul(h, 0x01000193) >>> 0;
  }
  return h.toString(16).padStart(8, "0");
}

// A frame's look, for comparing within a tolerance: for the colour and the light buffer, the pixels with anything in
// them and each channel's total, then where the colour's pixels are, as counts in a 4 x 4 grid.
function look(raw, light, w, h) {
  const out = [];
  for (const words of [raw, light]) {
    let count = 0, r = 0, g = 0, b = 0, a = 0;
    for (let i = 0; i < words.length; i++) {
      const v = words[i] >>> 0;
      if (v === 0) continue;
      count++;
      r += v & 255; g += (v >>> 8) & 255; b += (v >>> 16) & 255; a += v >>> 24;
    }
    out.push(count, r, g, b, a);
  }
  const grid = new Array(16).fill(0);
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      if ((raw[y * w + x] >>> 24) !== 0) grid[Math.min(3, (y * 4 / h) | 0) * 4 + Math.min(3, (x * 4 / w) | 0)]++;
    }
  }
  return out.concat(grid);
}

let failed = 0;
for (const id of resolveIds(ids)) {
  try {
    const fx = await loadEffect(id, join(pixelfx, "src", "fx"));
    const r = renderFrames(fx, { bg: "none" });
    const out = join(REPO, "ManaTests", "Data", "PixelFx", ...id.split("/")) + ".json";
    mkdirSync(dirname(out), { recursive: true });
    const frames = r.frames.map((f) => `${fnv(f.raw)} ${fnv(f.light)}`);
    const looks = r.frames.map((f) => look(f.raw, f.light, r.w, r.h).join(" "));
    writeFileSync(out, JSON.stringify({ id, fps: r.fps, size: [r.w, r.h], frames, looks }, null, 1) + "\n");
    console.log(`${id}  ${frames.length} frames  ->  ${relative(REPO, out)}`);
  } catch (e) {
    failed++;
    console.error(`${id}  FAILED: ${e.stack ?? e}`);
  }
}
process.exit(failed ? 1 : 0);
