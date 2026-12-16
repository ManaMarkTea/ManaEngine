"""Fetches wgpu-native's Android arm64 release once into a cache outside the repo and prints libwgpu_native.so's path
(ManaAndroidHost.props runs it before building). The tag is the one the bindings were generated from
(Tools/Native/WgpuBindings): change the tag, the hash and build-wgpu-ios.sh's together."""
import hashlib, os, sys, urllib.request, zipfile
from pathlib import Path

TAG = "v29.0.1.1"
SHA256 = "721741f1b05a20c1738166bedf7a5efb2ba4b382da689526d3fc33de22bdd573"
NAME = "wgpu-android-aarch64-release.zip"


def cache_folder():
    if os.environ.get("MANA_WGPU_CACHE"):
        return Path(os.environ["MANA_WGPU_CACHE"])
    if sys.platform == "win32":
        return Path(os.environ["LOCALAPPDATA"]) / "ManaRenderer" / f"wgpu-native-{TAG}-android"
    return Path.home() / "Library" / "Caches" / "ManaRenderer" / f"wgpu-native-{TAG}-android"


def main():
    cache = cache_folder()
    library = cache / "arm64-v8a" / "libwgpu_native.so"
    if library.is_file():
        print(library)
        return
    cache.mkdir(parents=True, exist_ok=True)
    archive = cache / NAME
    if not archive.is_file():
        urllib.request.urlretrieve(f"https://github.com/gfx-rs/wgpu-native/releases/download/{TAG}/{NAME}", archive)
    digest = hashlib.sha256(archive.read_bytes()).hexdigest()
    if digest != SHA256:
        archive.unlink()
        sys.exit(f"{NAME} has sha256 {digest}, expected {SHA256}")
    library.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(archive) as opened:
        library.write_bytes(opened.read("lib/libwgpu_native.so"))
    print(library)


if __name__ == "__main__":
    main()
