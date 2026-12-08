# Builds wgpu-native for PC VR (--vr): Silk.NET's own commit (see Tools/Mobile/build-wgpu-ios.sh for why that one),
# with two additions OpenXR needs -- WgpuXr/mana_xr.rs exports the raw Vulkan handles and wraps the runtime's swapchain
# images as textures, and wgpu-hal enables the Vulkan extensions the runtime asks for (read from
# WGPU_MANA_VK_INSTANCE_EXTENSIONS / WGPU_MANA_VK_DEVICE_EXTENSIONS). Cached outside the repo; prints the dll's path.
# Needs Rust (rustup, MSVC target). ManaXrNative loads the result only when --vr is given; normal runs keep Silk's dll.
param([switch] $Rebuild)
$ErrorActionPreference = "Stop"

$commit = "33133da4ec5a0174cb21539ef2d3346f75200411"
$wgpuRev = "87576b72b37c6b78b41104eb25fc31893af94092"
$cache = Join-Path $env:LOCALAPPDATA "ManaRenderer\wgpu-native-xr-$($commit.Substring(0, 8))"
$out = Join-Path $cache "wgpu_native.dll"
if ((Test-Path $out) -and -not $Rebuild) {
    Write-Output $out
    exit 0
}
if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
    throw "Rust is needed once to build wgpu for VR: https://rustup.rs"
}

New-Item -ItemType Directory -Force $cache | Out-Null
$src = Join-Path $cache "wgpu-native"
if (-not (Test-Path (Join-Path $src ".git"))) {
    git clone -q https://github.com/gfx-rs/wgpu-native.git $src
}
git -C $src checkout -q -f $commit
git -C $src submodule update --init -q

# wgpu itself at the revision wgpu-native pins, so its hal can be edited and every crate of it patched together.
$wgpu = Join-Path $cache "wgpu"
if (-not (Test-Path (Join-Path $wgpu ".git"))) {
    git clone -q https://github.com/gfx-rs/wgpu.git $wgpu
}
git -C $wgpu checkout -q -f $wgpuRev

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

$hal = Join-Path $wgpu "wgpu-hal\src\vulkan"
Edit-ByAnchor (Join-Path $hal "mod.rs") "pub struct Instance {" @"
/// ManaRenderer: extension names from an environment variable (space separated), for an OpenXR runtime's list.
pub fn mana_extra_extensions(variable: &str) -> Vec<&'static CStr> {
    std::env::var(variable)
        .unwrap_or_default()
        .split_whitespace()
        .filter_map(|name| std::ffi::CString::new(name).ok())
        .map(|name| &*Box::leak(name.into_boxed_c_str()))
        .collect()
}

"@ "mana_extra_extensions(variable"
Edit-ByAnchor (Join-Path $hal "instance.rs") "        // Only keep available extensions." @"
        // ManaRenderer: what the OpenXR runtime needs (XR_KHR_vulkan_enable).
        for ext in super::mana_extra_extensions("WGPU_MANA_VK_INSTANCE_EXTENSIONS") {
            if !extensions.contains(&ext) {
                extensions.push(ext);
            }
        }

"@ "WGPU_MANA_VK_INSTANCE_EXTENSIONS"
Edit-ByAnchor (Join-Path $hal "adapter.rs") "        // Optional ``VK_KHR_swapchain_mutable_format``" @"
        // ManaRenderer: what the OpenXR runtime needs on the device, where the adapter has it.
        for ext in super::mana_extra_extensions("WGPU_MANA_VK_DEVICE_EXTENSIONS") {
            if self.supports_extension(ext) && !extensions.contains(&ext) {
                extensions.push(ext);
            } else if !self.supports_extension(ext) {
                log::warn!("OpenXR asked for an unsupported device extension: {}", ext.to_string_lossy());
            }
        }

"@ "WGPU_MANA_VK_DEVICE_EXTENSIONS"

Copy-Item (Join-Path $PSScriptRoot "WgpuXr\mana_xr.rs") (Join-Path $src "src\mana_xr.rs") -Force
Edit-ByAnchor (Join-Path $src "src\lib.rs") "pub mod conv;" "pub mod mana_xr;`n" "pub mod mana_xr;"

$wgpuPath = $wgpu.Replace("\", "/")
$cargoToml = Join-Path $src "Cargo.toml"
$toml = [IO.File]::ReadAllText($cargoToml)
# bindgen 0.69 reads every struct as opaque under a current libclang (Visual Studio's is 22).
$toml = $toml.Replace('bindgen = "0.69"', 'bindgen = "0.72"')
if (-not $toml.Contains("# ManaRenderer XR")) {
    $toml += @"

# ManaRenderer XR: hal and ash for mana_xr.rs, and wgpu from the local, edited copy.
[dependencies.hal]
package = "wgpu-hal"
git = "https://github.com/gfx-rs/wgpu"
rev = "$wgpuRev"
features = ["vulkan"]

[dependencies.ash]
version = "0.37.3"

[patch."https://github.com/gfx-rs/wgpu"]
wgpu-core = { path = "$wgpuPath/wgpu-core" }
wgpu-hal = { path = "$wgpuPath/wgpu-hal" }
wgpu-types = { path = "$wgpuPath/wgpu-types" }
naga = { path = "$wgpuPath/naga" }
d3d12 = { path = "$wgpuPath/d3d12" }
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
Copy-Item (Join-Path $src "target\release\wgpu_native.dll") $out -Force
Write-Output $out
