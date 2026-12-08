#!/usr/bin/env bash
# Makes wgpu-native for iOS (device + simulator) into wgpu_native.xcframework, once, in a cache outside the repo
# (Mac only; ManaEditor.iOS runs it before building when the framework is missing). Prints the xcframework's path.
#
# wgpu-native's own release builds of the tag the bindings were generated from (Tools/Native/WgpuBindings), checked
# against the hashes below: change the tag, the hashes and ManaEditor.iOS.csproj's ManaWgpuFramework together.
set -euo pipefail
tag="v29.0.1.1"
device_sha="e36c9913b9e5095a530fa9121c50b16a4e3dd020e1eebf601f2f47ce24d56941"
simulator_sha="750e706765bef3744313745194774d095c916fc21d2a0e7d4d7b0bc4d0c92789"
cache="${MANA_WGPU_CACHE:-$HOME/Library/Caches/ManaRenderer/wgpu-native-$tag}"
out="$cache/wgpu_native.xcframework"
if [ -d "$out" ]; then
  echo "$out"
  exit 0
fi
mkdir -p "$cache"

frameworks=()
for target in ios-aarch64 ios-aarch64-simulator; do
  zip="$cache/wgpu-$target-release.zip"
  expected="$device_sha"
  platform=iPhoneOS
  if [ "$target" = ios-aarch64-simulator ]; then
    expected="$simulator_sha"
    platform=iPhoneSimulator
  fi
  if [ ! -f "$zip" ]; then
    curl -fsSL -o "$zip" "https://github.com/gfx-rs/wgpu-native/releases/download/$tag/wgpu-$target-release.zip"
  fi
  actual="$(shasum -a 256 "$zip" | cut -d' ' -f1)"
  if [ "$actual" != "$expected" ]; then
    echo "wgpu-$target-release.zip: SHA-256 $actual, expected $expected" >&2
    rm -f "$zip"
    exit 1
  fi
  unpacked="$cache/$target"
  rm -rf "$unpacked" && mkdir -p "$unpacked"
  unzip -q "$zip" -d "$unpacked"

  # A dylib inside a .framework: the only shape iOS lets an app carry its own dynamic library in.
  fw="$cache/frameworks/$target/wgpu_native.framework"
  rm -rf "$fw" && mkdir -p "$fw"
  cp "$unpacked/lib/libwgpu_native.dylib" "$fw/wgpu_native"
  install_name_tool -id @rpath/wgpu_native.framework/wgpu_native "$fw/wgpu_native"
  cat > "$fw/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleExecutable</key><string>wgpu_native</string>
  <key>CFBundleIdentifier</key><string>io.github.gfx-rs.wgpu-native</string>
  <key>CFBundleName</key><string>wgpu_native</string>
  <key>CFBundlePackageType</key><string>FMWK</string>
  <key>CFBundleShortVersionString</key><string>${tag#v}</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>CFBundleSupportedPlatforms</key><array><string>$platform</string></array>
  <key>MinimumOSVersion</key><string>17.0</string>
</dict></plist>
PLIST
  frameworks+=(-framework "$fw")
done
xcodebuild -create-xcframework "${frameworks[@]}" -output "$out" >&2
echo "$out"
