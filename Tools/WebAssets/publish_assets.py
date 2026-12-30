"""Publish immutable asset files and a browsable catalog, without a monolithic archive."""
import argparse
import hashlib
import json
import os
import posixpath
import re
import shutil
import struct
import subprocess
import tempfile
import zipfile
from pathlib import Path
from urllib.parse import quote, unquote, urlsplit

# Generated/ holds derived files (the baked model previews), attached to the catalog by attach_thumbnails.
EXCLUDED_PREFIXES = ("Assets/GeoData/", "Assets/Generated/")
# What a planet reads of GeoData (ManaLevelAssetPreloader.PlanetAssets); the rest is desktop tooling data.
PLANET_DATA = {"Assets/GeoData/ne_10m_lakes.zip", "Assets/GeoData/ne_10m_ocean.zip",
               "Assets/GeoData/ne_50m_admin_0_countries.zip", "Assets/GeoData/ne_50m_admin_1_states_provinces.zip",
               "Assets/GeoData/airports.csv"}
ROOTS = ("Assets", "ManaGraphics/Assets", "ManaUI/Assets", "ManaEditor/Assets")
SUPPORTED_EXTENSIONS = {"KHR_materials_unlit", "KHR_materials_emissive_strength",
                        "KHR_texture_transform", "KHR_materials_pbrSpecularGlossiness"}


def web_scene_dds(data, max_size=512):
    """Drop oversized top mips from imported scene textures without decoding or recompressing BC blocks."""
    if len(data) < 128 or data[:4] != b'DDS ':
        raise ValueError('Invalid scene DDS')
    height, width = struct.unpack_from('<II', data, 12)
    if max(width, height) <= max_size:
        return data
    block = {b'DXT1': 8, b'ATI1': 8, b'BC4U': 8, b'DXT3': 16, b'DXT5': 16, b'ATI2': 16, b'BC5U': 16}.get(data[84:88])
    if block is None:
        raise ValueError(f'Unsupported scene DDS format: {data[84:88]!r}')
    mips = max(1, struct.unpack_from('<I', data, 28)[0])
    offset = 128
    while max(width, height) > max_size and mips > 1:
        offset += max(1, (width + 3) // 4) * max(1, (height + 3) // 4) * block
        width, height, mips = max(1, width // 2), max(1, height // 2), mips - 1
    if max(width, height) > max_size or offset >= len(data):
        raise ValueError('Scene DDS has no usable small mip chain')
    header = bytearray(data[:128])
    struct.pack_into('<II', header, 12, height, width)
    struct.pack_into('<I', header, 20, max(1, (width + 3) // 4) * max(1, (height + 3) // 4) * block)
    struct.pack_into('<I', header, 28, mips)
    return bytes(header) + data[offset:]


def packed_sounds(sources, folder):
    """Each WAV as QOA, a fifth of its size: {path: packed file}. The game still asks for the .wav; ManaAudioClip.FromBytes
    tells the two apart by what is in them."""
    waves = [path for path, source in sources.items() if source.suffix.lower() == ".wav"]
    if not waves:
        return {}
    packed = {path: folder / f"{index}.qoa" for index, path in enumerate(waves)}
    jobs = folder / "sounds.json"
    jobs.write_text(json.dumps({str(sources[path]): str(packed[path]) for path in waves}), encoding="utf-8")
    project = Path(__file__).resolve().parents[1] / "Audio" / "SoundPacker"
    subprocess.run([os.environ.get("DOTNET_HOST_PATH") or "dotnet", "run", "--project", str(project), "-c", "Release", "--", str(jobs)], check=True)
    return packed


def model_document(source):
    if source.suffix.lower() == '.gltf':
        return json.loads(source.read_text(encoding='utf-8-sig'))
    with source.open('rb') as stream:
        magic, version, length, chunk_length, chunk_type = struct.unpack('<5I', stream.read(20))
        if magic != 0x46546C67 or version != 2 or chunk_type != 0x4E4F534A or chunk_length > length - 20:
            raise ValueError(f'Invalid GLB header: {source}')
        return json.loads(stream.read(chunk_length))


def dependency_paths(path, document):
    dependencies = set()
    for group in ("buffers", "images"):
        for item in document.get(group, []):
            uri = item.get("uri", "")
            if not uri or uri.startswith("data:"):
                continue
            if urlsplit(uri).scheme or uri.startswith(("/", "\\")):
                raise ValueError(f"External URI in {path}: {uri}")
            target = posixpath.normpath(posixpath.join(posixpath.dirname(path), unquote(uri)))
            # Games/: a game's own model may keep its pictures beside it, as ManaAssetCatalog allows.
            if not target.startswith(("Assets/", "Library/Imported/", "Games/")) or "\\" in target:
                raise ValueError(f"Asset dependency escapes library: {path}: {uri}")
            dependencies.add(target)
    return sorted(dependencies)


def imported_sources(root):
    """Only converted files named by web-published levels, plus their glTF sidecars. A downloaded scene left off the
    web (Bistro) stays desktop-only: it imports on first open there, and the build machine never needs it."""
    paths = set()

    def walk(value):
        if isinstance(value, dict):
            for child in value.values():
                walk(child)
        elif isinstance(value, list):
            for child in value:
                walk(child)
        elif isinstance(value, str) and value.startswith("Library/Imported/"):
            if any(part in ("", ".", "..") for part in value.split("/")) or "\\" in value or ":" in value:
                raise ValueError(f"Invalid imported asset path: {value}")
            paths.add(value)

    for folder in level_folders(root):
        for level in sorted(folder.rglob("*.manalevel")):
            document = json.loads(level.read_text(encoding="utf-8-sig"))
            if (document.get("web") or {}).get("publish"):
                walk(document)
    sources = {}
    while paths:
        path = paths.pop()
        if path in sources:
            continue
        source = root / path
        if not source.is_file():
            raise ValueError(f"Missing imported scene asset: {path}; run dotnet run --project ManaEditor -- --prepare-level-assets")
        sources[path] = source
        if source.suffix.lower() in (".gltf", ".glb"):
            paths.update(dependency_paths(path, model_document(source)))
    return sources


# Where Games/<Name>/Content lives: the engine checkout itself, or the repo of games that has it as a submodule.
GAMES_ROOT = None


def games_root(root):
    return GAMES_ROOT or root


def repo_path(root, source):
    """A file's path as the game addresses it: relative to the engine, or to the games repo."""
    try:
        return source.relative_to(root).as_posix()
    except ValueError:
        return source.relative_to(games_root(root)).as_posix()


def publish(root, output, pack_sounds=False):
    sources = {}
    for directory in ROOTS:
        for source in sorted((root / directory).rglob("*")):
            if not source.is_file():
                continue
            path = "Assets/" + source.relative_to(root / directory).as_posix()
            if path.startswith(EXCLUDED_PREFIXES) and path not in PLANET_DATA:
                continue
            if path in sources:
                raise ValueError(f"Duplicate asset path: {path}")
            sources[path] = source

    # Sheets are bundled, but their loose pictures (e.g. the platformer's bows) load on demand.
    for folder in [root / "Content/Sprites", *sorted(games_root(root).glob("Games/*/Content/Sprites"))]:
        for source in sorted(folder.rglob("*")):
            if source.is_file() and source.suffix.lower() in (".png", ".jpg", ".jpeg"):
                sources[repo_path(root, source)] = source

    # A game's own models, textures, sounds and HUD pictures (Games/<Name>/Content/Models, /Textures, /Audio, /UI/Pictures) are referenced by their repo path, as on desktop.
    for folder in ("Models", "Textures", "Audio", "UI/Pictures"):
        for source in sorted(games_root(root).glob(f"Games/*/Content/{folder}/**/*")):
            if source.is_file():
                sources[source.relative_to(games_root(root)).as_posix()] = source

    sources.update(imported_sources(root))
    with tempfile.TemporaryDirectory() as folder:
        if pack_sounds:
            sources.update(packed_sounds(sources, Path(folder)))
        return publish_files(root, output, sources)


def publish_files(root, output, sources):
    library = output / "AssetLibrary"
    library.mkdir(parents=True, exist_ok=True)
    files, models = [], []
    documents = {path: model_document(source) for path, source in sources.items()
                 if source.suffix.lower() in ('.gltf', '.glb')}
    for path, source in sources.items():
        scene_dds = None
        if path.startswith('Library/Imported/') and source.suffix.lower() == '.dds':
            scene_dds = web_scene_dds(source.read_bytes())
            digest = hashlib.sha256(scene_dds).hexdigest()
        else:
            with source.open("rb") as stream:
                digest = hashlib.file_digest(stream, "sha256").hexdigest()
        filename = digest + source.suffix.lower()
        destination = library / filename
        if not destination.exists():
            temporary = destination.with_suffix(destination.suffix + ".tmp")
            if scene_dds is not None:
                temporary.write_bytes(scene_dds)
            else:
                shutil.copyfile(source, temporary)
            temporary.replace(destination)
        dependencies = []
        if path in documents:
            dependencies = dependency_paths(path, documents[path])
            # Mirror the loader's supported-sibling fallback. Keep the original header so the
            # loader can diagnose it, but stage the plain variant and its sidecars for import.
            required = set(documents[path].get('extensionsRequired', []))
            parent = Path(path).parent
            if required - SUPPORTED_EXTENSIONS and parent.name.lower().startswith('gltf'):
                alternatives = [str(parent.parent / variant / (source.stem + suffix)).replace('\\', '/')
                                for variant in ('glTF', 'glTF-Binary', 'glTF-Embedded')
                                for suffix in ('.gltf', '.glb')]
                alternative = next((item for item in alternatives if item != path and item in documents
                                    and not set(documents[item].get('extensionsRequired', [])) - SUPPORTED_EXTENSIONS), None)
                if alternative:
                    dependencies = [alternative]
            for dependency in dependencies:
                if dependency not in sources:
                    raise ValueError(f"Missing dependency: {path} -> {dependency}")
        files.append(dict(path=path, url="AssetLibrary/" + filename, sha256=digest,
                          size=len(scene_dds) if scene_dds is not None else source.stat().st_size, dependencies=dependencies))
        if source.suffix.lower() in (".glb", ".gltf"):
            models.append(dict(path=path))
        elif source.suffix.lower() == ".zip":
            with zipfile.ZipFile(source) as archive:
                for entry in sorted(archive.namelist()):
                    if Path(entry).suffix.lower() in (".glb", ".gltf"):
                        models.append(dict(path=path, entry=entry))

    attach_thumbnails(root, library, files, models)
    publish_levels(root, output)
    catalog = dict(version=1, files=files, models=models)
    temporary = output / "asset-catalog.json.tmp"
    temporary.write_text(json.dumps(catalog, separators=(",", ":")), encoding="utf-8")
    temporary.replace(output / "asset-catalog.json")
    # Remove stale external blobs only inside this generated output directory.
    keep = {Path(item["url"]).name for item in files}
    for blob in library.iterdir():
        if blob.is_file() and blob.name not in keep:
            blob.unlink()
    print(f"External library: {len(files)} files, {len(models)} models, "
          f"{sum(item['size'] for item in files) / 1024**2:.1f} MiB; not part of startup download.")
    return catalog


def attach_thumbnails(root, library, files, models):
    """Points each model at its pre-built preview in Assets/Generated/Thumbnails (bake_thumbnails.py makes them), when
    it was rendered from the model file as it is now; any other model is drawn on demand in the browser."""
    cache = root / "Assets" / "Generated" / "Thumbnails"
    index_file = cache / "index.json"
    if not index_file.exists():
        return
    thumbnails = json.loads(index_file.read_text(encoding="utf-8"))["thumbnails"]
    digests = {item["path"]: item["sha256"] for item in files}
    attached = stale = 0
    for model in models:
        label = model["path"] + ("!" + model["entry"] if "entry" in model else "")
        cached = thumbnails.get(label)
        source = cache / cached["png"] if cached else None
        if not cached or cached["source"] != digests[model["path"]] or not source.exists():
            stale += 1
            continue
        # "!" separates a zip from the entry inside it, so a preview path never collides with a real asset.
        path = label + ".thumb.png"
        digest = Path(cached["png"]).stem
        destination = library / cached["png"]
        if not destination.exists():
            shutil.copyfile(source, destination)
        files.append(dict(path=path, url="AssetLibrary/" + cached["png"], sha256=digest,
                          size=source.stat().st_size, dependencies=[]))
        model["thumbnail"] = path
        attached += 1
    print(f"Thumbnails: {attached} pre-built, {stale} without one (run Tools/WebAssets/bake_thumbnails.py).")


def level_folders(root):
    """Content/Levels, then each game's own (Games/<Name>/Content/Levels, its content mount)."""
    yield root / "Content" / "Levels"
    yield from sorted(path for path in (games_root(root) / "Games").glob("*/Content/Levels") if path.is_dir())


def publish_levels(root, output):
    """levels.json: what the page's level selector lists -- each bundled level's name, file, picture and size.
    A level is listed when its own "web" block says publish (the scene's Publishing in the editor's Inspector), with
    that block's description and order. Its picture is Pictures/<name>.jpg beside it, copied beside the list."""
    levels = []
    pictures = output / "level-pictures"
    pictures.mkdir(exist_ok=True)
    for folder in level_folders(root):
        for source in sorted(folder.rglob("*.manalevel")):
            document = json.loads(source.read_text(encoding="utf-8-sig"))
            name = document.get("name") or source.stem
            web = document.get("web") or {}
            if not web.get("publish"):
                continue
            def count(nodes):
                return sum(1 + count(node.get("children") or []) for node in nodes or [])
            entry = dict(name=name, file=repo_path(root, source),
                         description=web.get("description") or "", nodes=count(document.get("nodes")),
                         order=web.get("order", 100), game=game_of(folder))
            picture = folder / "Pictures" / f"{name}.jpg"
            if picture.exists():
                shutil.copyfile(picture, pictures / picture.name)
                entry["picture"] = "level-pictures/" + picture.name
            levels.append(entry)
    levels.sort(key=lambda level: (level["order"], level["name"]))
    games = publish_games(root, levels)
    temporary = output / "levels.json.tmp"
    temporary.write_text(json.dumps(dict(levels=levels, games=games), indent=1), encoding="utf-8")
    temporary.replace(output / "levels.json")
    print(f"Level selector: {len(levels)} levels in {len(games)} games.")
    publish_apps(root, output, levels)


def game_of(folder):
    """The game a levels folder belongs to: its Games/<Name> folder's name, or "" for the engine's own."""
    if folder.parent.parent.parent.name == "Games":
        return folder.parent.parent.name
    return ""


def publish_games(root, levels):
    """The page's front door when games are bundled: one card per game holding a listed level, in the order of its
    first. Games/<Name>/Content/game.json may give its name, description and order; else the folder's name, split
    ("TrainYardWars" -> "Train Yard Wars"), and its first level's words. The engine's own levels are one more card."""
    games = {}
    for level in levels:
        key = level["game"]
        if key not in games:
            games[key] = dict(id=key, levels=[], order=level["order"], description=level["description"])
            if "picture" in level:
                games[key]["picture"] = level["picture"]
            if key:
                games[key]["name"] = re.sub(r"(?<=[a-z])(?=[A-Z])", " ", key)
            else:
                games[key]["name"] = "Engine Samples"
            settings = games_root(root) / "Games" / key / "Content" / "game.json"
            if key and settings.exists():
                document = json.loads(settings.read_text(encoding="utf-8-sig"))
                for field in ("name", "description", "order"):
                    if field in document:
                        games[key][field] = document[field]
        games[key]["levels"].append(level["file"])
    if not any(games):
        return []
    return sorted(games.values(), key=lambda game: (game["id"] == "", game["order"], game["name"]))


def app_slug(name):
    """The manifest's file name for a level; index.html works out the same one from ?level=."""
    return re.sub(r"[^a-z0-9]+", "-", name.lower()).strip("-")


def publish_apps(root, output, levels):
    """apps/: a web app manifest per listed level, so a level's page installs as an app that opens on that level, and
    one for the selector. A level's icon is Icons/<file name>.png beside it (512 px square), otherwise the Mana cube."""
    apps = output / "apps"
    shutil.rmtree(apps, ignore_errors=True)
    apps.mkdir()
    # The engine's icon, from the checkout this script is in (--root may be a smaller tree).
    shutil.copyfile(Path(__file__).resolve().parents[2] / "ManaEditor.Web" / "mana-icon.png", apps / "mana.png")

    def write(slug, name, description, start, icon):
        manifest = dict(id=f"mana-app-{slug}", name=name, short_name=name, description=description,
                        start_url=start, scope="../", display="standalone", orientation="any",
                        background_color="#1E1F22", theme_color="#1E1F22",
                        icons=[dict(src=icon, sizes="512x512", type="image/png", purpose="any")])
        (apps / f"{slug}.webmanifest").write_text(json.dumps(manifest, indent=1), encoding="utf-8")

    write("mana", "Mana Renderer", "Levels and games made with Mana.", "../index.html", "mana.png")
    for level in levels:
        source = (games_root(root) if level["file"].startswith("Games/") else root) / level["file"]
        slug = app_slug(source.stem)
        icon = source.parent / "Icons" / f"{source.stem}.png"
        icon_name = "mana.png"
        if icon.exists():
            icon_name = f"{slug}.png"
            shutil.copyfile(icon, apps / icon_name)
        write(slug, level["name"], level["description"], f"../index.html?level={quote(level['file'])}", icon_name)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--games-root", type=Path, help="The repo holding Games/<Name>/Content when it is not --root")
    args = parser.parse_args()
    if args.games_root:
        GAMES_ROOT = args.games_root.resolve()
    publish(args.root.resolve(), args.output.resolve(), pack_sounds=True)
