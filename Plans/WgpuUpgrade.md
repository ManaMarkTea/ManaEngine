# Upgrading wgpu-native 0.19 -> 29

Scoped 2026-12-07; done 2026-12-08 on `net11-wgpu29` and merged. The scope as written then is kept below.

## Status

- **.NET 11** everywhere (SDK 11.0.100). Desktop, tests (4100+ checks) and the web build run on it.
- **wgpu-native 29** on desktop through our own bindings (`Tools/Native/WgpuBindings/generate.py`). Windows ships our
  build (VR exports) from this repo's `wgpu-native-29.0.1.1-mana.1` release, macOS and Linux wgpu-native's own builds
  (`Alimer.WebGPU.Native`), iOS its official release. 81 reference screenshots matched master's but for causes outside
  the renderer (panel order, cold caches, time-seeded particles, another agent's level edit).
- **Browser** on Dawn's emdawnwebgpu with the same bindings, built with the .NET 11 WebAssembly SDK (`publish/wwwroot`);
  the Sample Course plays in headless Chrome.
- **PC VR** starts and stops at any time (viewport VR button, Start/Stop VR in play, `vr` command, `--vr`), verified in a
  Quest over Link; controllers, snap turn, hand tracking and the controller visuals are in, not yet tried in the
  headset.

Still to do:

- Try the controllers, snap turn and hands in the headset; tune the key mapping and comfort (smooth turn, vignette).
- ~~The HUD and menus in the headset~~: `ManaXrPanel`, pointed at with the right ray (try it in the headset).
- iOS: compiles against the new bindings (checked from Windows); build and run on the phone (the official v29 framework, `build-wgpu-ios.sh`), and a macOS desktop run (our own
  Cocoa surface source replaced Silk's).
- ~~Firefox~~ (plays the Sample Course through emdawnwebgpu) and ~~the games' web host~~ (ManaGames on .NET 11, published and
  played in Chrome).
- ~~ManaGames~~: on net11.0 and this master; its 551 checks pass and Foundry plays.
- ~~Retest Direct3D 12~~: wgpu 29's draws the Sample Course in full (`--wgpu-backend dx12`), so it is no longer fenced
  off; Vulkan stays the default (VR needs it).

## Where we are

- Desktop and iOS run wgpu-native **0.19.4** (commit `33133da4`, May 2024), because Silk.NET.WebGPU 2.23.0 -- the
  newest release, no prerelease past it -- was generated against it. The iOS and VR builds pin the same commit so
  their exports match those bindings.
- Current: wgpu **31.0.1** (Rust), wgpu-native **29.0.1.1** (C API). Bevy 0.20 is on wgpu 30.
- The browser does not use wgpu at all: `ManaGraphics/Native/mana_webgpu.c` forwards to the `webgpu.h` of the
  Emscripten that .NET 10's wasm workload pins (**3.1.56**), which is the *old* API shape, like 0.19's.

## What our code touches

65 files use Silk.NET.WebGPU (62 in ManaGraphics), 824 call sites over 81 API functions, 58 structs, 42 enums.

| Change in the v29 API | Our sites | Kind of work |
|---|---|---|
| 71 of 81 functions keep their signature | ~780 | none beyond the binding swap |
| Async calls return `WGPUFuture` and take a `*CallbackInfo` (adapter, device, buffer map) | 9 (device bring-up, every readback: frame capture, height sampling, thumbnails) | rewrite; pick `CallbackMode` and pump with `wgpuInstanceProcessEvents` |
| Uncaptured-error and device-lost callbacks move into `WGPUDeviceDescriptor` | 6 | small |
| `char*` labels and entry points become `WGPUStringView` | 4 labels, ~35 entry points | a helper; zeroed views are "no label" |
| Structs renamed: `ImageCopyTexture/Buffer` -> `TexelCopy*Info`, `TextureDataLayout` -> `TexelCopyBufferLayout`, `ProgrammableStageDescriptor` -> `ComputeState`, `ShaderModuleWGSLDescriptor` -> `ShaderSourceWGSL`, `Supported/RequiredLimits` -> `Limits` | ~60 | rename |
| `depthWriteEnabled` is `WGPUOptionalBool` | 5 | small |
| Removed: `AdapterGetProperties` (-> `AdapterGetInfo`), `Surface/AdapterGetPreferredFormat` (-> capabilities), `*EnumerateFeatures` (-> `GetFeatures`) | ~35 | small rewrites (diagnostics, startup) |
| `wgpuGenerateReport` has one hub instead of per backend | `ManaWebGpuResourceReport`, `gpu_report` | small |
| Flag types (`TextureUsage`, `ShaderStage`...) become `uint64` constants | 270 mentions | depends on the generator; ideally none |
| 28 enums renumbered | -- | free with fresh bindings, **except** anything hard-coding values (the browser shim) |

**Shaders: no work.** All 45 variants of our 41 WGSL files (includes and `#if` resolved as `ManaWgslPreprocessor`
does) validate under naga 29.0.4.

## The browser: do it with .NET 11

**On .NET 10** the browser has to keep calling the old `webgpu.h` (its wasm workload pins Emscripten 3.1.56). With
desktop on v29 bindings, the shim would translate **v29 shapes into old ones**: string views to `char*`, renamed
structs, every renumbered enum, futures emulated over the old callbacks. Today it is 806 lines, ~71 forwarding
functions and 75 imports in `Graphics/Browser/`; this roughly doubles it.

**.NET 11 flips that.** `dotnet/emsdk`'s `release/11.0` (11.0.2) pins **Emscripten 6.0.2**, which has *removed*
`-sUSE_WEBGPU` -- so moving to .NET 11 breaks today's browser path regardless -- in favour of Dawn's port,
`--use-port=emdawnwebgpu` (pinned `v20260423.175430`). Its `webgpu.h` against wgpu-native 29's, over everything we
use: all 76 of our standard-API calls present with identical signatures, all 86 shared structs identical in layout,
all 59 shared enums identical in value. **One set of bindings serves desktop and browser**; the shim's enum remaps
and descriptor copies go away. What stays native-only (`wgpu.h`): `wgpuDevicePoll`, `wgpuGenerateReport`, instance
extras -- behind `#if !MANA_BROWSER` as now.

Browser risks to prove first: async callbacks reaching managed code (today's JS bridge exists because Emscripten's
callback path failed in .NET wasm, and buffer-map callbacks cannot reach managed code at all) -- emdawnwebgpu's
futures with `CallbackMode.AllowProcessEvents` may or may not change that; and the remote port downloading at build
time on the self-hosted web runner.

So: **upgrade wgpu-native together with .NET 11**, not before it. .NET 10 is LTS (to Nov 2028), so there is no
deadline, but the old browser path dies with the next .NET move anyway.

## Bindings

Silk.NET has no v29. Options:

1. **Generate our own** from wgpu-native 29's `webgpu.h` + `wgpu.h` (ClangSharpPInvokeGenerator), as raw
   `[LibraryImport]`s close to Silk's shape. Recommended: we already build wgpu-native for iOS and VR, so owning
   the bindings ends the "pinned to the commit Silk saw" rule, and later bumps are a regenerate.
2. A community package: `Evergine.Bindings.WebGPU` (most used, Evergine-maintained), or small v29 ones
   (`Ahjo.Wgpu.Native`, `Brew.Wgpu`). Each still needs the iOS library and our VR exports beside it.

Silk.NET stays for windowing, input, OpenAL and OpenXR -- only `Silk.NET.WebGPU*` goes.

## Other pieces

- **iOS:** bump the commit in `Tools/Mobile/build-wgpu-ios.sh`; test on the phone (the Metal backend changed a lot).
- **VR:** port `Tools/Native/WgpuXr/mana_xr.rs` and the wgpu-hal extension patch to wgpu 29's internals (hal and
  core APIs moved; the idea is the same). Possibly smaller: newer hal can open a device with extra extensions.
- **Direct3D 12:** worth retesting after the move -- 0.19's D3D12 crashes on our compute shaders.

## Rough size

| Step | Estimate |
|---|---|
| Generate bindings, load our own wgpu-native 29 on desktop | 1-2 days |
| Port desktop ManaGraphics (mechanical renames, then callbacks/readbacks) | 3-5 days |
| Move every project to net11.0 (workloads: wasm, iOS) | 1-2 days |
| Browser on emdawnwebgpu with the shared bindings; callbacks; Chrome + Firefox | 2-4 days (3-5 on .NET 10, translating to the old API) |
| iOS rebuild and phone test; VR exports | 1-2 days |
| Verification: test suite, `Tools/Automation/Checks/*.json` screenshots before/after, Bistro benchmark, gpu-leak check | 1-2 days |

About two to three weeks of focused work. The desktop half can land alone (browser keeping today's path) only if the
browser build moves off Silk's types too, since both compile from the same ManaGraphics source -- so plan it as one
move behind a branch.
