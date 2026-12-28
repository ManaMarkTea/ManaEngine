using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mana;
using Mana.Code.Levels;
using Mana.Code.Nodes;
using Mana.Code.UI;
using ManaEditor.Code.Assets;
using ManaEditor.Code.GridMaps;
using ManaEditor.Code.Levels;

namespace ManaEditor.Code.UI
{
    public sealed record PrefabPropertyChoice(string Label, string NodeId, string? ComponentId, string Property);

    public sealed class ProjectAssetViewModel
    {
        private static readonly ConditionalWeakTable<ManaWorld, ProjectAssetViewModel> Models = new();
        public static ProjectAssetViewModel For(ManaWorld world, VoxelEditorViewModel? editor = null)
        {
            var model = Models.GetValue(world, w => new ProjectAssetViewModel(w));
            model._editor = editor ?? model._editor;
            return model;
        }

        private readonly ManaWorld _world;
        public EditorAssetServices Assets => EditorAssetServices.For(_world);
        private string ContentRoot => ManaContentLibrary.RootFor(_world);
        private VoxelEditorViewModel? _editor;
        private List<ManaScene>? _savedScenes;
        private ManaScene? _savedDefault;
        private ManaScene? _savedActive;
        private EditorSelectionSnapshot _savedSelection;
        private SceneNodeTransformState? _savedCamera;
        private ManaScene? _editingScene;
        private ManaPrefab? _editingAsset;
        private string? _editingPath;
        private IReadOnlyList<ManaContentEntry>? _entries;
        private string? _sourceOnOpen;

        // The editor room's walls, ceiling and coves: a prefab is edited on the floor alone, like Unity's prefab stage.
        private static readonly HashSet<string> RoomOnlyNames = new(StringComparer.Ordinal)
        {
            "Grid Plane Ceiling", "Grid Plane YX", "Grid Plane ZY", "Grid Plane YX Far", "Grid Plane ZY Far",
            "Grid Cove X0-Z0", "Grid Cove X0-ZFar", "Grid Cove XFar-ZFar", "Grid Cove XFar-Z0"
        };

        private ProjectAssetViewModel(ManaWorld world) { _world = world; }
        public bool IsEditing => _editingAsset != null;
        public string EditingName => _editingAsset?.Name ?? string.Empty;
        public string Status { get; private set; } = string.Empty;
        public object Token { get; private set; } = new();
        public string AssetName { get; set; } = "New Prefab";
        public string Search { get; set; } = string.Empty;
        public string Folder { get; set; } = string.Empty;
        public string Kind { get; set; } = "All";
        public bool IncludeGenerator { get; set; }
        public IReadOnlyList<ManaContentEntry> Entries
        {
            get
            {
                if (_entries == null)
                {
                    try { _entries = ManaContentLibrary.List(ContentRoot); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        Status = exception.Message;
                        _entries = [];
                    }
                }
                return _entries;
            }
        }
        public ManaPrefab? EditingAsset => _editingAsset;

        /// <summary>While a prefab is open, the one scene the Outliner shows: the prefab's own, as Unity's prefab stage.</summary>
        public IReadOnlyList<ManaScene>? EditingScenes { get; private set; }
        public ManaSceneNode? Selected => _world.Selection.SelectedNode;
        public ManaSceneNode? SelectedInstance => ManaPrefabRuntime.InstanceRoot(Selected);
        public bool CanEdit => _editor?.Levels.IsPlaying != true && (_editor == null || _editor.Levels.Host == null || _editor.Levels.CanPlay || IsEditing);

        public void Run(Action action)
        {
            try
            {
                if (!CanEdit)
                {
                    throw new InvalidOperationException("Stop play and wait for loading to finish before editing project assets.");
                }
                lock (_world.SceneLock)
                {
                    action();
                }
                Token = new object();
            }
            catch (Exception exception)
            {
                Status = exception.Message;
            }
        }

        /// <summary>
        /// An asset's tooltip: its name, what it is (and for a variant, what it is made from), how many parts it
        /// has, how many are placed, and where it lives -- facts, not instructions.
        /// </summary>
        public string Describe(ManaContentEntry entry)
        {
            var folder = Path.GetDirectoryName(entry.RelativePath) ?? "";
            if (entry.Kind != "Prefab")
            {
                return $"{entry.Name}\n{entry.Kind} \u00b7 {folder}";
            }

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(entry.Path));
                var json = document.RootElement;
                var id = json.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
                var kind = json.TryGetProperty("base", out var baseElement) && baseElement.ValueKind == JsonValueKind.Object
                    && baseElement.TryGetProperty("assetPath", out var basePath)
                    ? $"Variant of {Path.GetFileNameWithoutExtension(basePath.GetString())}"
                    : json.TryGetProperty("root", out var root) ? $"Prefab \u00b7 {Parts(root)} part{(Parts(root) == 1 ? "" : "s")}" : "Prefab";
                var scenes = _savedScenes ?? _world.Scenes;
                var placed = id == null ? 0 : scenes.SelectMany(s => s.Children).SelectMany(ManaPrefabRuntime.Walk).Count(n => n.PrefabLink?.AssetId == id);
                return $"{entry.Name}\n{kind} \u00b7 {placed} placed \u00b7 {folder}";
            }
            catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
            {
                return $"{entry.Name}\n{exception.Message}";
            }

            static int Parts(JsonElement node) => 1 + (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array
                ? children.EnumerateArray().Sum(Parts)
                : 0);
        }

        public void Refresh() => Run(() => { _entries = ManaContentLibrary.List(ContentRoot); Status = $"{_entries.Count} project assets."; });

        public string? SelectedAsset { get; set; }
        public bool CanCreatePrefab(ManaSceneNode node) => CanEdit && (!IsEditing || node.Parent != null)
            && !node.IsEditorTransient && ManaPrefabRuntime.InstanceRoot(node) == null
            && SceneEditorOperations.FindOwningScene(_world, node) != null;

        public void CreatePrefab(ManaSceneNode node)
        {
            if (!CanCreatePrefab(node)) { return; }
            EditorSelectionSnapshot.SelectNode(_world.Selection, node, true);
            var name = string.Concat((node.Name ?? "Prefab").Split(ManaCore.Assets.ManaFileNames.InvalidChars)).Trim().Trim('.');
            if (name.Length == 0) { name = "Prefab"; }
            AssetName = name;
            for (var suffix = 2; File.Exists(Path.Combine(ContentRoot, "Prefabs", AssetName + ManaPrefab.Extension)); suffix++)
            {
                AssetName = $"{name} {suffix}";
            }
            CreatePrefab();
            ManaUi.EditorWorkspace.RequestPanel(_world, "project");
        }

        public void RequestPlacement(string path) => Run(() =>
        {
            if (IsEditing && Path.GetExtension(path) != ManaPrefab.Extension)
            {
                throw new InvalidOperationException("Choose a prefab to nest in the current asset.");
            }
            if (Path.GetExtension(path) == ManaPrefab.Extension)
            {
                ManaPrefab.Load(path, ContentRoot);
            }
            ManaUi.MeshImportRequests.RequestPlacement(path);
            Status = "Move into the viewport and click to place. Escape cancels.";
        });

        /// <summary>Whether an asset of this kind goes into the scene by dragging or Place: a prefab, a sprite sheet, a 9-slice.</summary>
        public static bool CanPlace(ManaContentEntry entry) =>
            entry.Kind == ManaContentKinds.Prefab.Name || entry.Kind == ManaContentKinds.SpriteSheet.Name || entry.Kind == ManaContentKinds.Slice.Name;

        /// <summary>A new, blank asset of the kind, in its usual folder under a name not yet taken, opened in its editor.</summary>
        public void CreateAsset(ManaContentKind kind) => Run(() =>
        {
            if (kind.Blank == null)
            {
                throw new InvalidOperationException($"A {kind.Name} is made from something, not from nothing.");
            }
            var name = $"New {kind.Name}";
            for (var suffix = 2; File.Exists(Path.Combine(ContentRoot, kind.Folder, name + kind.Extension)); suffix++)
            {
                name = $"New {kind.Name} {suffix}";
            }
            var path = ManaContentLibrary.NewPath(name, kind.Folder, kind.Extension, ContentRoot);
            Mana.Code.Content.ManaContentAssets.Save(kind.Blank(name), path);
            _entries = ManaContentLibrary.List(ContentRoot);
            SelectedAsset = path;
            OpenAsset(path);
            Status = $"Made {name} in {kind.Folder}.";
        });

        /// <summary>Opens an asset in its own editor window: a sheet or a slice in the sprite editor, rules in the Generator.</summary>
        public void OpenAsset(string path)
        {
            var kind = ManaContentKinds.ForPath(path);
            if (kind == ManaContentKinds.SpriteSheet || kind == ManaContentKinds.Slice)
            {
                ManaUi.SpriteAssetEditing.Open(path);
            }
            else if (kind == ManaContentKinds.UiLayout)
            {
                if (ManaUi.UiDesignerDocument.TryOpen(path, out var problem))
                {
                    ManaUi.EditorWorkspace.RequestPanel(_world, ManaUi.UiDesignerManaView.PanelId);
                }
                else
                {
                    Status = $"Could not open {Path.GetFileName(path)}: {problem}";
                }
            }
            else if (kind == ManaContentKinds.Generator)
            {
                if (GridMapWfcEditing.TryOpen(path, out var error))
                {
                    GridMapWfcEditing.WindowOpen = true;
                }
                else
                {
                    Status = error ?? "The rules could not be opened.";
                }
            }
            else if (kind == ManaContentKinds.Prefab)
            {
                OpenPrefab(path);
            }
        }

        public ManaSceneNode InstantiateForPlacement(string path)
        {
            if (!CanEdit) { throw new InvalidOperationException("Stop play before placing a prefab."); }
            var asset = ManaPrefab.Load(path, ContentRoot);
            if (_editingAsset != null)
            {
                asset.CheckDependencies([_editingAsset.Id], ContentRoot);
            }
            var scene = _editingScene ?? _editor?.ActiveScene;
            if (scene == null || !_world.Scenes.Contains(scene))
            {
                scene = _world.Scenes.Contains(_world.DefaultScene) ? _world.DefaultScene : _world.Scenes.FirstOrDefault();
            }
            if (scene == null)
            {
                scene = new ManaScene(_world.Context) { Name = "Scene" };
                _world.Scenes.Add(scene);
                _world.DefaultScene = scene;
            }
            return ManaPrefabRuntime.Instantiate(_world.Context, scene, new ManaLevelNode
            {
                Name = asset.Name, Kind = ManaLevelSourceKind.Prefab,
                Prefab = new ManaPrefabReference { AssetId = asset.Id, AssetPath = ManaContentLibrary.Reference(path, ContentRoot) }
            });
        }

        public void DeleteAsset(string path) => Run(() =>
        {
            var full = ManaProjectFolder.CanonicalPath(path);
            if (!full.StartsWith(ManaProjectFolder.CanonicalPath(ContentRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !Entries.Any(entry => string.Equals(ManaProjectFolder.CanonicalPath(entry.Path), full, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Choose an asset inside Content.");
            }
            if (_editingPath != null && string.Equals(ManaProjectFolder.CanonicalPath(_editingPath), full, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Close this prefab before deleting its source.");
            }
            File.Delete(full);
            SelectedAsset = null;
            _entries = ManaContentLibrary.List(ContentRoot);
            Status = $"Deleted {Path.GetFileNameWithoutExtension(full)}. Placed instances remain in the world.";
        });

        /// <summary>
        /// Makes a variant of a prefab beside it -- "Lamp Variant" -- holding no changes yet, and opens it to edit.
        /// Whatever is changed and saved there is all the variant keeps; the rest follows its base.
        /// </summary>
        public void CreateVariant(string path) => Run(() =>
        {
            if (IsEditing)
            {
                throw new InvalidOperationException("Finish editing this prefab before making a variant.");
            }

            var source = ManaPrefab.Load(path, ContentRoot);
            // Beside its source, in whichever content folder that is (a game's own included).
            var folder = Mana.Code.Content.ManaContentMounts.RelativePath(ContentRoot, Path.GetDirectoryName(Path.GetFullPath(path))!);
            var name = $"{source.Name} Variant";
            for (var suffix = 2; File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, name + ManaPrefab.Extension)); suffix++)
            {
                name = $"{source.Name} Variant {suffix}";
            }

            var variantPath = ManaContentLibrary.NewPath(name, folder, ManaPrefab.Extension, ContentRoot);
            ManaPrefab.CreateVariant(source, path, name, ContentRoot).Save(variantPath);
            Assets.Thumbnails?.ForceRefresh(variantPath);
            _entries = ManaContentLibrary.List(ContentRoot);
            Status = $"Made {name}, a variant of {source.Name}. Edit it and save: only what you change is kept.";
        });

        public void CreatePrefab() => Run(() =>
        {
            var node = Selected ?? throw new InvalidOperationException("Select a node or group to create a prefab.");
            if (IsEditing && node.Parent == null)
            {
                throw new InvalidOperationException("Select a child of the prefab root to turn into a linked asset.");
            }
            if (ManaPrefabRuntime.InstanceRoot(node) != null)
            {
                throw new InvalidOperationException("Unpack the existing instance before turning any of its nodes into another prefab.");
            }
            var root = ManaLevelCapture.CaptureSubtree(node);
            var path = ManaContentLibrary.NewPath(AssetName, "Prefabs", ManaPrefab.Extension, ContentRoot);
            root.Position = [0, 0, 0];
            root.Rotation = [0, 0, 0];
            root.Scale = [1, 1, 1];
            var asset = new ManaPrefab { Name = AssetName.Trim(), Root = root };
            asset.Save(path, ContentRoot);
            Assets.Thumbnails?.ForceRefresh(path);
            // Convert in place: existing selection, node data and components are retained beneath the link.
            var scene = SceneEditorOperations.FindOwningScene(_world, node) ?? throw new InvalidOperationException("Select a node in the world.");
            var parent = node.Parent;
            var siblings = parent?.Children ?? scene.Children;
            var before = SceneNodeTransformState.Capture(node);
            var wrapper = new ManaSceneNode(_world.Context, Matrix4x4.Identity)
            {
                Name = asset.Name, Position = node.Position, Rotation = node.Rotation, Scale = node.Scale,
                Parent = parent, LevelSource = new ManaLevelSource { Kind = ManaLevelSourceKind.Prefab },
                PrefabLink = new ManaPrefabLink
                {
                    AssetId = asset.Id, AssetPath = ManaContentLibrary.Reference(path, ContentRoot),
                    BaselineJson = JsonSerializer.Serialize(root, ManaLevel.SerializerOptions)
                }
            };
            Link();
            // The same node goes in and out of the instance, so the steps before this one still undo. The file stays.
            _editor?.History.Record($"Make Prefab {asset.Name}", Unlink, Link);
            _entries = ManaContentLibrary.List(ContentRoot);
            Status = $"Created {asset.Name}; selected object is now a linked instance.";

            void Link()
            {
                lock (_world.SceneLock)
                {
                    siblings[siblings.IndexOf(node)] = wrapper;
                    wrapper.Children.Add(node);
                    node.Parent = wrapper;
                    new SceneNodeTransformState(Vector3.Zero, Vector3.Zero, Vector3.One).Apply(node);
                    wrapper.UpdateTransform();
                }

                EditorSelectionSnapshot.SelectNode(_world.Selection, wrapper, true);
            }

            void Unlink()
            {
                lock (_world.SceneLock)
                {
                    siblings[siblings.IndexOf(wrapper)] = node;
                    wrapper.Children.Remove(node);
                    node.Parent = parent;
                    before.Apply(node);
                }

                EditorSelectionSnapshot.SelectNode(_world.Selection, node, true);
            }
        });

        // Keep the preview at scene level until committed so cancelling it cannot affect the asset.
        internal void ParentPlacedPrefab(ManaSceneNode placed)
        {
            if (_editingScene == null || _editingAsset == null)
            {
                return;
            }
            var root = _editingScene.Children.FirstOrDefault(n => n.AuthoredId == _editingAsset.Root.Id);
            if (root != null)
            {
                SceneEditorOperations.MoveNode(_world, _world.Selection, placed, _editingScene, root, root.Children.Count);
            }
        }

        public void Place(string path, Vector3? position = null) => Run(() =>
        {
            var root = InstantiateForPlacement(path);
            root.Position = position ?? (_world.CameraNode is { } camera ? camera.Position + camera.Forward * 5 : Vector3.Zero);
            root.UpdateTransform();
            ParentPlacedPrefab(root);
            _editor?.History.Clear();
            EditorSelectionSnapshot.SelectNode(_world.Selection, root, true);
            Status = root.Children.Count == 0 ? "Prefab reference placed, but its source could not be loaded." : $"Placed {root.Name}.";
        });

        public void OpenPrefab(string path) => Run(() =>
        {
            if (IsEditing)
            {
                throw new InvalidOperationException("Save and close, or discard the current prefab edit first.");
            }
            var asset = ManaPrefab.Load(path, ContentRoot);
            var scene = new ManaScene(_world.Context) { Name = $"Prefab: {asset.Name}" };
            var result = ManaLevelLoader.Load(new ManaLevel { Nodes = [asset.Root] }, _world.Context, scene, false);
            if (result.Warnings.Count > 0 || scene.Children.Count != 1)
            {
                foreach (var node in scene.Children) { ManaPrefabRuntime.Destroy(node); }
                throw new InvalidDataException(string.Join("\n", result.Warnings));
            }
            _savedScenes = _world.Scenes.ToList();
            _savedDefault = _world.DefaultScene;
            _savedActive = _editor?.ActiveScene;
            _savedSelection = EditorSelectionSnapshot.Capture(_world.Selection);
            _savedCamera = _world.CameraNode == null ? null : SceneNodeTransformState.Capture(_world.CameraNode);
            // Retain camera and editor helpers in a separate scene; authored level content is isolated.
            var helpers = new ManaScene(_world.Context) { Name = "Editor" };
            helpers.Children.AddRange(_savedScenes.SelectMany(s => s.Children).Where(n => n.LevelSource == null && !RoomOnlyNames.Contains(n.Name ?? "")));

            _world.Scenes = [helpers, scene];
            _world.DefaultScene = scene;
            _editingScene = scene;
            EditingScenes = [scene];
            _editingAsset = asset;
            _editingPath = path;
            _sourceOnOpen = File.ReadAllText(path);
            _editor?.AttachScene(_world.Context, scene);
            _editor?.ResetVoxelLayersAfterLevelChange();
            _editor?.History.Clear();
            EditorSelectionSnapshot.SelectNode(_world.Selection, scene.Children[0], true);
            // A three-quarter view from above, so the prefab is seen standing on the floor, then framed whole.
            scene.Children[0].UpdateTransform();
            if (_world.CameraNode != null)
            {
                _world.CameraNode.Rotation = new Vector3(-25.0f.ToRadians(), 35.0f.ToRadians(), 0.0f);
            }
            _world.MainCamera?.TryFrameSelection(null, scene.Children[0]);
            Status = $"Editing {asset.Name}. Save updates its placed instances; Discard returns to the level.";
        });

        public void SavePrefab(bool close = false) => Run(() =>
        {
            if (_editingAsset == null || _editingScene == null || _editingPath == null)
            {
                return;
            }
            if (File.ReadAllText(_editingPath) != _sourceOnOpen)
            {
                throw new IOException("The prefab changed on disk while being edited. Discard and reopen it before saving.");
            }
            var roots = _editingScene.Children.Where(n => n.LevelSource != null).ToList();
            if (roots.Count != 1)
            {
                throw new InvalidDataException("A prefab needs exactly one root. Parent new objects beneath its root in the Outliner.");
            }
            var root = ManaLevelCapture.CaptureSubtree(roots[0]);
            if (root.Id != _editingAsset.Root.Id)
            {
                throw new InvalidDataException("Keep the prefab's original root so instances and exposed properties retain their identity.");
            }
            _editingAsset.Root = root;
            _editingAsset.Save(_editingPath);
            Assets.Thumbnails?.ForceRefresh(_editingPath);
            _sourceOnOpen = File.ReadAllText(_editingPath);
            var id = _editingAsset.Id;
            var name = _editingAsset.Name;
            if (close)
            {
                CloseEditing();
            }
            var scenes = _savedScenes ?? _world.Scenes;
            RefreshInstances(id, scenes);
            _entries = ManaContentLibrary.List(ContentRoot);
            Status = $"Saved {name}; placed instances updated.";
        });

        public void DiscardEditing() => Run(() => { CloseEditing(); Status = "Returned to the level."; });

        private void CloseEditing()
        {
            if (_savedScenes == null)
            {
                return;
            }
            foreach (var root in _editingScene?.Children ?? []) { ManaPrefabRuntime.Destroy(root); }
            _world.Scenes = _savedScenes;
            _world.DefaultScene = _savedDefault!;
            _editor?.AttachScene(_world.Context, _savedActive ?? _savedDefault!);
            _editor?.ResetVoxelLayersAfterLevelChange();
            if (_savedCamera.HasValue && _world.CameraNode != null)
            {
                _savedCamera.Value.Apply(_world.CameraNode);
            }
            _savedSelection.Apply(_world.Selection, true);
            _savedScenes = null;
            _editingScene = null;
            EditingScenes = null;
            _editingAsset = null;
            _editingPath = null;
            _editor?.History.Clear();
        }

        private void RefreshInstances(string id, List<ManaScene> scenes)
        {
            // Resolution needs the owning scenes, including those temporarily hidden by prefab editing.
            var visible = _world.Scenes;
            try
            {
                _world.Scenes = scenes;
                var instances = scenes.SelectMany(s => s.Children).SelectMany(ManaPrefabRuntime.Walk)
                    .Where(n => n.PrefabLink?.AssetId == id).ToList();
                foreach (var instance in instances)
                {
                    var selected = _savedSelection.Node;
                    var wasSelected = selected != null && ManaPrefabRuntime.Walk(instance).Contains(selected);
                    var replacement = ManaPrefabRuntime.Replace(instance, ManaPrefabRuntime.CaptureReference(instance));
                    if (wasSelected)
                    {
                        _savedSelection = new(null, ManaPrefabRuntime.Walk(replacement).FirstOrDefault(n => ManaPrefabRuntime.SameInstance(n, selected!)) ?? replacement, null);
                    }
                }
                _editor?.History.Clear();
            }
            finally { _world.Scenes = visible; }
        }

        public void RefreshSelected() => Run(() =>
        {
            var root = SelectedInstance ?? throw new InvalidOperationException("Select a prefab instance.");
            ManaPrefabRuntime.Replace(root, ManaPrefabRuntime.CaptureReference(root));
            _editor?.History.Clear();
            Status = "Instance refreshed from its source.";
        });

        public void Revert(ManaSceneNode root, ManaPrefabProperty? property = null) => Run(() =>
        {
            root = Live(root);
            var link = root.PrefabLink ?? throw new InvalidOperationException("Select a prefab instance.");
            var reference = property == null
                ? new ManaPrefabReference { AssetId = link.AssetId, AssetPath = link.AssetPath }
                : ManaPrefabRuntime.CaptureReference(root);
            if (property != null)
            {
                var path = PropertyPath(property);
                reference.Overrides.RemoveAll(o => o.Path.SequenceEqual(path));
            }
            ManaPrefabRuntime.Replace(root, reference);
            _editor?.History.Clear();
            Status = "Reverted prefab overrides.";
        });

        public void RevertOverride(ManaSceneNode root, ManaPrefabOverride change, string? selectId = null) => Run(() =>
        {
            root = Live(root);
            var reference = ManaPrefabRuntime.CaptureReference(root);
            reference.Overrides.RemoveAll(o => o.Path.Take(change.Path.Length).SequenceEqual(change.Path));
            var replacement = ManaPrefabRuntime.Replace(root, reference);
            _editor?.History.Clear();
            Reselect(replacement, selectId);
            Status = "Reverted override.";
        });

        /// <summary>What the variant open for editing changes from its base, as it stands in the scene now.</summary>
        public List<ManaPrefabOverride> VariantOverrides()
        {
            var root = _editingScene?.Children.FirstOrDefault(n => n.LevelSource != null);
            if (_editingAsset?.BaseRoot is not { } baseRoot || root == null)
            {
                return [];
            }

            return ManaPrefabOverrides.Diff(ManaPrefabOverrides.Flatten(baseRoot), ManaPrefabOverrides.Flatten(ManaLevelCapture.CaptureSubtree(root)));
        }

        /// <summary>Puts one of the open variant's values back to its base's, rebuilding the tree it is edited in.</summary>
        public void RevertVariantOverride(ManaPrefabOverride change, string? selectId = null) => Run(() =>
        {
            if (_editingAsset?.BaseRoot is not { } baseRoot || _editingScene == null)
            {
                return;
            }

            var remaining = VariantOverrides().Where(o => !o.Path.Take(change.Path.Length).SequenceEqual(change.Path)).ToList();
            var tree = ManaPrefabOverrides.Resolve(baseRoot, remaining);
            var old = _editingScene.Children.ToList();
            var result = ManaLevelLoader.Load(new ManaLevel { Nodes = [tree] }, _world.Context, _editingScene, false);
            if (result.Warnings.Count > 0)
            {
                throw new InvalidDataException(string.Join("; ", result.Warnings));
            }

            // Only the prefab's own nodes are swapped; anything else in its scene stays put.
            foreach (var node in old.Where(n => n.LevelSource != null))
            {
                ManaPrefabRuntime.Destroy(node);
                _editingScene.Children.Remove(node);
            }

            _editor?.History.Clear();
            if (_editingScene.Children.FirstOrDefault(n => n.LevelSource != null) is { } root)
            {
                Reselect(root, selectId);
            }

            Status = "Reverted to the base's value.";
        });

        private void Reselect(ManaSceneNode root, string? id)
        {
            var node = id == null ? root : ManaPrefabRuntime.Walk(root).FirstOrDefault(n => n.AuthoredId == id) ?? root;
            EditorSelectionSnapshot.SelectNode(_world.Selection, node, true);
            _world.Selection.NotifySceneGraphChanged();
        }

        public void Unpack(ManaSceneNode root) => Run(() =>
        {
            root = Live(root);
            if (root.Children.Count != 1)
            {
                throw new InvalidOperationException("Restore the missing prefab source before unpacking.");
            }
            root.PrefabLink = null;
            root.LevelSource = ManaLevelSource.Group;
            RenewIds(root);
            static void RenewIds(ManaSceneNode node)
            {
                node.AuthoredId = Guid.NewGuid().ToString("N");
                foreach (var component in node.Components) { component.AuthoredId = Guid.NewGuid().ToString("N"); }
                // A nested source keeps its own IDs, even after its container is unpacked.
                if (node.PrefabLink == null)
                {
                    foreach (var child in node.Children) { RenewIds(child); }
                }
            }
            _editor?.History.Clear();
            _world.Selection.NotifySceneGraphChanged();
            Status = "Unpacked instance into an independent scene tree.";
        });

        /// <summary>
        /// The instance as it is in the world now. Every change rebuilds an instance as a new node, and a panel can
        /// still be holding the one it replaced -- which is how "no longer in the world" kept turning up. Found
        /// again by its ID instead.
        /// </summary>
        private ManaSceneNode Live(ManaSceneNode instance)
        {
            if (SceneEditorOperations.FindOwningScene(_world, instance) != null)
            {
                return instance;
            }

            return _world.Scenes.SelectMany(s => s.Children).SelectMany(ManaPrefabRuntime.Walk)
                    .FirstOrDefault(n => n.PrefabLink != null && ManaPrefabRuntime.SameInstance(n, instance))
                ?? throw new InvalidOperationException($"{instance.Name} has been removed from the level.");
        }

        /// <summary>The instance the Review Changes window is looking at, while it is open.</summary>
        public ManaSceneNode? ReviewInstance { get; private set; }

        public bool ReviewOpen { get; set; }

        /// <summary>The reviewed instance as it is now, or null once it has gone from the level.</summary>
        public ManaSceneNode? CurrentReview
        {
            get
            {
                if (ReviewInstance == null)
                {
                    return null;
                }
                try
                {
                    return ReviewInstance = Live(ReviewInstance);
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }
        }

        public void OpenReview(ManaSceneNode instance)
        {
            ReviewInstance = ManaPrefabRuntime.InstanceRoot(instance) ?? instance;
            ReviewOpen = true;
            Token = new object();
        }

        /// <summary>
        /// Publishes some of an instance's changes to its prefab -- every placed copy gets them -- and keeps the
        /// rest as this instance's own overrides.
        /// </summary>
        public void ApplyOverrides(ManaSceneNode instance, IReadOnlyList<ManaPrefabOverride> chosen) => Run(() =>
        {
            instance = Live(instance);
            var reference = ManaPrefabRuntime.CaptureReference(instance);
            var path = ManaContentLibrary.ResolvePrefab(reference.AssetId, reference.AssetPath, ContentRoot);
            var asset = ManaPrefab.Load(path, ContentRoot);
            var picked = reference.Overrides.Where(o => chosen.Any(c => c.Path.SequenceEqual(o.Path))).ToList();
            asset.Root = ManaPrefabOverrides.Resolve(asset.Root, picked);
            asset.Save(path);
            Assets.Thumbnails?.ForceRefresh(path);

            // What was applied is now the prefab's own value, so this copy no longer overrides it.
            reference.Overrides.RemoveAll(o => picked.Contains(o));
            ManaPrefabRuntime.Replace(instance, reference);
            RefreshInstances(asset.Id, _savedScenes ?? _world.Scenes);
            FindAgain(instance);
            Status = $"Applied {picked.Count} change{(picked.Count == 1 ? "" : "s")} to {asset.Name}.";
        });

        /// <summary>Puts some of an instance's changes back to its prefab's values, keeping the rest.</summary>
        public void RevertOverrides(ManaSceneNode instance, IReadOnlyList<ManaPrefabOverride> chosen) => Run(() =>
        {
            instance = Live(instance);
            var reference = ManaPrefabRuntime.CaptureReference(instance);
            var count = reference.Overrides.RemoveAll(o => chosen.Any(c => c.Path.SequenceEqual(o.Path)));
            ManaPrefabRuntime.Replace(instance, reference);
            _editor?.History.Clear();
            FindAgain(instance);
            Status = $"Reverted {count} change{(count == 1 ? "" : "s")}.";
        });

        // An instance is rebuilt when its prefab or overrides change: find it again by its ID, select it, and
        // keep the review window on it.
        private void FindAgain(ManaSceneNode instance)
        {
            var found = _world.Scenes.SelectMany(s => s.Children).SelectMany(ManaPrefabRuntime.Walk)
                .FirstOrDefault(n => n.PrefabLink != null && ManaPrefabRuntime.SameInstance(n, instance));
            if (found == null)
            {
                return;
            }

            if (ReviewInstance != null)
            {
                ReviewInstance = found;
            }

            if (!IsEditing)
            {
                EditorSelectionSnapshot.SelectNode(_world.Selection, found, true);
            }
        }

        public void ApplyToSource(ManaSceneNode instance) => Run(() =>
        {
            instance = Live(instance);
            var reference = ManaPrefabRuntime.CaptureReference(instance);
            var path = ManaContentLibrary.ResolvePrefab(reference.AssetId, reference.AssetPath, ContentRoot);
            var asset = ManaPrefab.Load(path, ContentRoot);
            asset.Root = ManaPrefabOverrides.Resolve(asset.Root, reference.Overrides);
            asset.Save(path);
            Assets.Thumbnails?.ForceRefresh(path);
            // The applying instance now inherits the values it just published.
            reference.Overrides.Clear();
            ManaPrefabRuntime.Replace(instance, reference);
            RefreshInstances(asset.Id, _world.Scenes);
            Status = $"Applied instance changes to {asset.Name}.";
        });

        public IReadOnlyList<PrefabPropertyChoice> PropertyChoices()
        {
            if (!IsEditing || Selected == null || Selected.LevelSource == null) { return []; }
            var node = ManaLevelCapture.CaptureSubtree(Selected);
            var result = new List<PrefabPropertyChoice>();
            foreach (var property in new[] { "position", "rotation", "scale", "name" })
            {
                result.Add(new($"{node.Name} / {property}", node.Id!, null, property));
            }
            foreach (var script in node.Scripts ?? [])
            {
                foreach (var property in script.Properties.Where(p => IsEditable(p.Value)))
                {
                    result.Add(new($"{script.Name ?? script.Type} / {property.Key}", node.Id!, script.Id, property.Key));
                }
            }
            return result;
        }

        private static bool IsEditable(JsonElement value) => value.ValueKind is JsonValueKind.String or JsonValueKind.Number
            or JsonValueKind.True or JsonValueKind.False || (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.Number));

        public void Expose(PrefabPropertyChoice choice, string name, double? minimum, double? maximum) => Run(() =>
        {
            if (_editingAsset == null) { return; }
            name = string.IsNullOrWhiteSpace(name) ? choice.Property : name.Trim();
            if (minimum > maximum || (minimum.HasValue && !double.IsFinite(minimum.Value)) || (maximum.HasValue && !double.IsFinite(maximum.Value)))
            {
                throw new InvalidDataException("Use finite bounds with minimum no greater than maximum.");
            }
            if (_editingAsset.Properties.Any(p => p.Name == name || (p.NodeId == choice.NodeId && p.ComponentId == choice.ComponentId && p.Property == choice.Property)))
            {
                throw new InvalidDataException("This name or property is already exposed.");
            }
            _editingAsset.Properties.Add(new()
            {
                Name = name, NodeId = choice.NodeId,
                ComponentId = choice.ComponentId, Property = choice.Property, Minimum = minimum, Maximum = maximum
            });
            Status = "Property exposed. Save the prefab to publish it.";
        });

        public static string[] PropertyPath(ManaPrefabProperty property) => property.ComponentId == null
            ? [property.NodeId, property.Property] : [property.NodeId, "scripts", property.ComponentId, "properties", property.Property];

        public static JsonNode? ReadProperty(ManaLevelNode root, ManaPrefabProperty property)
        {
            JsonNode? value = ManaPrefabOverrides.Flatten(root);
            foreach (var segment in PropertyPath(property)) { value = (value as JsonObject)?[segment]; }
            return value;
        }

        public void SetProperty(ManaSceneNode instance, ManaPrefabProperty property, string text) => Run(() =>
        {
            instance = Live(instance);
            var root = ManaLevelCapture.CaptureSubtree(instance.Children.Single());
            var current = ReadProperty(root, property) ?? throw new InvalidDataException("The exposed property target is missing.");
            JsonNode? value;
            if (current is JsonArray)
            {
                var numbers = text.Split(',').Select(v => double.Parse(v.Trim(), CultureInfo.InvariantCulture)).ToArray();
                if (numbers.Length != current.AsArray().Count || numbers.Any(n => !double.IsFinite(n) || n < property.Minimum || n > property.Maximum))
                {
                    throw new InvalidDataException("Enter the same number of finite values within the exposed range.");
                }
                value = new JsonArray(numbers.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
            }
            else if (current.GetValueKind() == JsonValueKind.String) { value = JsonValue.Create(text); }
            else if (current.GetValueKind() is JsonValueKind.True or JsonValueKind.False) { value = JsonValue.Create(bool.Parse(text)); }
            else
            {
                var number = double.Parse(text, CultureInfo.InvariantCulture);
                if (!double.IsFinite(number) || number < property.Minimum || number > property.Maximum)
                {
                    throw new InvalidDataException("The value is outside the exposed property's range.");
                }
                value = JsonValue.Create(number);
            }
            var reference = ManaPrefabRuntime.CaptureReference(instance);
            var path = PropertyPath(property);
            reference.Overrides.RemoveAll(o => o.Path.SequenceEqual(path));
            reference.Overrides.Add(new() { Path = path, Value = value });
            ManaPrefabRuntime.Replace(instance, reference);
            _editor?.History.Clear();
            Status = $"Updated {property.Name}.";
        });

        public void SaveGridPreset() => Run(() =>
        {
            var map = Selected as ManaGridMapNode ?? throw new InvalidOperationException("Select a grid map.");
            var preset = ManaGridMapPreset.Capture(map, AssetName.Trim());
            if (IncludeGenerator) { preset.Generator = ManaGridGeneratorPreset.Capture(); }
            preset.Save(ManaContentLibrary.NewPath(AssetName, "GridMapPresets", ManaGridMapPreset.Extension, ContentRoot));
            _entries = ManaContentLibrary.List(ContentRoot);
            Status = "Saved grid map settings as a project asset.";
        });

        public void ApplyGridPreset(string path) => Run(() =>
        {
            var map = Selected as ManaGridMapNode ?? throw new InvalidOperationException("Select a grid map to apply this preset.");
            var preset = ManaGridMapPreset.Load(path);
            var before = map.CaptureState();
            var generatorBefore = preset.Generator == null ? null : ManaGridGeneratorPreset.Capture();
            preset.Apply(map);
            preset.Generator?.Apply();
            var after = map.CaptureState();
            _editor?.History.Record("Apply grid map preset", () => { map.RestoreState(before); generatorBefore?.Apply(); },
                () => { map.RestoreState(after); preset.Generator?.Apply(); });
            Status = "Applied preset; painted cells and layers retained.";
        });
    }
}
