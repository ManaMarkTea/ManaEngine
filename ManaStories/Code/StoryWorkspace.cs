using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace ManaStories
{
    /// <summary>
    /// Where a story's files are found: <see cref="Root"/> is the checkout it names paths from (a game repo's, with
    /// <c>Games/&lt;Name&gt;/Content</c> mounts), <see cref="Engine"/> the engine's own (fonts, poses, sounds, music).
    /// They are the same folder for the engine's own stories. Reads are cached per workspace.
    /// </summary>
    public sealed class StoryWorkspace
    {
        private readonly ConcurrentDictionary<string, IReadOnlySet<string>> _zipEntries = new();
        private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _clips = new();
        private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, double[]>?> _parts = new();
        private readonly ConcurrentDictionary<string, JsonObject?> _roots = new();
        private JsonObject? _poses;
        private JsonObject? _sounds;

        public StoryWorkspace(string root, string engine)
        {
            Root = Path.GetFullPath(root);
            Engine = Path.GetFullPath(engine);
        }

        public string Root { get; }
        public string Engine { get; }

        /// <summary>The engine checkout above a folder: the one with Tools/Stories/poses.json.</summary>
        public static string FindEngine(string start)
        {
            var folder = Path.GetFullPath(start);
            foreach (var candidate in new[] { folder, Path.Combine(folder, "ManaRenderer") })
            {
                if (File.Exists(Path.Combine(candidate, "Tools", "Stories", "poses.json")))
                {
                    return candidate;
                }
            }
            for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Tools", "Stories", "poses.json")))
                {
                    return dir.FullName;
                }
            }
            throw new DirectoryNotFoundException($"No engine checkout (Tools/Stories/poses.json) at or above {folder}.");
        }

        public string InRoot(string relative) => Path.Combine(Root, relative);

        public string InEngine(string relative) => Path.Combine(Engine, relative);

        /// <summary>A repo path to an asset: the story's root first, then the engine's (Kenney's packs live there).</summary>
        public string AssetPath(string relative)
        {
            var own = InRoot(relative);
            if (File.Exists(own) || Directory.Exists(own))
            {
                return own;
            }
            var engine = InEngine(relative);
            if (File.Exists(engine) || Directory.Exists(engine))
            {
                return engine;
            }
            return own;
        }

        /// <summary>A sound or music file: the story's root first (a game's own), then the engine's (the shared library).</summary>
        public string MediaPath(string path)
        {
            foreach (var root in new[] { Root, Engine })
            {
                var full = Path.Combine(root, path);
                if (File.Exists(full) || Directory.Exists(full))
                {
                    return full;
                }
            }
            return Path.Combine(Root, path);
        }

        /// <summary>A model (repo path or zip: pack path) or a prefab (a Content path, or @Game/...) that the engine can place.</summary>
        public bool AssetExists(string asset)
        {
            if (asset.StartsWith("zip:", StringComparison.Ordinal))
            {
                var (pack, entry) = SplitZip(asset);
                var zip = AssetPath(Path.Combine("Assets", pack));
                return File.Exists(zip) && ZipEntries(zip).Contains(entry);
            }
            if (asset.StartsWith('@') && asset.Contains('/'))
            {
                return File.Exists(GamePath(asset));
            }
            if (asset.EndsWith(".manaprefab", StringComparison.Ordinal))
            {
                return File.Exists(InRoot(Path.Combine("Content", asset)));
            }
            var full = AssetPath(asset);
            return File.Exists(full) || Directory.Exists(full);
        }

        private string GamePath(string asset)
        {
            var slash = asset.IndexOf('/');
            return InRoot(Path.Combine("Games", asset[1..slash], "Content", asset[(slash + 1)..]));
        }

        private static (string Pack, string Entry) SplitZip(string asset)
        {
            var rest = asset[4..];
            var slash = rest.IndexOf('/');
            if (slash < 0)
            {
                return (rest, "");
            }
            return (rest[..slash], rest[(slash + 1)..]);
        }

        public IReadOnlySet<string> ZipEntries(string zipPath)
        {
            return _zipEntries.GetOrAdd(zipPath, path =>
            {
                using var archive = ZipFile.OpenRead(path);
                return archive.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
            });
        }

        /// <summary>The animation clips in a GLB (read from its JSON chunk), or none for anything else.</summary>
        public IReadOnlyList<string> ModelClips(string asset)
        {
            return _clips.GetOrAdd(asset, ReadClips);
        }

        private IReadOnlyList<string> ReadClips(string asset)
        {
            byte[]? data = null;
            try
            {
                if (asset.StartsWith("zip:", StringComparison.Ordinal))
                {
                    var (pack, entry) = SplitZip(asset);
                    using var archive = ZipFile.OpenRead(AssetPath(Path.Combine("Assets", pack)));
                    var found = archive.GetEntry(entry);
                    if (found != null)
                    {
                        using var stream = found.Open();
                        using var memory = new MemoryStream();
                        stream.CopyTo(memory);
                        data = memory.ToArray();
                    }
                }
                else if (asset.EndsWith(".glb", StringComparison.Ordinal))
                {
                    data = File.ReadAllBytes(AssetPath(asset));
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return [];
            }
            if (data == null || data.Length < 20 || data[0] != (byte)'g' || data[1] != (byte)'l' || data[2] != (byte)'T' || data[3] != (byte)'F')
            {
                return [];
            }
            var length = BitConverter.ToInt32(data, 12);
            var gltf = JsonNode.Parse(System.Text.Encoding.UTF8.GetString(data, 20, length));
            return StoryJson.Objects(gltf.Get("animations")).Select(a => StoryJson.Str(a.Get("name")) ?? "").ToList();
        }

        /// <summary>A prefab's root node (a Content path or @Game/...); null when it cannot be read.</summary>
        public JsonObject? PrefabRoot(string? asset)
        {
            if (asset == null)
            {
                return null;
            }
            return _roots.GetOrAdd(asset, ReadRoot);
        }

        private JsonObject? ReadRoot(string asset)
        {
            string path;
            if (asset.StartsWith('@') && asset.Contains('/'))
            {
                path = GamePath(asset);
            }
            else if (asset.EndsWith(".manaprefab", StringComparison.Ordinal))
            {
                path = InRoot(Path.Combine("Content", asset));
            }
            else
            {
                return null;
            }
            try
            {
                return JsonNode.Parse(File.ReadAllText(path)).Get("root") as JsonObject;
            }
            catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// Each node name in a prefab with its local position (the first of a name, breadth first, wins), so poses skip
        /// parts a rig lacks and walk cycles size their stride to its legs; null when it cannot be read.
        /// </summary>
        public IReadOnlyDictionary<string, double[]>? PartPositions(string? asset)
        {
            if (asset == null)
            {
                return null;
            }
            return _parts.GetOrAdd(asset, key =>
            {
                var root = PrefabRoot(key);
                if (root == null)
                {
                    if (key.StartsWith('@') || key.EndsWith(".manaprefab", StringComparison.Ordinal))
                    {
                        // A prefab whose file has no root reads as having no parts, as story.py had it.
                        if (FileFor(key) is { } file && File.Exists(file))
                        {
                            return new Dictionary<string, double[]>();
                        }
                    }
                    return null;
                }
                var positions = new Dictionary<string, double[]>();
                var queue = new Queue<JsonNode?>();
                queue.Enqueue(root);
                while (queue.Count > 0)
                {
                    if (queue.Dequeue() is not JsonObject node)
                    {
                        continue;
                    }
                    var name = StoryJson.Str(node.Get("name")) ?? "";
                    if (!positions.ContainsKey(name))
                    {
                        var position = StoryJson.Point(node.Get("position"));
                        if (position.Length == 0)
                        {
                            position = [0, 0, 0];
                        }
                        positions[name] = position;
                    }
                    foreach (var child in node.Get("children") as JsonArray ?? [])
                    {
                        queue.Enqueue(child);
                    }
                }
                return positions;
            });
        }

        private string? FileFor(string asset)
        {
            if (asset.StartsWith('@') && asset.Contains('/'))
            {
                return GamePath(asset);
            }
            if (asset.EndsWith(".manaprefab", StringComparison.Ordinal))
            {
                return InRoot(Path.Combine("Content", asset));
            }
            return null;
        }

        public IReadOnlySet<string>? PartNames(string? asset)
        {
            var positions = PartPositions(asset);
            if (positions == null)
            {
                return null;
            }
            return positions.Keys.ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>poses.json's poses, with the story's own "poses" added over them: name -> part -> channel -> value.</summary>
        public JsonObject PoseLibrary(JsonObject story)
        {
            _poses ??= (JsonObject)JsonNode.Parse(File.ReadAllText(InEngine("Tools/Stories/poses.json")))!["poses"]!;
            var merged = StoryJson.Clone(_poses);
            if (story.Get("poses") is JsonObject own)
            {
                foreach (var (name, pose) in own)
                {
                    merged[name] = pose?.DeepClone();
                }
            }
            return merged;
        }

        /// <summary>sounds.json's effects by name, with the story's own "soundLibrary" added over them.</summary>
        public Dictionary<string, string> SoundLibrary(JsonObject story)
        {
            _sounds ??= (JsonObject)JsonNode.Parse(File.ReadAllText(InEngine("Tools/Stories/sounds.json")))!["sounds"]!;
            var library = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, path) in _sounds)
            {
                library[name] = StoryJson.Str(path) ?? "";
            }
            if (story.Get("soundLibrary") is JsonObject own)
            {
                foreach (var (name, path) in own)
                {
                    library[name] = StoryJson.Str(path) ?? "";
                }
            }
            return library;
        }
    }
}
