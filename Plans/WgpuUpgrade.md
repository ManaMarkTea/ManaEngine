# Upgrading wgpu-native 0.19 -> 29

Scoped 2026-12-07. Nothing changed yet; this is what the move would take.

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

## The browser is the hard part

.NET 10 cannot move to an Emscripten that has the new API (Dawn's `emdawnwebgpu` port needs a far newer emsdk than
the workload's 3.1.56), so the browser has to keep calling the old `webgpu.h`. With desktop on v29 bindings, the
shim must translate **v29 shapes into old ones**: string views to `char*`, renamed structs, every renumbered enum
(it already remaps a few), futures emulated over the old callbacks. Today it is 806 lines, ~71 forwarding
functions and 75 imports in `Graphics/Browser/`; this roughly doubles it, and every change needs Chrome and Firefox
runs. Alternatives -- a JS-direct backend over `navigator.gpu`, or waiting for a .NET with a newer emsdk -- are
bigger or open-ended.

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
| Browser shim v29 -> old API, Chrome + Firefox | 3-5 days |
| iOS rebuild and phone test; VR exports | 1-2 days |
| Verification: test suite, `Tools/Automation/Checks/*.json` screenshots before/after, Bistro benchmark, gpu-leak check | 1-2 days |

About two to three weeks of focused work. The desktop half can land alone (browser keeping today's path) only if the
browser build moves off Silk's types too, since both compile from the same ManaGraphics source -- so plan it as one
move behind a branch.
