# Builds the wgpu-native every Windows build ships: wgpu-native at $tag, plus what PC VR needs -- WgpuXr/mana_xr.rs
# exports the raw Vulkan handles and wraps the runtime's swapchain images as textures, and wgpu-hal enables extra
# Vulkan extensions named in WGPU_MANA_VK_INSTANCE_EXTENSIONS / WGPU_MANA_VK_DEVICE_EXTENSIONS (set before every
# device). Writes it, with THIRD-PARTY-NOTICES.txt, where ManaGraphics.csproj looks ($release); other machines download
# both from this repo's release of that name: after a change, bump $release here and ManaWgpuRelease/ManaWgpuSha256
# there, and `gh release create` it with the two files. macOS and Linux use wgpu-native's own builds
# (Alimer.WebGPU.Native). Bump $tag together with the bindings (Tools/Native/WgpuBindings/generate.py). Needs Rust and libclang.
param([switch] $Rebuild)
$ErrorActionPreference = "Stop"

$tag = "v29.0.1.1"
$halVersion = "29.0.3"
$release = "wgpu-native-29.0.1.1-mana.2"
$cache = Join-Path $env:LOCALAPPDATA "ManaRenderer\wgpu-native-$tag"
$out = Join-Path $env:LOCALAPPDATA "ManaRenderer\wgpu-native\$release\wgpu_native.dll"

if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
    throw "Rust is needed to build wgpu-native: https://rustup.rs"
}
New-Item -ItemType Directory -Force $cache | Out-Null
$src = Join-Path $cache "wgpu-native"
if (-not (Test-Path (Join-Path $src ".git"))) {
    git clone -q --branch $tag https://github.com/gfx-rs/wgpu-native.git $src
}
git -C $src checkout -q -f $tag
git -C $src submodule update --init -q
Push-Location $src
try {
    cargo fetch -q
}
finally {
    Pop-Location
}

# wgpu-hal from crates.io, copied out to be edited and patched in.
$hal = Join-Path $cache "wgpu-hal"
if ($Rebuild -or -not (Test-Path $hal)) {
    $registry = Get-ChildItem (Join-Path $env:USERPROFILE ".cargo\registry\src\*\wgpu-hal-$halVersion") -Directory | Select-Object -First 1
    if (-not $registry) {
        throw "wgpu-hal $halVersion is not in the cargo registry; did cargo fetch run?"
    }
    if (Test-Path $hal) {
        Remove-Item -Recurse -Force $hal
    }
    Copy-Item -Recurse $registry.FullName $hal
}

function Edit-ByAnchor([string] $path, [string] $anchor, [string] $insert, [string] $marker) {
    $text = [IO.File]::ReadAllText($path)
    if ($text.Contains($marker)) {
        return
    }
    $at = $text.IndexOf($anchor)
    if ($at -lt 0) {
        throw "Anchor not found in ${path}: $anchor"
    }
    [IO.File]::WriteAllText($path, $text.Insert($at, $insert))
}

$vulkan = Join-Path $hal "src\vulkan"
Edit-ByAnchor (Join-Path $vulkan "mod.rs") "pub struct Instance {" @"
/// ManaRenderer: extension names from an environment variable (space separated), for an OpenXR runtime's list.
pub fn mana_extra_extensions(variable: &str) -> Vec<&'static CStr> {
    std::env::var(variable)
        .unwrap_or_default()
        .split_whitespace()
        .filter_map(|name| CString::new(name).ok())
        .map(|name| &*Box::leak(name.into_boxed_c_str()))
        .collect()
}

"@ "fn mana_extra_extensions("
Edit-ByAnchor (Join-Path $vulkan "instance.rs") "        // Only keep available extensions." @"
        // ManaRenderer: what an OpenXR runtime needs (XR_KHR_vulkan_enable); dropped below where missing.
        for ext in super::mana_extra_extensions("WGPU_MANA_VK_INSTANCE_EXTENSIONS") {
            if !extensions.contains(&ext) {
                extensions.push(ext);
            }
        }

"@ "WGPU_MANA_VK_INSTANCE_EXTENSIONS"
Edit-ByAnchor (Join-Path $vulkan "adapter.rs") "        // Optional ``VK_KHR_swapchain_mutable_format``" @"
        // ManaRenderer: what an OpenXR runtime needs on the device, where the adapter has it.
        for ext in super::mana_extra_extensions("WGPU_MANA_VK_DEVICE_EXTENSIONS") {
            if self.supports_extension(ext) && !extensions.contains(&ext) {
                extensions.push(ext);
            }
        }

"@ "WGPU_MANA_VK_DEVICE_EXTENSIONS"

Copy-Item (Join-Path $PSScriptRoot "WgpuXr\mana_xr.rs") (Join-Path $src "src\mana_xr.rs") -Force
Edit-ByAnchor (Join-Path $src "src\lib.rs") "pub mod conv;" "pub mod mana_xr;`n" "pub mod mana_xr;"

# A lost parent can surface for the first time inside acquire. Upstream aborts across the C ABI,
# so the caller never sees the error status and cannot rebuild its device.
Edit-ByAnchor (Join-Path $src "src\lib.rs") '        Err(cause) => handle_error_fatal(cause, "wgpuSurfaceGetCurrentTexture"),' @'
        Err(wgc::present::SurfaceError::Device(wgc::device::DeviceError::Lost)) => {
            surface_texture.texture = std::ptr::null_mut();
            surface_texture.status = native::WGPUSurfaceGetCurrentTextureStatus_Error;
            handle_error(&surface_data.error_sink, wgc::device::DeviceError::Lost, None, "wgpuSurfaceGetCurrentTexture");
        }

'@ 'surface_texture.status = native::WGPUSurfaceGetCurrentTextureStatus_Error;'

$cargoToml = Join-Path $src "Cargo.toml"
$toml = [IO.File]::ReadAllText($cargoToml)
if (-not $toml.Contains("# ManaRenderer")) {
    $halPath = $hal.Replace("\", "/")
    $toml += @"

# ManaRenderer: ash for mana_xr.rs, and wgpu-hal from the local, edited copy.
[dependencies.ash]
version = "0.38"

[patch.crates-io]
wgpu-hal = { path = "$halPath" }
"@
    [IO.File]::WriteAllText($cargoToml, $toml)
}

# bindgen (wgpu-native's header bindings) needs libclang: Visual Studio's own will do.
if (-not $env:LIBCLANG_PATH) {
    $clang = Get-ChildItem "C:\Program Files\Microsoft Visual Studio\*\*\VC\Tools\Llvm\x64\bin\libclang.dll", "C:\Program Files\LLVM\bin\libclang.dll" -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $clang) {
        throw "libclang is needed: install Visual Studio's 'C++ Clang tools' or LLVM, or set LIBCLANG_PATH."
    }
    $env:LIBCLANG_PATH = $clang.DirectoryName
}

Push-Location $src
try {
    cargo build --release 2>&1 | ForEach-Object { [Console]::Error.WriteLine($_) }
    if ($LASTEXITCODE -ne 0) {
        throw "cargo build failed"
    }
}
finally {
    Pop-Location
}
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
Copy-Item (Join-Path $src "target\release\wgpu_native.dll") $out -Force
# What the crates' licenses ask of anything shipping the binary; published beside it.
python (Join-Path $PSScriptRoot "WgpuXr\third_party_notices.py") $src (Join-Path (Split-Path $out) "THIRD-PARTY-NOTICES.txt")
Write-Output $out
