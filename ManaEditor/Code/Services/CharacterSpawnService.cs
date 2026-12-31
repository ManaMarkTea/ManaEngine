using Mana;
using Mana.Code;
using Mana.Code.Animation;
using Mana.Code.Components;
using Mana.Code.Content;
using Mana.Code.Nodes;
using System.IO.Compression;

namespace ManaEditor.Code.Services
{
    // One rigged character model: the zip it lives in plus the entry inside it, or a file of its own with no entry.
    public sealed record CharacterAsset(string FilePath, string? EntryPath, string PackName, string DisplayName)
    {
        public override string ToString() => $"{PackName} / {DisplayName}";
    }

    // Discovers and spawns rigged characters from the Kenney asset packs, read straight out of the
    // zips (no extraction step -- same approach as VoxelFileImportService's zip import).
    //
    // Discovery is by shape rather than by a hardcoded filename, so dropping another pack into Assets
    // picks it up with no code change, as long as it ships GLBs in a "GLB format" folder. A game's own characters are
    // the GLBs in its content's Characters folder, a set named after the game.
    public class CharacterSpawnService : IManaCharacterCast
    {
        public const string FolderName = "Characters";

        private List<CharacterAsset>? _cachedCatalog;
        private int _nextCharacterIndex;

        public string? LastError { get; private set; }
        public IReadOnlyList<ManaStrideMeasurement> LastStrideMeasurements { get; private set; } = Array.Empty<ManaStrideMeasurement>();

        // Mirrors VoxelEditorPanelsView.GetMeshAssetRoots: the working directory differs between a
        // `dotnet run`, a published build and running the exe from bin/, so the packs are probed for
        // rather than assumed.
        private static IEnumerable<string> GetAssetRoots()
        {
            if (Code.Assets.ManaProjectFolder.RootOverride != null)
            {
                yield return Path.Combine(Code.Assets.ManaProjectFolder.RootOverride, "Assets");
            }
            yield return Path.Combine(Environment.CurrentDirectory, "Assets");
            yield return Path.Combine(AppContext.BaseDirectory, "Assets");
            yield return Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Assets");
            yield return Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Assets");
        }

        public IReadOnlyList<CharacterAsset> Catalog => _cachedCatalog ??= BuildCatalog();

        public bool IsAvailable => Catalog.Count > 0;

        public void RefreshCatalog()
        {
            _cachedCatalog = null;
            _characters = null;
            _kit = null;
        }

        private static List<CharacterAsset> BuildCatalog()
        {
            var catalog = new List<CharacterAsset>();
            var seenZips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in GetAssetRoots())
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                foreach (var zipPath in Directory.EnumerateFiles(root, "*.zip"))
                {
                    var fullPath = Path.GetFullPath(zipPath);
                    if (!seenZips.Add(fullPath))
                    {
                        continue;
                    }

                    TryAddPack(catalog, fullPath);
                }
            }

            foreach (var mount in ManaContentMounts.For(ManaEditor.Code.Assets.ManaContentLibrary.Root).Where(mount => !mount.IsMain))
            {
                var folder = Path.Combine(mount.Root, FolderName);
                if (Directory.Exists(folder))
                {
                    catalog.AddRange(Directory.EnumerateFiles(folder, "*.glb")
                        .Select(file => new CharacterAsset(file, null, mount.Name, Path.GetFileNameWithoutExtension(file))));
                }
            }

            return catalog
                .OrderBy(asset => asset.PackName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(asset => asset.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void TryAddPack(List<CharacterAsset> catalog, string zipPath)
        {
            try
            {
                using var archive = ZipFile.OpenRead(zipPath);
                var packName = Path.GetFileNameWithoutExtension(zipPath);

                foreach (var entry in archive.Entries)
                {
                    if (!entry.Name.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // "GLB format" is the Kenney convention; requiring it keeps this from dragging in
                    // the FBX/OBJ copies of the same models that sit alongside it.
                    var directory = Path.GetDirectoryName(entry.FullName)?.Replace('\\', '/') ?? string.Empty;
                    if (!directory.Contains("GLB format", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // A pack can hold props as well as characters (the mini-characters pack ships
                    // canes and wheelchairs next to the people).
                    if (!entry.Name.StartsWith("character", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    catalog.Add(new CharacterAsset(
                        zipPath,
                        entry.FullName,
                        packName,
                        Path.GetFileNameWithoutExtension(entry.Name)));
                }
            }
            catch
            {
                // A locked or malformed archive should not break discovery of the rest.
            }
        }

        // Cycles through every discovered character so repeated spawns produce a varied crowd rather
        // than a stack of identical models.
        public ManaPawnNode? SpawnNextCharacter(
            ManaWorld world,
            Vector3 position,
            ManaPawnController? controller = null,
            bool usePhysics = true,
            float targetHeight = 0.0f)
        {
            var catalog = Catalog;
            if (catalog.Count == 0)
            {
                LastError = "No character packs found in any Assets folder.";
                return null;
            }

            var asset = catalog[_nextCharacterIndex % catalog.Count];
            _nextCharacterIndex++;
            return Spawn(asset, world, position, controller, usePhysics, targetHeight);
        }

        /// <summary>
        /// The character a Player Start asks for, scaled to the height it asks for -- or the next one in the
        /// cycle when it asks for nothing, or for something no pack here provides.
        /// </summary>
        public ManaPawnNode? SpawnFor(ManaPlayerStartNode? start, ManaWorld world, Vector3 position, ManaPawnController? controller = null, bool usePhysics = true)
        {
            // The start's height whichever character it gets, and a metre with no start at all.
            var height = start?.CharacterHeight ?? ManaPlayerStartNode.DefaultCharacterHeight;
            var index = IndexOf(start?.CharacterPack, start?.CharacterName);
            if (index < 0)
            {
                return SpawnNextCharacter(world, position, controller, usePhysics, height);
            }

            return Spawn(Catalog[index], world, position, controller, usePhysics, height);
        }

        // Index of a character in the catalog, or -1. Used to work out where "the next one" is when
        // swapping the character a player is controlling.
        public int IndexOf(string? packName, string? displayName)
        {
            if (packName == null || displayName == null)
            {
                return -1;
            }

            for (var i = 0; i < Catalog.Count; i++)
            {
                if (string.Equals(Catalog[i].PackName, packName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Catalog[i].DisplayName, displayName, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        private List<ManaCharacterId>? _characters;

        public IReadOnlyList<ManaCharacterId> Characters => _characters ??= Catalog.Select(IdOf).ToList();

        private CharacterKit? _kit;

        private CharacterKit Kit => _kit ??= CharacterKit.Read();

        public IReadOnlyList<ManaCharacterSource> Sources => Kit.Usable(Characters);

        private static ManaCharacterId IdOf(CharacterAsset asset) => new(asset.PackName, asset.DisplayName);

        public ManaSkeletalActorNode? Load(ManaCharacterId character, ManaWorld world, ManaScene into)
        {
            if (character.Pack == ManaCharacterMix.Pack)
            {
                try
                {
                    var mixed = Kit.Build(character, this, world, into);
                    if (mixed != null)
                    {
                        TakeLight(mixed);
                    }
                    return mixed;
                }
                catch (Exception exception)
                {
                    LastError = $"Failed to mix character: {exception.Message}";
                    ManaCore.Diagnostics.ManaLog.WriteDiagnostic(LastError);
                    return null;
                }
            }
            var index = IndexOf(character.Pack, character.Name);
            if (index < 0)
            {
                return null;
            }
            try
            {
                return CreateVisual(Catalog[index], world, into, Vector3.One);
            }
            catch (Exception exception)
            {
                LastError = $"Failed to load character: {exception.Message}";
                return null;
            }
        }

        private static ManaSkeletalActorNode? CreateVisual(CharacterAsset asset, ManaWorld world, ManaScene scene, Vector3 scale)
        {
            // Resolve sidecars from the trusted character selected by the level. Never load a path from a peer.
            if (Read(asset, (bytes, name, resolve) => world.LoadFromGltfMemory(bytes, name, resolve, into: scene)) is ManaSkeletalActorNode actor)
            {
                actor.Scale = scale;
                TakeLight(actor);
                return actor;
            }
            return null;
        }

        /// <summary>Loads a character's model from its pack or its own file; null when the pack no longer has it.</summary>
        private static ManaSceneNode? Read(CharacterAsset asset, Func<byte[], string, Func<string, byte[]?>, ManaSceneNode?> load)
        {
            if (asset.EntryPath == null)
            {
                return load(File.ReadAllBytes(asset.FilePath), asset.FilePath, _ => null);
            }
            using var archive = ZipFile.OpenRead(asset.FilePath);
            if (archive.GetEntry(asset.EntryPath) is not { } entry)
            {
                return null;
            }
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return load(memory.ToArray(), entry.FullName, ZipModelSidecars.CreateZipSidecarResolver(archive, entry.FullName));
        }

        // ---- Tuning ----
        /// <summary>A white glow up to this strength is a fill light made for film sets; stronger ones (a visor) are lamps.</summary>
        private const double FillGlow = 0.5;

        /// <summary>
        /// Makes a character take the level's light and shadow like all around it: some packs ask to be shown unlit, and
        /// people made for films carry a glow of their own. On each part's own copy: the prefab keeps its glow.
        /// </summary>
        private static void TakeLight(ManaSceneNode part)
        {
            foreach (var renderer in part.GetComponents<MeshRendererComponent>())
            {
                var from = renderer.Material;
                var tint = from.Emission.Value;
                var fill = from.EmissionStrength > 0.0 && from.EmissionStrength <= FillGlow && from.Emission.TextureValue == null
                    && tint.X >= 0.99f && tint.Y >= 0.99f && tint.Z >= 0.99f;
                if (from.Unlit)
                {
                    var lit = renderer.DynamicMaterial;
                    lit.Unlit = false;
                    // An unlit material leaves these unsaid, which would read as bare metal.
                    lit.Metallic.Value = 0.0f;
                    lit.Roughness.Value = 1.0f;
                }
                if (fill)
                {
                    renderer.DynamicMaterial.EmissionStrength = 0.0;
                }
            }
            foreach (var child in part.Children)
            {
                TakeLight(child);
            }
        }

        public ManaPawnNode? Spawn(
            CharacterAsset asset,
            ManaWorld world,
            Vector3 position,
            ManaPawnController? controller = null,
            bool usePhysics = true,
            float targetHeight = 0.0f)
        {
            LastError = null;

            try
            {
                var loaded = Read(asset, (bytes, name, resolve) => world.LoadFromGltfMemory(
                    bytes,
                    name,
                    resolve,
                    (context, localTransform) => new ManaPawnNode(context, localTransform)));

                if (loaded is not ManaPawnNode pawn)
                {
                    LastError = $"'{asset}' is no longer in '{asset.FilePath}', or has no rig, so it cannot be spawned as a character.";
                    return null;
                }

                TakeLight(pawn);
                pawn.Components.Add(new Mana.Code.Components.ManaPawnAudioComponent(pawn));
                pawn.Name = asset.DisplayName;
                pawn.SourcePackName = asset.PackName;
                pawn.Cast = this;
                pawn.Character = IdOf(asset);
                pawn.MarkRig();
                pawn.CreateVisual = scene =>
                {
                    var visual = Load(pawn.Character, world, scene);
                    if (visual != null)
                    {
                        visual.Scale = pawn.Scale;
                    }
                    return visual;
                };

                // Kept at the model's own size, so a character in Play is the same size as the same model
                // placed at 1x in the editor. Kenney's run from 0.7 units tall (mini) to 2.7 (blocky), so the
                // speeds and jump are scaled to match rather than left tuned for one height.
                // A level built for a particular height asks for it: without this a model under a metre tall
                // (the mini-dungeon hero) would jump a third of what the course was built for.
                if (targetHeight > 0.0f)
                {
                    pawn.TryNormalizeHeight(targetHeight);
                }

                pawn.ScaleLocomotionToHeight();
                pawn.GroundHeight = position.Y;
                pawn.Position = position;

                // Must run after the height normalisation above: the measured speeds are in world
                // units, so they only mean anything once the pawn's final scale is set.
                //
                // Measured but deliberately not adopted (see ManaPawnNode.ApplyCalibratedSpeeds, which
                // the inspector still offers): the pawn keeps its own WoW-tuned speeds, and these
                // measurements are what MatchAnimationToSpeed retimes the clips against to keep the
                // feet planted at them. Adopting them instead left the character walking at whatever
                // pace its clips happened to be authored at, which is what made it feel slow.
                LastStrideMeasurements = pawn.CalibrateLocomotionClips();
                pawn.TryGetBindPoseHeight(out var spawnedHeight);
                Console.WriteLine($"Character: {asset.PackName}/{asset.DisplayName}, {spawnedHeight * pawn.Scale.Y:0.00} m tall (scale {pawn.Scale.Y:0.###}), walk {pawn.WalkSpeed:0.0} m/s, run {pawn.RunSpeed:0.0}, jump {pawn.JumpHeight:0.0} m");

                // Physics last: the capsule is sized from the pawn's final rendered height and spawned
                // at its final position, so both have to be settled first.
                if (usePhysics)
                {
                    pawn.EnablePhysics();
                    pawn.RespawnPoint = position;
                }

                pawn.UpdateTransform();

                controller?.Register(pawn);
                return pawn;
            }
            catch (Exception exception)
            {
                LastError = $"Failed to spawn character: {exception.Message}";
                return null;
            }
        }
    }
}
