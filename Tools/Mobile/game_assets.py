"""Lists the files the mobile game carries: the engine's boot set (as the web build's) plus everything the bundled
levels and the prefabs they place refer to -- model packs, models, sounds, pictures. One repo-relative path a line,
"source|bundled path". Run from anywhere: python Tools/Mobile/game_assets.py [--sizes] [--games <games repo> [--game <Name>]]
--games bundles another repo's Games/<Name>/Content whole (the games read their own files by path from code) beside
Content, where the engine mounts them, and scans its game code for the packs and sounds it names. --game keeps to one
game (an app of its own): its folder and code only, and none of the engine's own levels."""
import json, os, re, struct, sys, urllib.parse
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
# Where an "Assets/..." reference can live, as ManaLevelLoader.ResolveAssetPath searches.
ASSET_ROOTS = [ROOT]
BOOT = [
    "Assets/Textures/DebugTexture_Grid.png", "Assets/Textures/Sky/moon_lroc_1k.jpg",
    "Assets/Fonts/Roboto/Roboto-Regular.ttf", "Assets/Fonts/Roboto/Roboto-Medium.ttf",
    # Every character pack the desktop finds first, so a Player Start that names none gets the same character
    # (CharacterSpawnService takes the first pack by name): without the blocky one the phone's was another model.
    "Assets/kenney_blocky-characters_20.zip", "Assets/kenney_mini-characters.zip", "Assets/kenney_mini-dungeon.zip",
    # The start screen's music (GameViewController.MenuMusic).
    "Assets/Audio/Music/Monkeys Spinning Monkeys.wav",
]
CONTENT_KINDS = (".manalevel", ".manaprefab", ".managridpreset", ".manasheet", ".manaslice", ".manawfc", ".manaui")
REFERENCE = re.compile(r'"(?:zip:([^"/]+\.zip)/[^"]*|((?:Mana/)?Assets/[^";]+\.\w+))"|;((?:Mana/)?Assets/[^";]+\.\w+)')
# A Player Start's character: {"pack": "kenney_mini-characters", ...}.
CHARACTER_PACK = re.compile(r'"character"\s*:\s*\{[^}]*?"pack"\s*:\s*"([^"]+)"')
# Pictures and sounds kept in Content itself, named by a sheet or a level (the bows' frames).
CONTENT_FILE = re.compile(r'"(Content/[^"]+\.(?:png|jpe?g|wav|ogg|mp3|glb))"', re.IGNORECASE)


def find(asset):
    for root in ASSET_ROOTS:
        if (root / asset).is_file():
            return root / asset
    return None


def find_pack(name):
    """A zip: pack by its name -- material packs live in Materials/<kind>/, not beside the model packs."""
    if (ROOT / "Assets" / name).is_file():
        return f"Assets/{name}", ROOT / "Assets" / name
    for root in ASSET_ROOTS:
        for found in sorted((root / "Assets").rglob(name)):
            return "Assets/" + found.relative_to(root / "Assets").as_posix(), found
    return f"Assets/{name}", None


def beside_model(source):
    """What a model file points at beside it, as paths from its folder: Kenney's models share one colour picture, and
    without it the phone loaded none of them (bare hillsides, dark caves)."""
    data = source.read_bytes()
    if source.suffix.lower() == ".glb":
        data = data[20:20 + struct.unpack("<I", data[12:16])[0]]
    model = json.loads(data)
    for part in model.get("images", []) + model.get("buffers", []):
        uri = part.get("uri", "")
        if uri and not uri.startswith("data:"):
            yield urllib.parse.unquote(uri)


def games_repo():
    if "--games" in sys.argv:
        return Path(sys.argv[sys.argv.index("--games") + 1]).resolve()
    return None


def one_game():
    if "--game" in sys.argv:
        return sys.argv[sys.argv.index("--game") + 1]
    return None


def main():
    files = {}
    games = games_repo()
    game = one_game()
    for asset in BOOT:
        files[asset] = find(asset)
    for shader in sorted((ROOT / "ManaGraphics/Assets/Shaders/WebGpu").rglob("*.wgsl")):
        files["Assets/Shaders/WebGpu/" + shader.relative_to(ROOT / "ManaGraphics/Assets/Shaders/WebGpu").as_posix()] = shader
    # Content/ and each game's own (Games/<Name>/Content, its content mount), bundled where they sit in the repo.
    folders = [ROOT / "Content"] + sorted(p for p in (ROOT / "Games").glob("*/Content") if p.is_dir())
    content = [p for folder in folders for p in sorted(folder.rglob("*")) if p.suffix in CONTENT_KINDS and "Tests" not in p.parts]
    if game:
        # Prefabs and sheets a game may place stay; the engine's sample levels are another app's.
        content = [p for p in content if p.suffix != ".manalevel"]
        folders = []
    scanned = []
    if games:
        pattern = "*/Content"
        if game:
            pattern = f"{game}/Content"
        for folder in sorted(p for p in (games / "Games").glob(pattern) if p.is_dir()):
            for item in sorted(folder.rglob("*")):
                if item.is_file() and "Tests" not in item.relative_to(folder).parts:
                    files[item.relative_to(games).as_posix()] = item
                    if item.suffix in CONTENT_KINDS:
                        scanned.append(item)
        code = "*/Code/**/*.cs"
        if game:
            code = f"{game}/Code/**/*.cs"
        scanned += sorted((games / "Games").glob(code))
    # The start screen's level pictures.
    for folder in folders:
        for picture in sorted((folder / "Levels/Pictures").glob("*.jpg")):
            files[picture.relative_to(ROOT).as_posix()] = picture
    for document in content + scanned:
        if document.is_relative_to(ROOT):
            files[document.relative_to(ROOT).as_posix()] = document
        text = document.read_text(encoding="utf-8-sig")
        for pack, path, listed in REFERENCE.findall(text):
            if pack:
                asset, source = find_pack(pack)
            else:
                asset = (path or listed).removeprefix("Mana/")
                source = find(asset)
            if asset not in files:
                files[asset] = source
        for pack in CHARACTER_PACK.findall(text):
            # A game's own characters are files in its Content, bundled with it above.
            if games and (games / "Games" / pack / "Content/Characters").is_dir():
                continue
            asset, source = find_pack(pack + ".zip")
            files.setdefault(asset, source)
        for asset in CONTENT_FILE.findall(text):
            source = ROOT / asset
            files.setdefault(asset, source if source.is_file() else None)
    for asset, source in list(files.items()):
        if source is not None and source.suffix.lower() in (".glb", ".gltf"):
            for uri in beside_model(source):
                other = os.path.normpath(source.parent / uri)
                files.setdefault(Path(os.path.normpath(Path(asset).parent / uri)).as_posix(), Path(other) if os.path.isfile(other) else None)
    missing = sorted(a for a, f in files.items() if f is None)
    for asset in missing:
        print(f"missing: {asset}", file=sys.stderr)
    found = {a: f for a, f in files.items() if f is not None}
    if "--sizes" in sys.argv:
        for asset, source in sorted(found.items(), key=lambda kv: kv[1].stat().st_size)[-15:]:
            print(f"{source.stat().st_size / 1e6:7.1f} MB  {asset}")
        print(f"{len(found)} files, {sum(f.stat().st_size for f in found.values()) / 1e6:.1f} MB")
        return
    for asset, source in sorted(found.items()):
        print(f"{source}|Game/{asset}")


main()
