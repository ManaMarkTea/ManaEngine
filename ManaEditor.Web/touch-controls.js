// On-screen controls drawn as a gamepad (letters, never words), in the scheme the level's game modes ask for
// (ManaTouchControls):
//   stick   left stick W/A/S/D, a pad to drag-look, A jump, B run, Y camera -- a character walking about
//   swipe   nothing on screen; a swipe taps that arrow key, a tap is a click -- a runner
//   pointer nothing on screen; a finger is the mouse, a pinch the wheel -- menus and boards
//   twin    a stick to move, a stick that aims and fires, A/B/X/Y and RT for the mode's keys -- a twin-stick shooter
//   drive   steer left/right, RT gas, LT brake, A handbrake, Y reset -- a car
//   fingers nothing on screen; every finger and the tilt go to the mode, which draws its own controls; a tap clicks
// X is a mode's context button when it offers one ("Get in" for E): it pulses while offered.
// Pointer capture keeps independent fingers on movement, look and action buttons.
const SWIPE_DISTANCE = 26;
const PINCH_PIXELS_PER_NOTCH = 40;

// A press shorter than a frame is one that game code reading held keys and buttons never sees.
const MINIMUM_HOLD_MS = 60;

// What each pad button presses in each scheme; a missing one is hidden.
const PAD = {
    stick: {a: 'Space', b: 'ShiftLeft', y: 'KeyC'},
    drive: {a: 'Space', y: 'KeyR', rt: 'KeyW', lt: 'KeyS'},
    twin: {a: 'Space', b: 'ShiftLeft', x: 'KeyE', y: 'KeyT', rt: 'Enter'},
};

export function installTouchControls(graphics, openMenu, game) {
    const enabled = new URLSearchParams(location.search).get('rendering') === 'mobile' ||
        (navigator.maxTouchPoints > 0 && matchMedia('(pointer: coarse)').matches);
    if (!enabled) return () => {};
    game?.UseTouchScreen?.();
    const root = document.getElementById('manaTouch');
    const canvas = document.getElementById('manaCanvas');
    const move = document.getElementById('manaMove');
    const knob = document.getElementById('manaMoveKnob');
    const look = document.getElementById('manaLook');
    const aim = document.getElementById('manaAim');
    const aimKnob = document.getElementById('manaAimKnob');
    const rotate = document.getElementById('manaRotate');
    // Safari's long-press menu and text selection compete with held game inputs.
    for (const surface of [root, canvas]) {
        for (const name of ['contextmenu', 'selectstart', 'dragstart']) {
            surface.addEventListener(name, event => event.preventDefault());
        }
    }
    const keys = new Set();
    const pointers = new Map();
    let ready = false;
    let scheme = 'stick';
    const key = (code, down) => {
        if (keys.has(code) === down) return;
        if (down) { keys.add(code); graphics.OnKeyDown(code, false); }
        else { keys.delete(code); graphics.OnKeyUp(code); }
    };
    const tapKey = code => {
        key(code, true);
        setTimeout(() => key(code, false), MINIMUM_HOLD_MS);
    };
    const release = id => {
        const pointer = pointers.get(id);
        if (!pointer) { return; }
        pointers.delete(id);
        if (pointer.kind === 'move') {
            for (const code of ['KeyW','KeyA','KeyS','KeyD']) { key(code, false); }
            knob.style.transform = '';
        } else if (pointer.kind === 'look') { graphics.OnMouseUp(2); }
        else if (pointer.kind === 'aim') { game?.SetTouchAim(0, 0); aimKnob.style.transform = ''; }
        else {
            const held = performance.now() - pointer.since;
            setTimeout(() => key(pointer.code, false), Math.max(0, MINIMUM_HOLD_MS - held));
        }
        if (pointer.element.hasPointerCapture(id)) { pointer.element.releasePointerCapture(id); }
    };

    // ----- the canvas: a finger as the mouse, a pinch as the wheel, or a swipe as an arrow key -----------------
    const fingers = new Map();
    let mouseDownAt = -1;
    const canvasPoint = event => {
        const rect = canvas.getBoundingClientRect();
        return [event.clientX - rect.left, event.clientY - rect.top];
    };
    const mouseUp = () => {
        if (mouseDownAt < 0) { return; }
        const held = performance.now() - mouseDownAt;
        mouseDownAt = -1;
        setTimeout(() => graphics.OnMouseUp(0), Math.max(0, MINIMUM_HOLD_MS - held));
    };
    const pinchWidth = () => {
        const [a, b] = [...fingers.values()];
        return Math.hypot(a.x - b.x, a.y - b.y);
    };
    const share = event => {
        const rect = canvas.getBoundingClientRect();
        return [(event.clientX - rect.left) / Math.max(1, rect.width), (event.clientY - rect.top) / Math.max(1, rect.height)];
    };
    const canvasReset = () => {
        if (scheme === 'fingers') { game?.TouchClear?.(); }
        fingers.clear();
        mouseUp();
    };
    // Tilt for modes that steer by it; Safari asks once, from inside a touch.
    let tiltAsked = false;
    const listenTilt = () => {
        window.addEventListener('deviceorientation', event => {
            if (event.beta === null || event.gamma === null) { return; }
            const turn = (screen.orientation?.angle ?? window.orientation ?? 0) | 0;
            game?.SetTilt?.(event.beta, event.gamma, turn);
        });
    };
    const askTilt = () => {
        if (tiltAsked) { return; }
        tiltAsked = true;
        if (typeof DeviceOrientationEvent !== 'undefined' && typeof DeviceOrientationEvent.requestPermission === 'function') {
            DeviceOrientationEvent.requestPermission().then(state => { if (state === 'granted') { listenTilt(); } }).catch(() => {});
        } else {
            listenTilt();
        }
    };
    // Otherwise the browser follows a touch with mouse events of its own, and each tap lands twice.
    canvas.addEventListener('touchstart', event => {
        if (ready && scheme !== 'stick') { event.preventDefault(); }
    }, {passive:false});
    canvas.addEventListener('pointerdown', event => {
        if (!ready || globalThis.ManaMenuOpen || event.pointerType === 'mouse' || scheme === 'stick' || scheme === 'twin') return;
        event.preventDefault();
        canvas.setPointerCapture(event.pointerId);
        const finger = {x:event.clientX, y:event.clientY, startX:event.clientX, startY:event.clientY, swiped:false};
        fingers.set(event.pointerId, finger);
        if (scheme === 'swipe') { return; }
        if (scheme === 'fingers') {
            askTilt();
            graphics.OnMouseMove(...canvasPoint(event));
            game?.TouchFinger?.(0, event.pointerId, ...share(event), canvas.clientWidth / Math.max(1, canvas.clientHeight));
            return;
        }
        if (fingers.size === 1) {
            graphics.OnMouseMove(...canvasPoint(event));
            graphics.OnMouseDown(0);
            mouseDownAt = performance.now();
        } else if (fingers.size === 2) {
            // Two fingers are a zoom, never a click at wherever the first came down.
            mouseUp();
            finger.pinch = pinchWidth();
        }
    });
    canvas.addEventListener('pointermove', event => {
        const finger = fingers.get(event.pointerId);
        if (!finger) { return; }
        event.preventDefault();
        finger.x = event.clientX;
        finger.y = event.clientY;
        if (scheme === 'fingers') {
            if (Math.hypot(finger.x - finger.startX, finger.y - finger.startY) > 10) { finger.swiped = true; }
            game?.TouchFinger?.(1, event.pointerId, ...share(event), canvas.clientWidth / Math.max(1, canvas.clientHeight));
        } else if (scheme === 'swipe') {
            const dx = finger.x - finger.startX;
            const dy = finger.y - finger.startY;
            if (!finger.swiped && Math.hypot(dx, dy) > SWIPE_DISTANCE) {
                finger.swiped = true;
                if (Math.abs(dx) > Math.abs(dy)) { tapKey(dx < 0 ? 'ArrowLeft' : 'ArrowRight'); }
                else { tapKey(dy < 0 ? 'ArrowUp' : 'ArrowDown'); }
            }
        } else if (fingers.size === 1) {
            graphics.OnMouseMove(...canvasPoint(event));
        } else if (fingers.size === 2) {
            const holder = [...fingers.values()].find(f => f.pinch !== undefined);
            if (holder) {
                const width = pinchWidth();
                graphics.OnMouseWheel(0, (width - holder.pinch) / PINCH_PIXELS_PER_NOTCH);
                holder.pinch = width;
            }
        }
    });
    const canvasEnd = event => {
        const finger = fingers.get(event.pointerId);
        if (!finger) { return; }
        fingers.delete(event.pointerId);
        if (scheme === 'fingers') {
            game?.TouchFinger?.(2, event.pointerId, 0, 0, 0);
        }
        if (scheme === 'swipe' || scheme === 'fingers') {
            // A touch that never became a swipe is a tap: the Play Again and the menus still want clicking.
            if (!finger.swiped && event.type === 'pointerup') {
                graphics.OnMouseMove(...canvasPoint(event));
                graphics.OnMouseDown(0);
                mouseDownAt = performance.now();
                mouseUp();
            }
        } else if (fingers.size === 0) {
            mouseUp();
        }
    };
    canvas.addEventListener('pointerup', canvasEnd);
    canvas.addEventListener('pointercancel', canvasEnd);

    const reset = () => {
        for (const id of [...pointers.keys()]) { release(id); }
        for (const code of [...keys]) { key(code, false); }
        canvasReset();
    };
    // Safari can lose a captured pointer's end event. Touch identifiers provide a second release path.
    document.addEventListener('touchstart', event => {
        for (const touch of event.changedTouches) {
            const match = [...pointers.values()].find(p => p.touchId === undefined &&
                Math.hypot(p.x - touch.clientX, p.y - touch.clientY) < 20);
            if (match) { match.touchId = touch.identifier; }
        }
    }, {passive:true, capture:true});
    document.addEventListener('touchend', event => {
        const active = new Set([...event.touches].map(t => t.identifier));
        for (const [id, pointer] of [...pointers]) {
            if (active.size === 0 || (pointer.touchId !== undefined && !active.has(pointer.touchId))) {
                release(id);
            }
        }
        if (active.size === 0) { canvasReset(); }
    }, {passive:true, capture:true});
    document.addEventListener('touchcancel', reset, {passive:true, capture:true});
    for (const name of ['pointerup', 'pointercancel']) {
        document.addEventListener(name, event => release(event.pointerId), true);
    }
    const stickAt = (event, element) => {
        const rect = element.getBoundingClientRect();
        const radius = rect.width * 0.35;
        let x = (event.clientX - rect.left - rect.width / 2) / radius;
        let y = (event.clientY - rect.top - rect.height / 2) / radius;
        const length = Math.hypot(x, y);
        if (length > 1) { x /= length; y /= length; }
        return {x, y, radius};
    };
    const updateMove = event => {
        const {x, y, radius} = stickAt(event, move);
        knob.style.transform = `translate(${x * radius}px, ${y * radius}px)`;
        key('KeyA', x < -0.25); key('KeyD', x > 0.25);
        key('KeyW', y < -0.25); key('KeyS', y > 0.25);
    };
    const updateAim = event => {
        const {x, y, radius} = stickAt(event, aim);
        aimKnob.style.transform = `translate(${x * radius}px, ${y * radius}px)`;
        game?.SetTouchAim(x, y);
    };
    const bind = (element, kind, code) => {
        element.addEventListener('pointerdown', event => {
            if (!ready || globalThis.ManaMenuOpen || event.pointerType === 'mouse') return;
            for (const [id, pointer] of [...pointers]) {
                if (pointer.element === element) { release(id); }
            }
            event.preventDefault();
            element.setPointerCapture(event.pointerId);
            // Read at the press: the context button's key changes with the game.
            const pressed = element.dataset.key || code;
            pointers.set(event.pointerId, {element, kind, code: pressed, x:event.clientX, y:event.clientY, since:performance.now()});
            if (kind === 'move') updateMove(event);
            else if (kind === 'aim') updateAim(event);
            else if (kind === 'look') {
                const rect = canvas.getBoundingClientRect();
                graphics.OnMouseMove(event.clientX - rect.left, event.clientY - rect.top);
                graphics.OnMouseDown(2);
            } else key(pressed, true);
        });
        element.addEventListener('pointermove', event => {
            const pointer = pointers.get(event.pointerId);
            if (!pointer) return;
            if (event.buttons === 0) { release(event.pointerId); return; }
            event.preventDefault();
            if (kind === 'move') updateMove(event);
            else if (kind === 'aim') updateAim(event);
            else if (kind === 'look') {
                graphics.OnMouseDelta(event.clientX - pointer.x, event.clientY - pointer.y);
                pointer.x = event.clientX; pointer.y = event.clientY;
            }
        });
        const end = event => release(event.pointerId);
        for (const name of ['pointerup','pointercancel','lostpointercapture']) element.addEventListener(name, end);
    };
    bind(move, 'move'); bind(look, 'look'); bind(aim, 'aim');
    for (const button of document.querySelectorAll('#manaDriveSteer button')) {
        bind(button, 'key', button.dataset.key);
    }
    const padButtons = [...document.querySelectorAll('#manaPad button, #manaShoulders button')];
    for (const button of padButtons) {
        bind(button, 'key', '');
    }
    document.getElementById('manaTouchMenu').addEventListener('click', () => {
        reset();
        // A mode with a pause of its own has its own way out; Escape is how it is asked.
        if (game?.ModeHandlesEscape()) { tapKey('Escape'); }
        else { openMenu(); }
    });
    document.addEventListener('mana-pause', () => { reset(); root.hidden = Boolean(globalThis.ManaMenuOpen); });
    document.addEventListener('visibilitychange', () => { if (document.hidden) reset(); });
    window.addEventListener('blur', reset);
    window.addEventListener('resize', reset);
    window.addEventListener('pagehide', reset);
    window.addEventListener('pageshow', reset);

    // A game can change scheme as it goes: Contour's menus want a finger, its flying wants sticks.
    const follow = () => {
        const wanted = game?.TouchControls() ?? 'stick';
        if (wanted !== scheme) {
            reset();
            scheme = wanted;
        }
        root.dataset.scheme = scheme;
        // The pad's schemes get a bar under the game; the canvas ends above it (index.html).
        if (PAD[scheme]) { document.body.dataset.pad = scheme; }
        else { delete document.body.dataset.pad; }
        const [label, action] = (game?.TouchAction?.() ?? '').split('|');
        for (const button of padButtons) {
            const name = button.dataset.pad;
            let code = PAD[scheme]?.[name] ?? '';
            const offered = name === 'x' && Boolean(action);
            if (offered) { code = action; }
            button.classList.toggle('pad-offer', offered);
            button.setAttribute('aria-label', offered ? label : name.toUpperCase());
            if (!code && !button.hidden) {
                for (const [id, p] of [...pointers]) { if (p.element === button) release(id); }
            }
            button.hidden = !code;
            button.dataset.key = code;
        }
        rotate.hidden = !(game?.PrefersLandscape() && innerHeight > innerWidth);
    };
    return () => {
        ready = true;
        root.hidden = false;
        document.getElementById('manaHint').hidden = true;
        document.body.classList.add('mana-touch-play');
        follow();
        setInterval(follow, 150);
    };
}
