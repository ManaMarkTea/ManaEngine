#!/usr/bin/env bash
# Builds an iOS app -- ManaLidar, APP=ManaEditor.iOS, or APP=ManaGames.iOS with GAMES=<games repo> -- and installs + launches it on the connected iPhone or iPad
# (Mac only). Usage: Tools/ManaLidar/deploy-ios.sh [Debug|Release]    DEVICE=<udid or name> picks one when several are paired;
# GAME=<folder> with ManaGames.iOS builds that one game as its own app.
# Installs with devicectl: `dotnet build -t:Run` hangs in mlaunch's install step here.
set -euo pipefail
cd "$(dirname "$0")/../.."
config="${1:-Debug}"
app_project="${APP:-ManaLidar}"
# Where the project and its build output live: this repo, or the games repo for its app.
repo="$(pwd)"
case "$app_project" in
  ManaLidar) bundle_id="com.manarenderer.manalidar" ;;
  ManaEditor.iOS) bundle_id="com.manarenderer.manavoxel" ;;
  ManaGames.iOS) bundle_id="com.mana.games"; repo="${GAMES:?GAMES=<games repo> is needed for ManaGames.iOS}" ;;
  *) echo "Unknown app $app_project (ManaLidar, ManaEditor.iOS or ManaGames.iOS)." >&2; exit 1 ;;
esac
# A .NET installed for this user (~/.dotnet) wins over the system one, which may be older than the projects need.
if [ -x "$HOME/.dotnet/dotnet" ]; then
  export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
fi

device="${DEVICE:-}"
if [ -z "$device" ]; then
  json="$(mktemp)"
  xcrun devicectl list devices --json-output "$json" -q >/dev/null 2>&1 || true
  device="$(python3 - "$json" <<'PY'
import json, sys
devices = json.load(open(sys.argv[1]))["result"]["devices"]
# Wi-Fi phones read "disconnected" until used (the tunnel opens on demand), so paired is enough; USB ones sort first.
ready = [d for d in devices
         if d["hardwareProperties"]["deviceType"] in ("iPhone", "iPad")
         and d["connectionProperties"].get("pairingState") == "paired"]
ready.sort(key=lambda d: d["connectionProperties"].get("transportType") != "wired")
print(ready[0]["hardwareProperties"]["udid"] if ready else "")
PY
)"
  rm -f "$json"
fi
if [ -z "$device" ]; then
  echo "No iPhone or iPad found: plug it in, unlock it and trust this Mac (or set DEVICE=<udid>)." >&2
  exit 1
fi
echo "Device: $device"

# Fresh build processes each time: MSBuild's reused workers belong to the SSH session that started them, where the
# signing keychain this session unlocked still reads as locked (codesign: errSecInternalComponent).
dotnet build-server shutdown >/dev/null 2>&1 || true
# The iOS SDK's incremental AOT can keep stale code, and Mono aborts at launch on the mismatch: a changed assembly
# changes what the trimmer keeps of .NET itself, so even the framework's cached code goes stale. Compiled fresh
# each build until the cache can be kept safely.
rm -rf "$repo/Artifacts/Obj/$app_project/$config/net11.0-ios/ios-arm64/nativelibraries"
# A fresh bundle: the build adds files to an existing .app but never takes away one no longer in it (old section
# prefabs lingered on the phone and the runner laid them).
rm -rf "$repo/Artifacts/Bin/$app_project/$config/net11.0-ios/ios-arm64/"*.app
# GAME=<folder> builds one game as an app of its own (ManaGames.iOS's ManaGame), under its own bundle id.
game_args=()
if [ -n "${GAME:-}" ]; then
  game_args=("-p:ManaGame=$GAME")
  bundle_id="com.mana.$(printf '%s' "$GAME" | tr '[:upper:]' '[:lower:]')"
fi
# GAME_CENTER=1 signs the player in to Game Center (ManaIosHost.props says what Apple needs first).
if [ -n "${GAME_CENTER:-}" ]; then
  game_args+=("-p:ManaGameCenter=true")
fi
# The Mac updates Xcode by itself, often ahead of .NET for iOS, whose check refuses even a minor step.
# BUILD_ARGS: more for the build, such as -p:EventSourceSupport=true to list what the phone interprets (IosInterpretedMethods.cs).
game_args+=(${BUILD_ARGS:-})
dotnet build "$repo/$app_project" -c "$config" --nologo -v:q -nodeReuse:false -p:ValidateXcodeVersion=false ${game_args[@]+"${game_args[@]}"}
app="$(ls -d "$repo/Artifacts/Bin/$app_project/$config/net11.0-ios/ios-arm64/"*.app | head -1)"
xcrun devicectl device install app --device "$device" "$app"
if [ -n "${CONSOLE:-}" ]; then
  # The app's own output (Console.WriteLine, crashes) for CONSOLE seconds, then the app is left running.
  log="$(mktemp)"
  xcrun devicectl device process launch --device "$device" --console --terminate-existing "$bundle_id" >"$log" 2>&1 &
  watcher=$!
  sleep "$CONSOLE"
  kill "$watcher" 2>/dev/null || true
  cat "$log"
  rm -f "$log"
else
  xcrun devicectl device process launch --device "$device" "$bundle_id" || echo "Installed; unlock the device and open the app." >&2
fi
