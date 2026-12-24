"""Free voice lines on this machine: Chatterbox (Resemble AI, MIT) speaking in a character's voice from a short sample.

    python Tools/Voices/voices.py setup                         # once: a Python environment and the model (~4 GB)
    python Tools/Voices/voices.py speak requests.json out.json  # every request in one run, the model loaded once
    python Tools/Voices/voices.py align requests.json out.json  # word timings for lines already recorded
    python Tools/Voices/voices.py where                         # where the environment and models live

Lives outside the repo, shared by every checkout: %LOCALAPPDATA%/ManaRenderer/Voices on Windows,
~/Library/Application Support/ManaRenderer/Voices on a Mac, ~/.local/share/ManaRenderer/Voices elsewhere,
or MANA_VOICES. Runs on CUDA, Apple's Metal (mps) or the CPU, whichever is there.

A request: {"out": "x.wav", "reference": "voice.wav", "segments": ["Line one.", "Line two."],
"exaggeration": 0.5, "cfgWeight": 0.5, "gap": 0.25, "seed": 1}. Each segment is spoken on its own and joined with
`gap` seconds between, so the result's transcript times are exact; out.json lists them per request, each segment
with its `words` ([start, end, word], seconds in the file) for word-by-word captions. An align request is
{"file": "x.wav", "transcript": [{"start", "end", "text"}]} and gets the same words back.
"""
import json
import os
import platform
import shutil
import subprocess
import sys
import wave
from pathlib import Path

LEAD_IN = 0.15
TAIL = 0.2
# Loudness the lines are brought to (RMS, dBFS), so a mix needs no per-line volume.
TARGET_RMS_DB = -20.0


def home():
    if os.environ.get("MANA_VOICES"):
        return Path(os.environ["MANA_VOICES"])
    if sys.platform == "win32":
        return Path(os.environ["LOCALAPPDATA"]) / "ManaRenderer" / "Voices"
    if sys.platform == "darwin":
        return Path.home() / "Library" / "Application Support" / "ManaRenderer" / "Voices"
    return Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local" / "share")) / "ManaRenderer" / "Voices"


def env_python():
    env = home() / "env"
    if sys.platform == "win32":
        return env / "Scripts" / "python.exe"
    return env / "bin" / "python"


def in_env():
    return Path(sys.prefix).resolve() == (home() / "env").resolve()


def torch_index():
    """PyTorch's wheel index for this machine: CUDA 12.8 for an NVIDIA card (new cards need it), PyPI's own on a Mac."""
    if sys.platform == "darwin":
        return None
    if shutil.which("nvidia-smi"):
        return "https://download.pytorch.org/whl/cu128"
    return "https://download.pytorch.org/whl/cpu"


def setup():
    root = home()
    root.mkdir(parents=True, exist_ok=True)
    python = env_python()
    if not python.exists():
        print(f"Making the voice environment in {root / 'env'}")
        subprocess.run([sys.executable, "-m", "venv", str(root / "env")], check=True)
    pip = [str(python), "-m", "pip", "install", "--upgrade"]
    subprocess.run(pip + ["pip"], check=True)
    torch = pip + ["torch", "torchaudio"]
    if index := torch_index():
        torch += ["--index-url", index]
    subprocess.run(torch, check=True)
    subprocess.run(pip + ["chatterbox-tts"], check=True)
    # The model downloads on first use; fetch it now so the first story is not a surprise.
    subprocess.run([str(python), __file__, "warm"], check=True)
    print("Voices ready.")


def device():
    import torch
    if torch.cuda.is_available():
        return "cuda"
    if torch.backends.mps.is_available():
        return "mps"
    return "cpu"


def load():
    os.environ.setdefault("HF_HOME", str(home() / "models"))
    from chatterbox.tts import ChatterboxTTS
    where = device()
    print(f"Loading Chatterbox on {where}", flush=True)
    return ChatterboxTTS.from_pretrained(device=where)


_recognizer = None


def recognizer():
    """Whisper through transformers (already in the environment): word times on CUDA, Metal or the CPU."""
    global _recognizer
    if _recognizer is None:
        os.environ.setdefault("HF_HOME", str(home() / "models"))
        os.environ.setdefault("HF_HUB_DISABLE_PROGRESS_BARS", "1")
        import torch
        import transformers
        from transformers import pipeline
        transformers.logging.set_verbosity_error()
        transformers.logging.disable_progress_bar()
        where = device()
        _recognizer = pipeline("automatic-speech-recognition", model="openai/whisper-base.en", device=where,
                               torch_dtype=torch.float32)
    return _recognizer


def tokens(text):
    import re
    return [w for w in text.split() if re.search(r"\w", w)]


def plain(word):
    import re
    return re.sub(r"[^a-z0-9]", "", word.lower())


def word_times(samples, rate, text, offset):
    """The script's words, timed by Whisper: the script keeps its spelling, only times come from recognition.
    A word Whisper missed is placed between its neighbours; with nothing heard, words share the span by length."""
    import difflib
    import numpy as np
    script = tokens(text)
    if not script:
        return []
    span = samples.size / rate
    heard = []
    try:
        import librosa
        audio = samples.astype(np.float32)
        if rate != 16000:
            audio = librosa.resample(audio, orig_sr=rate, target_sr=16000)
        result = recognizer()({"raw": audio, "sampling_rate": 16000}, return_timestamps="word")
        for chunk in result.get("chunks", []):
            start, end = chunk["timestamp"]
            if start is None:
                continue
            if end is None:
                end = span
            heard.append((plain(chunk["text"]), float(start), float(end)))
    except Exception as error:  # recognition is a nicety: fall back to even timing rather than fail a render
        print(f"  (word timing fell back to even spacing: {error})", flush=True)
    times = [None] * len(script)
    matcher = difflib.SequenceMatcher(a=[plain(w) for w in script], b=[h[0] for h in heard], autojunk=False)
    for block in matcher.get_matching_blocks():
        for k in range(block.size):
            times[block.a + k] = heard[block.b + k][1:]
    # Fill the gaps: between known neighbours, by character count.
    known = [i for i, t in enumerate(times) if t]
    edges = [(-1, 0.0)] + [(i, None) for i in known] + [(len(script), span)]
    filled = []
    i = 0
    while i < len(script):
        if times[i]:
            filled.append(times[i])
            i += 1
            continue
        j = i
        while j < len(script) and not times[j]:
            j += 1
        left = filled[-1][1] if filled else 0.0
        right = times[j][0] if j < len(script) else span
        weights = [max(1, len(script[k])) for k in range(i, j)]
        total = sum(weights)
        at = left
        for k, weight in zip(range(i, j), weights):
            length = (right - left) * weight / total
            filled.append((at, at + length))
            at += length
        i = j
    return [[round(offset + a, 3), round(offset + max(b, a + 0.05), 3), word] for (a, b), word in zip(filled, script)]


def read_wav(path):
    import numpy as np
    with wave.open(str(path), "rb") as source:
        rate = source.getframerate()
        channels = source.getnchannels()
        width = source.getsampwidth()
        data = source.readframes(source.getnframes())
    if width != 2:
        raise SystemExit(f"{path}: only 16-bit WAVs can be aligned")
    samples = np.frombuffer(data, dtype="<i2").astype(np.float32) / 32768.0
    if channels > 1:
        samples = samples.reshape(-1, channels).mean(axis=1)
    return samples, rate


def align(requests_path, results_path):
    results = []
    for request in json.loads(Path(requests_path).read_text(encoding="utf-8")):
        samples, rate = read_wav(request["file"])
        transcript = []
        for part in request["transcript"]:
            start = max(0.0, float(part["start"]) - 0.05)
            end = min(samples.size / rate, float(part["end"]) + 0.1)
            piece = samples[int(start * rate):int(end * rate)]
            transcript.append({**part, "words": word_times(piece, rate, part["text"], start)})
        print(f"  {Path(request['file']).name}: {sum(len(p['words']) for p in transcript)} words", flush=True)
        results.append({"file": request["file"], "transcript": transcript})
    Path(results_path).write_text(json.dumps(results, indent=1), encoding="utf-8")


def trim(samples, rate):
    """Cuts the silence the model leaves before and after a line, keeping a few milliseconds of air."""
    import numpy as np
    if samples.size == 0:
        return samples
    window = max(1, int(rate * 0.01))
    frames = samples[: samples.size // window * window].reshape(-1, window)
    loud = np.sqrt((frames ** 2).mean(axis=1)) > 10 ** (-45 / 20)
    if not loud.any():
        return samples[:0]
    first = max(0, int(np.argmax(loud)) - 3) * window
    last = min(samples.size, (len(loud) - int(np.argmax(loud[::-1])) + 3) * window)
    return fade(samples[first:last], rate)


def fade(samples, rate, seconds=0.01):
    """Eases a cut segment in and out: a waveform stopped mid-swing against silence is an audible click."""
    import numpy as np
    n = min(int(rate * seconds), samples.size // 2)
    if n > 0:
        ramp = np.linspace(0.0, 1.0, n, dtype=samples.dtype)
        samples = samples.copy()
        samples[:n] *= ramp
        samples[-n:] *= ramp[::-1]
    return samples


def normalise(samples):
    import numpy as np
    rms = float(np.sqrt((samples ** 2).mean())) if samples.size else 0.0
    if rms > 0:
        samples = samples * (10 ** (TARGET_RMS_DB / 20) / rms)
    peak = float(np.abs(samples).max()) if samples.size else 0.0
    if peak > 0.97:
        samples = samples * (0.97 / peak)
    return samples


def write_wav(path, samples, rate):
    import numpy as np
    path.parent.mkdir(parents=True, exist_ok=True)
    data = (np.clip(samples, -1.0, 1.0) * 32767).astype("<i2").tobytes()
    with wave.open(str(path), "wb") as out:
        out.setnchannels(1)
        out.setsampwidth(2)
        out.setframerate(rate)
        out.writeframes(data)


def speak(requests_path, results_path):
    import numpy as np
    import torch
    requests = json.loads(Path(requests_path).read_text(encoding="utf-8"))
    model = load()
    rate = model.sr
    results = []
    for request in requests:
        if seed := request.get("seed"):
            torch.manual_seed(int(seed))
        reference = request.get("reference")
        if reference and not Path(reference).exists():
            raise SystemExit(f"No reference sample at {reference}")
        gap = float(request.get("gap", 0.25))
        pieces = [np.zeros(int(rate * LEAD_IN), dtype=np.float32)]
        transcript = []
        at = LEAD_IN
        for index, text in enumerate(request["segments"]):
            if index > 0:
                pieces.append(np.zeros(int(rate * gap), dtype=np.float32))
                at += gap
            wav = model.generate(text, audio_prompt_path=reference,
                                 exaggeration=float(request.get("exaggeration", 0.5)),
                                 cfg_weight=float(request.get("cfgWeight", 0.5)))
            spoken = trim(wav.squeeze(0).detach().cpu().numpy().astype(np.float32), rate)
            pieces.append(spoken)
            length = spoken.size / rate
            words = word_times(spoken, rate, text, at)
            transcript.append({"start": round(at, 3), "end": round(at + length, 3), "text": text, "words": words})
            at += length
        pieces.append(np.zeros(int(rate * TAIL), dtype=np.float32))
        samples = normalise(np.concatenate(pieces))
        write_wav(Path(request["out"]), samples, rate)
        seconds = round(samples.size / rate, 3)
        print(f"  {Path(request['out']).name}: {seconds:.2f} s", flush=True)
        results.append({"out": request["out"], "seconds": seconds, "transcript": transcript})
    Path(results_path).write_text(json.dumps(results, indent=1), encoding="utf-8")


def main():
    command = sys.argv[1] if len(sys.argv) > 1 else "where"
    if command == "where":
        print(f"home   {home()}\npython {env_python()} ({'ready' if env_python().exists() else 'run setup'})")
        return
    if command == "setup":
        setup()
        return
    # The rest needs the environment's packages: run there.
    if not in_env():
        if not env_python().exists():
            raise SystemExit(f"No voice environment yet: python {Path(__file__).as_posix()} setup")
        sys.exit(subprocess.run([str(env_python()), __file__, *sys.argv[1:]]).returncode)
    if command == "warm":
        load()
    elif command == "speak" and len(sys.argv) == 4:
        speak(sys.argv[2], sys.argv[3])
    elif command == "align" and len(sys.argv) == 4:
        align(sys.argv[2], sys.argv[3])
    else:
        raise SystemExit(__doc__)


if __name__ == "__main__":
    main()
