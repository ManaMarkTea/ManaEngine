"""Synthesizes the story sound effects in Assets/Audio/Stories (sounds.json names them, beside the starter pack's).

    python Tools/Stories/make_sounds.py

Seeded oscillators and filtered noise only -- no recordings -- so they can be remade or tuned here. Mono 48 kHz 16-bit.
"""
import wave
from pathlib import Path

import numpy as np

RATE = 48000
OUT = Path(__file__).resolve().parents[2] / "Assets" / "Audio" / "Stories"
rng = np.random.default_rng(7)


def t(seconds):
    return np.arange(int(RATE * seconds)) / RATE


def envelope(n, attack, release):
    env = np.ones(n)
    a, r = int(RATE * attack), int(RATE * release)
    env[:a] = np.linspace(0, 1, a)
    env[-r:] *= np.linspace(1, 0, r) ** 2
    return env


def lowpass(signal, cutoff):
    # One-pole, run both ways so it does not smear the attack.
    k = np.exp(-2 * np.pi * np.asarray(cutoff) / RATE)
    out = np.empty_like(signal)
    for direction in (1, -1):
        y, src = 0.0, signal[::direction]
        res = np.empty_like(src)
        ks = np.broadcast_to(k, src.shape)[::direction]
        for i, x in enumerate(src):
            y = (1 - ks[i]) * x + ks[i] * y
            res[i] = y
        signal = res[::direction]
    return signal


def sweep(f0, f1, seconds, curve=1.0):
    x = t(seconds) / seconds
    freq = f0 + (f1 - f0) * x ** curve
    return np.sin(2 * np.pi * np.cumsum(freq) / RATE)


def bell(freq, seconds, decay):
    x = t(seconds)
    tone = sum(a * np.sin(2 * np.pi * freq * m * x) for m, a in ((1, 1), (2.76, 0.4), (5.4, 0.2), (8.9, 0.08)))
    return tone * np.exp(-x / decay)


def poof():
    n = len(t(0.45))
    noise = rng.standard_normal(n)
    cutoff = np.linspace(2600, 300, n)
    return lowpass(noise, cutoff) * envelope(n, 0.01, 0.38) * 2.2


def sparkle():
    out = np.zeros(len(t(0.9)))
    for i, f in enumerate((2093, 2637, 3136, 3951, 3520, 4186)):
        start = int(RATE * (0.06 * i + rng.uniform(0, 0.02)))
        b = bell(f, 0.9 - start / RATE, 0.12) * 0.25
        out[start:start + len(b)] += b
    return out


def pop():
    x = t(0.12)
    return sweep(900, 180, 0.12, 0.5) * np.exp(-x / 0.03)


def boing():
    x = t(0.6)
    wobble = 220 + 120 * np.exp(-x / 0.25) * np.sin(2 * np.pi * 11 * x)
    return np.sin(2 * np.pi * np.cumsum(wobble) / RATE) * envelope(len(x), 0.005, 0.3) * 0.7


def ding():
    return bell(1318.5, 1.4, 0.45) * 0.6


def message():
    a, b = bell(1046.5, 0.18, 0.06), bell(1568, 0.5, 0.12)
    out = np.zeros(len(t(0.62)))
    out[:len(a)] += a
    out[int(RATE * 0.11):int(RATE * 0.11) + len(b)] += b
    return out * 0.55


def heartbeat():
    out = np.zeros(len(t(1.0)))
    for start, gain in ((0.0, 1.0), (0.22, 0.7)):
        x = t(0.16)
        thump = np.sin(2 * np.pi * np.cumsum(70 - 30 * x / 0.16) / RATE) * np.exp(-x / 0.05) * gain
        i = int(RATE * start)
        out[i:i + len(thump)] += thump
    return out


def scratch():
    x = t(0.5)
    rate = 1 + 0.8 * np.sin(2 * np.pi * 3.2 * x)
    noise = lowpass(rng.standard_normal(len(x)), 900 + 2400 * np.abs(rate - 1))
    return noise * envelope(len(x), 0.01, 0.1) * 2.0 * (0.5 + 0.5 * np.abs(np.sin(2 * np.pi * 6.4 * x)))


def typing():
    out = np.zeros(len(t(1.2)))
    at = 0.0
    while at < 1.1:
        click = lowpass(rng.standard_normal(len(t(0.025))), 3500) * np.exp(-t(0.025) / 0.006)
        i = int(RATE * at)
        out[i:i + len(click)] += click * rng.uniform(0.6, 1.0) * 1.5
        at += rng.uniform(0.07, 0.16)
    return out


def sad_trombone():
    out = []
    for f, seconds in ((392, 0.35), (370, 0.35), (349, 0.35), (330, 0.9)):
        x = t(seconds)
        vib = f * (1 + 0.012 * np.sin(2 * np.pi * 5.5 * x) * (x > 0.3))
        phase = np.cumsum(vib) / RATE
        tone = sum(np.sin(2 * np.pi * phase * m) / m for m in range(1, 7))
        out.append(lowpass(tone, 1600) * envelope(len(x), 0.03, 0.12))
    return np.concatenate(out) * 0.35


def tada():
    out = np.zeros(len(t(1.3)))
    for start, chord in ((0.0, (523, 659, 784)), (0.16, (523, 659, 784, 1047))):
        i = int(RATE * start)
        x = t(1.3 - start)
        tone = sum(np.sign(np.sin(2 * np.pi * f * x)) * 0.3 + np.sin(2 * np.pi * f * x) for f in chord)
        tone = lowpass(tone, 3000) * np.exp(-x / (0.12 if start == 0 else 0.5)) * 0.18
        out[i:i + len(tone)] += tone
    return out


SOUNDS = {"poof": poof, "sparkle": sparkle, "pop": pop, "boing": boing, "ding": ding, "message": message,
          "heartbeat": heartbeat, "scratch": scratch, "typing": typing, "sad-trombone": sad_trombone, "tada": tada}


def write(name, signal):
    peak = np.max(np.abs(signal)) or 1
    signal = signal / peak * 0.7
    fade = min(len(signal), int(RATE * 0.004))
    signal[:fade] *= np.linspace(0, 1, fade)
    signal[-fade:] *= np.linspace(1, 0, fade)
    with wave.open(str(OUT / f"{name}.wav"), "wb") as out:
        out.setnchannels(1)
        out.setsampwidth(2)
        out.setframerate(RATE)
        out.writeframes((signal * 32767).astype("<i2").tobytes())


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for name, make in SOUNDS.items():
        write(name, make())
        print(f"{name}.wav")


if __name__ == "__main__":
    main()
