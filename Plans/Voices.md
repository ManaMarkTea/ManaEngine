# Local voices

Goal: character voice lines made free on this machine, Mac and PC, instead of a paid service (Brindle Bay's first
reels spent the budget on OpenAI VoiceCaster clips). Stories keep the same `dialogue` shape (`file`, `transcript`,
`seconds`), so whatever makes the WAV can change without touching a story.

## 1. Python, Chatterbox -- first pass (done, 2026-12-24)

- `Tools/Voices/voices.py`: `setup` (a venv plus PyTorch -- CUDA 12.8 on an NVIDIA card, PyPI's on a Mac for Metal,
  CPU otherwise -- and `chatterbox-tts`, MIT, ~4 GB with the model), `speak requests.json out.json`, `where`.
  Lives outside the repo: `%LOCALAPPDATA%/ManaRenderer/Voices`, `~/Library/Application Support/ManaRenderer/Voices`,
  or `MANA_VOICES` (the folder name moves to ManaEngine with the rename, step 4).
- Each transcript segment is spoken on its own, silence trimmed, joined with a gap, levelled to -20 dBFS RMS, so the
  transcript times written back are exact and the mix needs no per-line volume.
- A character speaks like its sample: `voice.reference` in its profile (relative to the game's Content), else
  `Audio/<Name>.wav`; `voice.exaggeration` (0.5 natural) sets the emotion, `dialogue.exaggeration` per line.
  `voice.openAiVoiceCasterId` is optional now.
- Brindle Bay: `--reel --local-voices "<story>" [--force]` records every line without a recording (never overwrites
  the paid clips without `--force`) and writes the timings into the story; `--reel --local-voice <id> "text"` auditions
  into `Artifacts/Scratch/Voices/`. RTX 5070 Ti: ~40 s for the first line (model load), a few seconds a line after.

Open:
- [ ] First run on the Mac (Metal): check `setup` and the speed; Chatterbox falls back to CPU if mps is missing.
- [ ] Listen to a whole story re-voiced locally (Trail Mix with `--force` into a copy) against the paid takes.
- [ ] Better reference samples: 10-20 s of clean speech per character works best; the audition clips are short.
- [ ] Chatterbox Turbo (`tts_turbo.py`) is faster and takes `[laugh]`-style tags but needs a >5 s sample and has no
      exaggeration; try it for crowd lines.
- [ ] `--local-voices` rewrites the whole story with System.Text.Json's indenting (inline arrays like positions
      expand: a 480-line diff for one line); patch only the changed dialogue blocks instead.
- [x] `--character <id>` limits a run to one character (Mark's line redone in Mark's own voice, 2026-12-24).
- [ ] Every Chatterbox file carries Resemble's inaudible Perth watermark -- fine, but note it in Credits.txt.

### Recording a reference sample

Only voices of people who agreed to it. A quiet room, the phone a hand's width away, no music or echo; m4a is fine
(convert to a 24 kHz mono WAV in the game's `Audio/`). Read as if talking to a friend -- Chatterbox copies the
delivery too, so a careful reading voice gives careful, flat lines -- and add 5-10 s of free talk at the end. Either
passage covers nearly every English sound:

- **Rainbow Passage** (public domain, ~25 s): "When the sunlight strikes raindrops in the air, they act as a prism
  and form a rainbow. The rainbow is a division of white light into many beautiful colors. These take the shape of a
  long round arch, with its path high above, and its two ends apparently beyond the horizon. There is, according to
  legend, a boiling pot of gold at one end. People look, but no one ever finds it. When a man looks for something
  beyond his reach, his friends say he is looking for the pot of gold at the end of the rainbow."
- **Please call Stella** (Speech Accent Archive, ~15 s): "Please call Stella. Ask her to bring these things with her
  from the store: six spoons of fresh snow peas, five thick slabs of blue cheese, and maybe a snack for her brother
  Bob. We also need a small plastic snake and a big toy frog for the kids. She can go meet us Wednesday at the train
  station."

## 2. Kokoro in C# (ONNX Runtime) -- voices live in the engine

- Kokoro-82M (Apache 2.0) has ready ONNX exports; run it with `Microsoft.ML.OnnxRuntime` (DirectML on Windows, CoreML
  on Mac, CPU anywhere) in a `ManaVoice` service in ManaCore/Mana, so the editor's Characters panel can audition and
  a game can speak at runtime.
- The hard part is text to phonemes: espeak-ng as a native library per platform (as ufbx is), or a small C# G2P with a
  pronunciation dictionary (CMUdict) for English.
- Stock voices only (no cloning); good for narration and extras.
- The browser too (Ani's pointer): ONNX Runtime Web's WebGPU execution provider
  (https://onnxruntime.ai/docs/tutorials/web/ep-webgpu.html; `onnxruntime-web/webgpu`, `executionProviders: ['webgpu']`)
  runs the same .onnx on the player's GPU. Desktop and phones call native ONNX Runtime from C#; the web build calls
  ORT Web through a JS module like `asset-downloads.js` (JSImport), handing it text/phoneme ids and taking PCM back.
  One model file for every platform. Kokoro (82M) fits a tab; Chatterbox's 0.5B T3 is a big download for the
  browser's 2 GB heap, so the browser starts with Kokoro.

## 3. Chatterbox in C# (done, 2026-12-25)

- `ManaVoices` (desktop only; referenced by ManaEditor): onnx-community/chatterbox-ONNX (MIT) through
  `Microsoft.ML.OnnxRuntime` (MIT) -- speech encoder (voice from a sample, cached per file), embed tokens, the 0.5B
  Llama with a key/value cache (repetition penalty 1.2, temperature 0.8, min-p 0.05, a seed), conditional decoder to
  24 kHz. `ChatterboxTokenizer` is tokenizer.json's BPE plus Chatterbox's punctuation clean-up; `ManaWave` reads,
  resamples and writes WAVs (an INFO comment marks them synthetic: the ONNX export has no Perth watermark).
- `ManaEditor --speak requests.json results.json [--voice-model language_model_q4]` takes voices.py's requests and
  writes its results (`ManaVoiceLines`: lead-in, gap, trim, -20 dBFS), downloading the model (~3.3 GB) into the
  Voices home's `onnx/chatterbox/` on first use. Brindle Bay's `--local-voices` calls it in process
  (`MANA_VOICES_PYTHON=1` goes back to voices.py).
- This PC's CPU, fp32: models load in ~45 s, a line takes ~2x its length. q4 is a sixth the size but slurred "Mia".
- No classifier-free guidance (the export leaves it out) and word times are estimated from the voiced stretch, not
  heard: `--reel --words` (voices.py's Whisper) still aligns them properly.

Open:
- [ ] DirectML execution provider on the PC for the Llama loop.
- [x] CoreML tried and dropped (2026-12-25, M5 Pro, macOS 27). ORT 1.23.2's CoreML provider fails on macOS 27 with
      a bare error 20; 1.32 loads three graphs but splits them into hundreds of partitions and copes badly with the
      growing key/value cache: the Llama ran at 11-13 tokens/s on the GPU and 21 on the Neural Engine against 55 on CPU,
      and the conditional decoder (the slow stage, ~4 s a line) either fails to compile or gains nothing. Moving to
      ORT 1.32 alone cut the CPU load from 14 s to 2.5 s and a line from ~7 s to ~5.8 s. MLX (mlx-audio,
      chatterbox-fp16) ran ~2x real time, 3x our ONNX, but is Python, or a port of the whole model onto mlx-c: not
      worth it for now.
- [ ] A Characters panel audition button, and runtime lines in a game.

## 4. Rename ManaRenderer to ManaEngine (after this)

The GitHub repo is ManaEngine; still old: this checkout's folder, ManaGames' submodule path `ManaRenderer/` (sln,
csproj, package scripts, build-web.yml, phone deploys), the `ManaRendererRoot` property, `%LOCALAPPDATA%/ManaRenderer`
(Mac login, OpenSky credentials, Voices -- read the old folder as a fallback), ~30 engine files and ~70 in ManaGames.
Move the submodule with `git mv`, then run CI and a phone deploy.
