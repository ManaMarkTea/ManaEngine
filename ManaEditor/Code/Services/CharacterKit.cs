using System.Text.Json;
using Mana;
using Mana.Code;
using Mana.Code.Components;
using Mana.Code.Content;
using Mana.Code.Models;
using Mana.Code.Nodes;
using ManaCore.Diagnostics;
using ManaEditor.Code.Assets;

namespace ManaEditor.Code.Services
{
    /// <summary>
    /// Puts characters together from others' heads, torsos, arms and legs. The skeleton and its clips are always a blocky
    /// character's, built of a mesh a limb, so any piece can hang on any limb and moves with it. What can be mixed is
    /// listed in <c>CharacterParts.json</c>, in the engine's Content folder and in each game's own: a blocky character
    /// ("model"), or a person made as a prefab with "Head", "Left Arm" and "Left Leg" groups ("prefab").
    /// </summary>
    public sealed class CharacterKit
    {
        public const string FileName = "CharacterParts.json";

        private sealed record Entry(ManaCharacterSource Source, ManaCharacterId Model, string? Prefab);

        // The limbs of each slot, by the blocky rig's names. Its left is +X; a prefab person's left is -X.
        private static readonly Dictionary<ManaCharacterSlot, string[]> Limbs = new()
        {
            [ManaCharacterSlot.Head] = ["head"],
            [ManaCharacterSlot.Torso] = ["torso"],
            [ManaCharacterSlot.Arms] = ["arm-left", "arm-right"],
            [ManaCharacterSlot.Legs] = ["leg-left", "leg-right"],
        };

        // ---- Tuning ----
        // How a prefab person's piece goes on a blocky limb, in the limb's own space: they are stockier, with shorter legs.
        private static readonly Dictionary<string, (string Group, Vector3 Scale, Vector3 Offset)> Fits = new()
        {
            ["head"] = ("Head", new Vector3(9.3f), new Vector3(0.0f, 4.0f, 0.0f)),
            ["torso"] = ("", new Vector3(1.0f, 1.084f, 1.0f), new Vector3(0.0f, -0.3f, 0.0f)),
            ["arm-left"] = ("Right Arm", new Vector3(1.35f, 1.16f, 0.85f), new Vector3(0.19f, 0.0f, 0.0f)),
            ["arm-right"] = ("Left Arm", new Vector3(1.35f, 1.16f, 0.85f), new Vector3(-0.19f, 0.0f, 0.0f)),
            ["leg-left"] = ("Right Leg", new Vector3(1.03f, 1.71f, 0.9f), Vector3.Zero),
            ["leg-right"] = ("Left Leg", new Vector3(1.03f, 1.71f, 0.9f), Vector3.Zero),
        };

        private readonly List<Entry> _entries = new();
        private IReadOnlyList<ManaCharacterSource>? _usable;

        public static CharacterKit Read()
        {
            var kit = new CharacterKit();
            foreach (var mount in ManaContentMounts.For(ManaContentLibrary.Root))
            {
                var file = Path.Combine(mount.Root, FileName);
                if (!File.Exists(file))
                {
                    continue;
                }
                try
                {
                    kit.Add(File.ReadAllText(file));
                }
                catch (Exception exception) when (exception is JsonException or IOException or KeyNotFoundException or InvalidOperationException)
                {
                    ManaLog.WriteDiagnostic($"Character parts '{file}' could not be read: {exception.Message}");
                }
            }
            return kit;
        }

        public void Add(string json)
        {
            using var document = JsonDocument.Parse(json);
            foreach (var item in document.RootElement.GetProperty("sources").EnumerateArray())
            {
                var key = item.GetProperty("key").GetString()!;
                if (_entries.Any(entry => entry.Source.Key == key))
                {
                    ManaLog.WriteDiagnostic($"Character parts: a second '{key}' is left out.");
                    continue;
                }
                var tags = item.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()!).ToList();
                var source = new ManaCharacterSource(key, item.GetProperty("name").GetString()!, item.GetProperty("skin").GetString()!, tags);
                var model = default(ManaCharacterId);
                if (item.TryGetProperty("model", out var named))
                {
                    model = ManaCharacterId.Parse(named.GetString());
                }
                string? prefab = null;
                if (item.TryGetProperty("prefab", out var path))
                {
                    prefab = path.GetString();
                }
                _entries.Add(new Entry(source, model, prefab));
            }
            _usable = null;
        }

        /// <summary>Those whose model or prefab is really here: a packaged game carries only some.</summary>
        public IReadOnlyList<ManaCharacterSource> Usable(IReadOnlyList<ManaCharacterId> characters)
        {
            if (_usable != null)
            {
                return _usable;
            }
            var usable = _entries.Where(entry =>
            {
                if (entry.Prefab == null)
                {
                    return characters.Contains(entry.Model);
                }
                return ManaPrefabs.Spawner != null && ManaContentMounts.FullPath(ManaContentLibrary.Root, entry.Prefab) is { } file && File.Exists(file);
            }).Select(entry => entry.Source).ToList();
            // Without a blocky character there is no skeleton to hang anything on.
            if (!_entries.Any(entry => entry.Prefab == null && usable.Contains(entry.Source)))
            {
                usable.Clear();
            }
            ManaLog.WriteDiagnostic($"Character parts: {usable.Count} of {_entries.Count} characters can be mixed.");
            return _usable = usable;
        }

        public ManaSkeletalActorNode? Build(ManaCharacterId character, IManaCharacterCast cast, ManaWorld world, ManaScene into)
        {
            if (ManaCharacterMix.Parts(character) is not { } keys || !cast.Has(character))
            {
                return null;
            }
            var entries = keys.Select(key => _entries.First(entry => entry.Source.Key == key)).ToArray();
            var skeleton = entries.FirstOrDefault(entry => entry.Prefab == null)
                ?? _entries.First(entry => entry.Prefab == null && cast.Characters.Contains(entry.Model));
            if (cast.Load(skeleton.Model, world, into) is not { } rig)
            {
                return null;
            }
            // Each source once, however many of its pieces are used.
            var spare = new ManaScene(rig.Context) { Name = "Character parts" };
            foreach (var used in entries.Select((entry, slot) => (Entry: entry, Slot: (ManaCharacterSlot)slot)).GroupBy(item => item.Entry))
            {
                if (used.Key == skeleton)
                {
                    continue;
                }
                var limbs = used.SelectMany(item => Limbs[item.Slot]);
                if (used.Key.Prefab is { } prefab)
                {
                    HangPrefab(rig, prefab, limbs, spare);
                }
                else if (cast.Load(used.Key.Model, world, spare) is { } donor)
                {
                    // Found first: the head and arms hang on the torso, which gives them up when it goes over.
                    foreach (var (limb, piece) in limbs.Select(limb => (limb, ManaPrefabs.Find(donor, limb))).ToList())
                    {
                        if (piece != null && ManaPrefabs.Find(rig, limb) is { } bone)
                        {
                            Bare(bone);
                            Hang(bone, piece);
                        }
                    }
                }
            }
            // The pieces were just moved: measuring the character reads where they are now.
            rig.UpdateTransform();
            return rig;
        }

        private static void HangPrefab(ManaSkeletalActorNode rig, string prefab, IEnumerable<string> limbs, ManaScene spare)
        {
            if (ManaPrefabs.Spawn(rig.Context, spare, prefab, Matrix4x4.Identity) is not { } person)
            {
                return;
            }
            // The prefab's own root may sit under the node that places it: the body is whatever holds the head.
            if (ManaPrefabs.Find(person, "Head")?.Parent is not { } body)
            {
                ManaLog.WriteDiagnostic($"Character parts: '{prefab}' has no Head group.");
                ManaPrefabs.Despawn(person);
                return;
            }
            var pieces = new List<(ManaSceneNode Pivot, List<ManaSceneNode> Nodes)>();
            foreach (var limb in limbs)
            {
                if (ManaPrefabs.Find(rig, limb) is not { } bone)
                {
                    continue;
                }
                var (group, scale, offset) = Fits[limb];
                List<ManaSceneNode> nodes;
                if (group.Length == 0)
                {
                    // Everything not in a limb's group: the clothes on the body.
                    nodes = body.Children.Where(child => !Fits.Values.Any(fit => fit.Group == child.Name)).ToList();
                }
                else
                {
                    nodes = body.Children.FirstOrDefault(child => child.Name == group)?.Children.ToList() ?? [];
                }
                Bare(bone);
                var pivot = new ManaSceneNode(rig.Context, Matrix4x4.Identity) { Name = $"{limb} piece", Scale = scale, Position = offset };
                bone.AddChild(pivot);
                pieces.Add((pivot, nodes));
            }
            foreach (var (pivot, nodes) in pieces)
            {
                foreach (var node in nodes)
                {
                    pivot.AddChild(node);
                }
            }
            // What is left of the person goes, with any scripts and colliders.
            ManaPrefabs.Despawn(person);
        }

        // Takes a limb's own mesh off it; the limbs hanging on it stay.
        private static void Bare(ManaSceneNode bone)
        {
            foreach (var renderer in bone.GetComponents<MeshRendererComponent>().ToList())
            {
                bone.Components.Remove(renderer);
            }
        }

        // Another blocky character's limb, without the limbs that hang on it.
        private static void Hang(ManaSceneNode bone, ManaSceneNode piece)
        {
            foreach (var child in piece.Children.ToList())
            {
                piece.RemoveChild(child);
            }
            piece.Name = $"{bone.Name} piece";
            piece.Position = Vector3.Zero;
            piece.Rotation = Vector3.Zero;
            piece.Scale = Vector3.One;
            bone.AddChild(piece);
        }
    }
}
