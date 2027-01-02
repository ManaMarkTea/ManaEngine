import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { runInNewContext } from 'node:vm';

const source = (await readFile(new URL('../../ManaGraphics/Native/mana_interop.js', import.meta.url), 'utf8'))
    .replaceAll('export function ', 'function ');

function browser({ touch = 1, coarse = true, override = '' } = {}) {
    let nextFrame, resize, now = 0;
    const sizes = [];
    const fpsLabel = { hidden: true, textContent: '' };
    const canvas = { clientWidth: 402, clientHeight: 874 };
    const context = {
        URLSearchParams, performance: { now: () => now },
        navigator: { maxTouchPoints: touch }, location: { search: override },
        window: { devicePixelRatio: 3, matchMedia: () => ({ matches: coarse, addEventListener() {} }) },
        document: { hidden: false, querySelector: () => canvas, getElementById: () => fpsLabel },
        ResizeObserver: class { constructor(callback) { resize = callback; } observe() {} },
        requestAnimationFrame: callback => { nextFrame = callback; },
        ManaExports: { ManaGraphics: { Code: { Graphics: { Browser: { ManaBrowserInterop: {
            OnFrame() {}, OnResize: (...args) => sizes.push(args)
        } } } } } }
    };
    runInNewContext(source + '\nglobalThis.api = { selectCanvas, observeResize, startRenderLoop, isMobileRendering, isResolutionChosen, nameGpu, getDevicePixelRatio, getGpuParticleBudget };', context);
    const api = context.api;
    api.selectCanvas('#canvas'); api.observeResize(); api.startRenderLoop();
    resize([{ contentRect: { width: 402, height: 874 }, devicePixelContentBoxSize: [{ inlineSize: 1206, blockSize: 2622 }] }]);
    return { api, context, sizes, canvas, resize, fpsLabel, frames(count, milliseconds) {
        for (let i = 0; i < count; i++) { now += milliseconds; nextFrame(now); }
    } };
}

const mobile = browser();
assert.equal(mobile.api.isMobileRendering(), true);
assert.deepEqual(mobile.sizes[0], [402, 874, 1206, 2622, 0.5], 'a phone keeps every pixel for the UI and draws the scene at 1.5x');
assert.equal(mobile.api.getGpuParticleBudget(), 20000);
mobile.frames(100, 50);
const reduced = mobile.api.getGpuParticleBudget();
assert.ok(reduced < 20000, 'sustained slow frames reduce the budget');
mobile.context.document.hidden = true;
mobile.frames(100, 100);
assert.equal(mobile.api.getGpuParticleBudget(), reduced, 'background tabs do not lower quality');
mobile.context.document.hidden = false;
mobile.context.ManaMenuOpen = true;
mobile.frames(100, 16);
assert.equal(mobile.api.getGpuParticleBudget(), reduced, 'pause menus cannot inflate quality');
mobile.context.ManaMenuOpen = false;
mobile.frames(400, 16);
assert.ok(mobile.api.getGpuParticleBudget() > reduced, 'sustained headroom recovers quality slowly');
mobile.frames(3000, 100);
assert.equal(mobile.api.getGpuParticleBudget(), 1000, 'slow device has a bounded minimum');
mobile.frames(50000, 16);
assert.equal(mobile.api.getGpuParticleBudget(), 100000, 'recovery respects the mobile ceiling');
for (const options of [{ touch: 0, coarse: false }, { touch: 10, coarse: false }, { override: '?rendering=desktop' }]) {
    const desktop = browser(options);
    assert.equal(desktop.api.isMobileRendering(), false);
    assert.equal(desktop.api.getDevicePixelRatio(), 3);
    assert.deepEqual(desktop.sizes[0], [402, 874, 1206, 2622, 1]);
    desktop.frames(100, 100);
    assert.equal(desktop.api.getGpuParticleBudget(), -1);
}
assert.equal(browser({ touch: 0, coarse: false, override: '?rendering=mobile' }).api.isMobileRendering(), true);
const zoom = browser({ touch: 0, coarse: false });
zoom.resize([{ contentRect: { width: 201, height: 437 }, devicePixelContentBoxSize: [{ inlineSize: 1206, blockSize: 2622 }] }]);
assert.deepEqual(zoom.sizes.at(-1), [201, 437, 1206, 2622, 1], 'logical resize is reported even when physical dimensions stay unchanged');
const budget = browser({ touch: 0, coarse: false, override: '?resolution=720' });
assert.deepEqual(budget.sizes[0].slice(0, 4), [402, 874, 1206, 2622], 'a pixel budget leaves the canvas whole');
assert.ok(Math.abs(1206 * 2622 * budget.sizes[0][4] ** 2 - 1280 * 720) < 1, 'and is what the scene is drawn with');
assert.equal(budget.api.isResolutionChosen(), true);
// WebGL's fuller name is taken for the same maker's card only.
zoom.context.CustomEvent = class {};
zoom.context.window.dispatchEvent = () => {};
zoom.context.document.createElement = () => ({ getContext: () => ({ getExtension: () => null, getParameter: () => 'AMD Radeon Vega 8 Graphics' }) });
assert.equal(zoom.api.nameGpu('amd gcn-5', 'amd'), 'amd gcn-5: AMD Radeon Vega 8 Graphics');
assert.equal(zoom.api.nameGpu('nvidia lovelace', 'nvidia'), 'nvidia lovelace');
const fps = browser();
fps.frames(20, 50);
assert.equal(fps.fpsLabel.textContent, '20.0 FPS', 'FPS measures delivered render frames');
fps.context.ManaMenuOpen = true;
fps.frames(20, 50);
assert.equal(fps.fpsLabel.textContent, 'Paused');
fps.context.ManaMenuOpen = false;
fps.frames(10, 100);
assert.equal(fps.fpsLabel.textContent, '10.0 FPS', 'resume starts a fresh averaging window');
fps.context.document.hidden = true;
fps.frames(10, 100);
assert.equal(fps.fpsLabel.hidden, true, 'background throttling is excluded');
console.log('Mobile rendering checks passed.');
