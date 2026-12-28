using Mana.Code.Nodes;
using ManaCore.Graphics;
using Mana.Code.Automation;
using ManaEditor.Code.Automation;
using ManaEditor.Code.Levels;
using ManaEditor.Code.UI;
using ManaEditor.Code.UI.ManaUi;
using Silk.NET.Input;
using System.Diagnostics;

namespace Mana.Code.GameModes
{
    /// <summary>
    /// Levels and Play. Kept apart from the editor's own 2,800 lines because none of it is voxel editing:
    /// this half is about what gets written to disk and what happens when you press F5.
    /// </summary>
    public partial class VoxelEditorGameMode : IManaLevelHost
    {
        private bool _playKeyWasDown;
        private bool _ejectKeyWasDown;
        private bool _stopKeyWasDown;
        private bool _restartKeyWasDown;
        private bool _undoKeyWasDown;
        private bool _redoKeyWasDown;
        private bool _saveKeyWasDown;
        private bool _deleteKeyWasDown;
        private bool _copyKeyWasDown;
        private bool _pasteKeyWasDown;
        private bool _duplicateKeyWasDown;

        /// <summary>Remembered so a second window launches on the backend this one is running.</summary>
        private string? _requestedWebGpuBackend;

        /// <summary>Set by <c>--play</c>, so the editor opens straight into the level it was handed.</summary>
        public string? StartupLevelPath { get; set; }

        /// <summary>Set by <c>--command-file</c>, so the editor is driven by a script instead of input.</summary>
        public string? CommandFilePath { get; set; }

        private ManaCommandRunner? _commandRunner;

        // Ejected to inspect a frozen match counts as editing: the panels, picking and the camera are the editor's.
        public bool IsPlaying => _playMode is { IsPlaying: true, IsEjected: false };

        /// <summary>A match is running, though perhaps ejected from for inspection.</summary>
        public bool IsMatchRunning => _playMode is { IsPlaying: true };

        public bool IsEjected => _playMode is { IsEjected: true };

        public void ToggleEject() => _playMode?.ToggleEject();

        private void InitializePlayMode()
        {
            if (_pawnController == null)
            {
                return;
            }

            _playMode = new PlayModeController(
                Context,
                _pawnController,
                (position, yaw) => _viewModel.SpawnCharacterAt(position, yaw, ManaPlayerStartNode.Find(Context.World)),
                pawn => _viewModel.RemoveCharacter(pawn))
            {
                Modes = _gameModes,
                CreateSession = exit => new ManaPlaySession(Context, () => UiWantsMouse, () => UiWantsKeyboard, exit, standalone: false)
                {
                    Commands = _commandRunner,
                    OpenLevel = name => _travelTo = name
                }
            };

            _viewModel.Levels.Host = this;

            // Selection is editor state and means nothing while playing; left set, the outline pass keeps
            // drawing a yellow cage around whatever was clicked last before Play.
            _playMode.PlayStateChanged += playing =>
            {
                if (playing)
                {
                    Context.World.Selection.SelectedScene = null;
                    Context.World.Selection.SelectedNode = null;
                    Context.World.Selection.SelectedComponent = null;
                }
            };
        }

        // ---- Shortcuts --------------------------------------------------------------------------------

        /// <summary>
        /// F5 plays and stops, Shift+F5 plays from where the camera is looking, Ctrl+F5 launches a second
        /// window, and Escape stops. Escape is claimed from the pawn controller for the duration -- see
        /// <see cref="ManaPawnController.ReleaseOnEscape"/>.
        /// </summary>
        private void UpdatePlayModeShortcuts()
        {
            if (_playMode == null || UiWantsKeyboard)
            {
                _playKeyWasDown = false;
                _stopKeyWasDown = false;
                _restartKeyWasDown = false;
                return;
            }

            var keyboard = Context.Input?.Keyboards.FirstOrDefault();
            if (keyboard == null)
            {
                return;
            }

            var playKeyDown = keyboard.IsKeyPressed(Key.F5);
            if (playKeyDown && !_playKeyWasDown)
            {
                var shift = keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight);
                var control = keyboard.IsKeyPressed(Key.ControlLeft) || keyboard.IsKeyPressed(Key.ControlRight);

                if (control)
                {
                    PlayInNewWindow();
                }
                else if (shift && !_playMode.IsPlaying)
                {
                    PlayFromCamera();
                }
                else
                {
                    TogglePlay();
                }
            }

            _playKeyWasDown = playKeyDown;

            var ejectKeyDown = keyboard.IsKeyPressed(Key.F8);
            if (ejectKeyDown && !_ejectKeyWasDown && _playMode.IsPlaying)
            {
                _playMode.ToggleEject();
            }

            _ejectKeyWasDown = ejectKeyDown;

            var restartKeyDown = keyboard.IsKeyPressed(Key.R);
            // A level game mode that takes Escape and R (pause menus, its own replay) gets them instead.
            var modeKeys = _gameModes.HandlesExitKeys;
            if (restartKeyDown && !_restartKeyWasDown && IsPlaying && !modeKeys)
            {
                _playMode.Restart();
            }

            _restartKeyWasDown = restartKeyDown;

            var stopKeyDown = keyboard.IsKeyPressed(Key.Escape);
            // Ejected (F8) counts: IsPlaying is false then, and Escape left the match running under the editor.
            // Ejected, the mode's own menu cannot be reached: Escape stops play whoever takes it.
            if (stopKeyDown && !_stopKeyWasDown && (_playMode.IsEjected || (IsPlaying && !_gameModes.HandlesEscape)))
            {
                _playMode.Stop();
            }

            _stopKeyWasDown = stopKeyDown;
        }

        /// <summary>
        /// Ctrl+Z, Ctrl+Y / Ctrl+Shift+Z, and Ctrl+S.
        /// <para>
        /// Save writes to whatever name the toolbar's level box holds, exactly as the Save button does --
        /// this is the same command, not a second path to disk. It was the one everyday editor action with
        /// no key at all, which meant the only way to not lose work was to go and find a button.
        /// </para>
        /// </summary>
        private void UpdateEditShortcuts()
        {
            var keyboard = Context.Input?.Keyboards.FirstOrDefault();
            if (keyboard == null)
            {
                _undoKeyWasDown = false;
                _redoKeyWasDown = false;
                _saveKeyWasDown = false;
                _deleteKeyWasDown = false;
                _copyKeyWasDown = false;
                _pasteKeyWasDown = false;
                _duplicateKeyWasDown = false;
                return;
            }

            var control = keyboard.IsKeyPressed(Key.ControlLeft) || keyboard.IsKeyPressed(Key.ControlRight);
            var shift = keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight);
            var z = keyboard.IsKeyPressed(Key.Z);
            var y = keyboard.IsKeyPressed(Key.Y);
            var undoKeyDown = control && z && !shift;
            var redoKeyDown = control && (y || (shift && z));
            var canEdit = !UiWantsKeyboard && _playMode is not { IsPlaying: true };

            if (canEdit && undoKeyDown && !_undoKeyWasDown)
            {
                _viewModel.History.Undo();
            }

            if (canEdit && redoKeyDown && !_redoKeyWasDown)
            {
                _viewModel.History.Redo();
            }

            // Ctrl+S saves; Ctrl+Shift+S drops the Save As box down.
            var saveKeyDown = control && keyboard.IsKeyPressed(Key.S);
            if (canEdit && saveKeyDown && !_saveKeyWasDown && !IsLoading)
            {
                if (shift)
                {
                    _viewModel.Levels.RequestSaveAs();
                }
                else
                {
                    _viewModel.Levels.Save();
                }
            }

            _undoKeyWasDown = undoKeyDown;
            _redoKeyWasDown = redoKeyDown;
            _saveKeyWasDown = saveKeyDown;

            // The same undoable commands the outliner's menu and the inspector's delete button use (SceneNodeEditing).
            var selection = Context.World.Selection;
            var deleteKeyDown = keyboard.IsKeyPressed(Key.Delete);
            if (canEdit && deleteKeyDown && !_deleteKeyWasDown)
            {
                SceneNodeEditing.Delete(Context.World, selection, _viewModel.History, selection.SelectedNode);
            }

            var copyKeyDown = control && !shift && keyboard.IsKeyPressed(Key.C);
            if (canEdit && copyKeyDown && !_copyKeyWasDown && SceneNodeEditing.Copy(selection.SelectedNode))
            {
                _viewModel.Levels.SetStatus(SceneNodeEditing.LastMessage ?? "Copied.");
            }

            var pasteKeyDown = control && !shift && keyboard.IsKeyPressed(Key.V);
            if (canEdit && pasteKeyDown && !_pasteKeyWasDown)
            {
                SceneNodeEditing.Paste(Context.World, selection, _viewModel.History);
                _viewModel.Levels.SetStatus(SceneNodeEditing.LastMessage ?? string.Empty);
            }

            var duplicateKeyDown = control && !shift && keyboard.IsKeyPressed(Key.D);
            if (canEdit && duplicateKeyDown && !_duplicateKeyWasDown)
            {
                SceneNodeEditing.Duplicate(Context.World, selection, _viewModel.History, selection.SelectedNode);
                _viewModel.Levels.SetStatus(SceneNodeEditing.LastMessage ?? string.Empty);
            }

            _deleteKeyWasDown = deleteKeyDown;
            _copyKeyWasDown = copyKeyDown;
            _pasteKeyWasDown = pasteKeyDown;
            _duplicateKeyWasDown = duplicateKeyDown;
        }

        /// <summary>What the play HUD reads out, so the controls are on screen rather than in a menu.</summary>
        private string GetPlayHudText()
        {
            var player = _playMode?.Player;
            if (player == null)
            {
                return "Debug camera  --  WASD and Q/E fly, hold right mouse to look, Esc stop  (add a Character game mode to the level to play as one)";
            }

            return $"{player.Name}  --  WASD move, Shift run, Space jump (again in the air to double jump), C camera, R restart, Esc stop";
        }

        // ---- IManaLevelHost ---------------------------------------------------------------------------

        bool IManaLevelHost.IsPlaying => IsPlaying;

        private ProjectAssetViewModel ProjectAssets => ProjectAssetViewModel.For(Context.World, _viewModel);

        public bool CanPlay => !IsLoading && !_openingLevel && _playMode != null && !ProjectAssets.IsEditing;

        private bool PrefabEditingBlocksLevelAction()
        {
            if (!ProjectAssets.IsEditing)
            {
                return false;
            }
            _viewModel.Levels.SetStatus("Save and close, or discard the prefab edit in the Project panel first.");
            return true;
        }

        public bool HasPlayerStart => ManaPlayerStartNode.Find(Context.World) != null;

        public void NewLevel()
        {
            if (PrefabEditingBlocksLevelAction()) { return; }
            if (IsLoading || _openingLevel)
            {
                return;
            }

            StopPlayBeforeEditing();
            AssetPlacement.CancelMeshPickerPlacementPreview();
            _viewModel.History.Clear();
            ResetLoadedPlanet();
            _water = null;
            ManaLevelLoader.RemoveAuthoredNodes(Context);
            RemoveOpenedLevelScenes();
            _viewModel.AttachScene(Context, Context.World.DefaultScene);
            _viewModel.ResetVoxelLayersAfterLevelChange();
            _viewModel.Levels.MarkNew();
            _viewModel.Levels.SetStatus("New level.");
        }

        private bool _openingLevel;
        private string? _travelTo;
        private string? _playWhenOpened;

        /// <summary>
        /// A mode asked to play another level (<see cref="ManaPlaySession.OpenLevel"/>): leave play, open it as File > Open
        /// does, and play it once it is in -- unless the level being left has unsaved edits, which opening would drop.
        /// </summary>
        private void TravelIfAsked()
        {
            if (_playWhenOpened is { } waiting)
            {
                if (!_openingLevel && !IsLoading)
                {
                    _playWhenOpened = null;
                    if (CurrentLevelScene()?.LevelPath is { } opened
                        && string.Equals(Path.GetFullPath(opened), Path.GetFullPath(waiting), StringComparison.OrdinalIgnoreCase))
                    {
                        TogglePlay();
                    }
                }
                return;
            }
            if (_travelTo is not { } name)
            {
                return;
            }
            _travelTo = null;
            var leaving = CurrentLevelScene();
            var path = ManaLevelLibrary.ResolveNear(name, leaving?.LevelPath);
            _playMode?.Stop();
            if (!File.Exists(path))
            {
                _viewModel.Levels.SetStatus($"No level '{name}' to go to.");
                return;
            }
            if (leaving != null && SceneHasChanges(leaving))
            {
                _viewModel.Levels.SetStatus($"Save {leaving.Name} first: the game wants to go on to {ManaLevelLibrary.DisplayName(path)}.");
                return;
            }
            _playWhenOpened = path;
            OpenLevel(path);
        }

        public async void OpenLevel(string path)
        {
            if (PrefabEditingBlocksLevelAction()) { return; }
            if (IsLoading || _openingLevel)
            {
                return;
            }
#if !MANA_BROWSER
            if (ManaEditor.Code.Imports.ManaDownloads.IsPack(path))
            {
                StartImport(path);
                return;
            }
#endif

            StopPlayBeforeEditing();

            try
            {
                _openingLevel = true;
                AssetPlacement.CancelMeshPickerPlacementPreview();
                var level = ManaLevel.Load(path);
                _viewModel.Levels.SetStatus("Preparing level assets…");
#if !MANA_BROWSER
                if (level.Downloads is { Count: > 0 })
                {
                    _importProgress = new LatestLine();
                    var checkout = ManaEditor.Code.Imports.ManaDownloads.Checkout(ManaLevelLibrary.ResolveFolder())
                        ?? throw new InvalidOperationException("No checkout to download into.");
                    await ManaEditor.Code.Imports.ManaLevelDownloads.EnsureAsync(level, checkout, _importProgress);
                }
#endif
                await ManaEditor.Code.Assets.ManaLevelAssetPreloader.EnsureAsync(level);
                AssetPlacement.CancelMeshPickerPlacementPreview();
                _viewModel.History.Clear();
                ResetLoadedPlanet();
                _water = null;
                ManaLevelLoader.RemoveAuthoredNodes(Context);
                RemoveOpenedLevelScenes();
                _viewModel.ResetVoxelLayersAfterLevelChange();

                var levelScene = new ManaScene(Context)
                {
                    Name = string.IsNullOrWhiteSpace(level.Name) ? ManaLevelLibrary.DisplayName(path) : level.Name,
                    LevelPath = path
                };

                lock (Context.World.SceneLock)
                {
                    Context.World.Scenes.Add(levelScene);
                }

                var result = ManaLevelLoader.Load(level, Context, levelScene, replaceAuthoredNodes: false);
                MarkSceneSaved(levelScene, path);
                _viewModel.AttachScene(Context, levelScene);
                if (result.VoxelsNode != null)
                {
                    _viewModel.AttachVoxelData(result.VoxelsNode.VoxelShape, result.VoxelsNode);
                }

                AdoptLoadedPlanet(result.Planet);
                _water = result.Water;

                // Excluded from picking for the same reason the grid planes are: clicking the marker should
                // place a voxel on the ground it stands on, not on the marker.
                if (result.PlayerStart != null)
                {
                    _pickingExclusions.Add(result.PlayerStart);
                }

                _viewModel.Levels.MarkOpened(path);
                _viewModel.Levels.SetStatus(result.Warnings.Count == 0
                    ? $"Opened {ManaLevelLibrary.DisplayName(path)} ({result.Nodes.Count} objects)."
                    : $"Opened {ManaLevelLibrary.DisplayName(path)} with {result.Warnings.Count} problem(s): {result.Warnings[0]}");

                ManaConsole.WriteDiagnostic(
                    $"Opened level '{path}': {result.Nodes.Count} node(s), {result.Warnings.Count} warning(s).");

                foreach (var warning in result.Warnings)
                {
                    ManaConsole.WriteDiagnostic($"Level load warning: {warning}");
                }
            }
            catch (Exception exception)
            {
                _viewModel.Levels.SetStatus($"Could not open '{Path.GetFileName(path)}': {exception.Message}");
                Trace.TraceWarning($"Failed to open level '{path}': {exception}");
            }
            finally
            {
                _openingLevel = false;
#if !MANA_BROWSER
                _importProgress = null;
#endif
            }
        }

        public void SaveLevel(string path)
        {
            if (ProjectAssets.IsEditing)
            {
                ProjectAssets.SavePrefab();
                _viewModel.Levels.SetStatus(ProjectAssets.Status);
                return;
            }
            if (IsLoading || _openingLevel)
            {
                return;
            }

            // Saving while ejected from a match would capture the match's world: end the match first.
            StopPlayBeforeEditing();

            try
            {
                var currentScene = CurrentLevelScene();
                var levelName = currentScene != null && !string.IsNullOrWhiteSpace(currentScene.Name)
                    ? currentScene.Name
                    : ManaLevelLibrary.DisplayName(path);
                var level = ManaLevelCapture.Capture(
                    Context.World,
                    levelName,
                    _playMode?.EditorCameraPose);
                level.Save(path);
                if (currentScene != null)
                {
                    MarkSceneSaved(currentScene, path);
                }

                _viewModel.Levels.MarkSaved(path);
                _viewModel.Levels.SetStatus($"Saved {level.Nodes.Count} object(s) to {Path.GetFileName(path)}.");
                SavePreviewIfMissing(path);
            }
            catch (Exception exception)
            {
                _viewModel.Levels.SetStatus($"Could not save '{Path.GetFileName(path)}': {exception.Message}");
                Trace.TraceWarning($"Failed to save level '{path}': {exception}");
            }
        }

        private LevelPreviewCapture? _previewCapture;

        private LevelPreviewCapture? PreviewCapture
        {
            get
            {
                if (_previewCapture == null && _webGpuContext != null)
                {
                    _previewCapture = new LevelPreviewCapture(_webGpuContext.CaptureFrameAsync)
                    {
                        Finished = message => _viewModel.Levels.SetStatus(message)
                    };
                }
                return _previewCapture;
            }
        }

        /// <summary>File > Save View As Preview: the view as it is framed now, replacing any picture the level had.</summary>
        public void SavePreview()
        {
            var path = _viewModel.Levels.CurrentPath;
            if (path == null)
            {
                _viewModel.Levels.SetStatus("Save the level first: its preview goes beside it.");
                return;
            }
            if (PreviewCapture?.Request(path) != true)
            {
                _viewModel.Levels.SetStatus("The preview needs the WebGPU view.");
            }
        }

        // A level saved with no picture gets the view it was saved from; one it has is kept (Save View As Preview replaces it).
        // Not during scripted runs, whose own screenshots it would get in the way of.
        private void SavePreviewIfMissing(string path)
        {
            if (!string.IsNullOrEmpty(CommandFilePath) || IsPlaying || ScenesManaView.PreviewPath(path) != null)
            {
                return;
            }
            PreviewCapture?.Request(path);
        }

        private void ResetLoadedPlanet() => _planetScenery.Reset();

        private void AdoptLoadedPlanet(ManaGeoTools.Code.Planet.PlanetNode? planet) => _planetScenery.Adopt(planet);

        public void SaveScene(ManaScene scene)
        {
            if (ProjectAssets.IsEditing)
            {
                ProjectAssets.SavePrefab();
                return;
            }
            if (IsLoading)
            {
                return;
            }

            var path = scene.LevelPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                path = ManaLevelLibrary.ResolvePath(string.IsNullOrWhiteSpace(scene.Name) ? "Scene" : scene.Name);
            }

            try
            {
                var levelName = string.IsNullOrWhiteSpace(scene.Name)
                    ? ManaLevelLibrary.DisplayName(path)
                    : scene.Name;
                var level = ManaLevelCapture.CaptureScene(
                    Context.World,
                    scene,
                    levelName,
                    _playMode?.EditorCameraPose);
                level.Save(path);
                scene.LevelPath = path;
                scene.Name = levelName;
                MarkSceneSaved(scene, path);
                _viewModel.Levels.MarkSaved(path);
                _viewModel.Levels.SetStatus($"Saved scene '{scene.Name}' ({level.Nodes.Count} objects).");
                SavePreviewIfMissing(path);
            }
            catch (Exception exception)
            {
                _viewModel.Levels.SetStatus($"Could not save scene '{scene.Name}': {exception.Message}");
                Trace.TraceWarning($"Failed to save scene '{scene.Name}' to '{path}': {exception}");
            }
        }

        public void SaveLevelAs(string path)
        {
            if (ProjectAssets.IsEditing)
            {
                _viewModel.Levels.SetStatus("Save As saves levels: finish editing the prefab first.");
                return;
            }
            if (IsLoading)
            {
                return;
            }

            // The copy is named for its file, inside and out, and from here on Save writes to it.
            if (CurrentLevelScene() is { } scene)
            {
                scene.Name = ManaLevelLibrary.DisplayName(path);
            }
            SaveLevel(path);
            // The Outliner names scenes from its own copy of the tree; tell it the scene's name moved.
            Context.World.Selection.NotifySceneGraphChanged();
        }

        public bool SceneHasChanges(ManaScene scene)
        {
            if (string.IsNullOrWhiteSpace(scene.LevelPath) || string.IsNullOrWhiteSpace(scene.SavedLevelContentJson))
            {
                return false;
            }

            try
            {
                // Cached for half a second: this is polled every frame and capturing the scene is not cheap.
                return SceneDirtyCache.IsDirty(scene, () => !string.Equals(
                    scene.SavedLevelContentJson,
                    CaptureSceneContentJson(scene, scene.LevelPath),
                    StringComparison.Ordinal));
            }
            catch (Exception exception)
            {
                Trace.TraceWarning($"Could not compute dirty state for scene '{scene.Name}': {exception}");
                return true;
            }
        }

        /// <summary>
        /// Drops the Player Start where the camera is looking, or moves the one that already exists --
        /// there is only ever one, because a level with two of them has no answer to where Play starts.
        /// </summary>
        public void PlacePlayerStart()
        {
            if (IsLoading || _playMode == null)
            {
                return;
            }

            var position = _playMode.GetPlayFromCameraPosition();
            var existing = ManaPlayerStartNode.Find(Context.World);

            if (existing != null)
            {
                existing.Position = position;
                existing.UpdateTransform();
                _viewModel.Levels.SetStatus("Moved the Player Start here.");
                return;
            }

            var start = new ManaPlayerStartNode(Context, position);
            var targetScene = CurrentLevelScene() ?? Context.World.DefaultScene;
            lock (Context.World.SceneLock)
            {
                targetScene.Children.Add(start);
            }

            // A start marker is scenery to click through, exactly like the grid planes: picking it would
            // mean placing a voxel on top of it rather than on the ground it is standing on.
            _pickingExclusions.Add(start);
            _viewModel.Levels.SetStatus("Placed a Player Start.");
        }

        public void TogglePlay()
        {
            if (PrefabEditingBlocksLevelAction()) { return; }
            if (_playMode == null || IsLoading || _openingLevel)
            {
                return;
            }

            if (_playMode.IsPlaying)
            {
                _playMode.Stop();
                _viewModel.Levels.SetStatus("Stopped.");
                return;
            }

            AssetPlacement.CancelMeshPickerPlacementPreview();
            gameModePreviews.Hide(Context);
            if (!_playMode.Start())
            {
                _viewModel.Levels.SetStatus(_playMode.LastError ?? "Could not start play mode.");
                return;
            }

            _viewModel.Levels.SetStatus(HasPlayerStart
                ? "Playing from the Player Start."
                : "Playing from the world origin -- place a Player Start to choose where.");
        }

        public void PlayFromCamera()
        {
            if (PrefabEditingBlocksLevelAction()) { return; }
            if (_playMode == null || IsLoading || _openingLevel || _playMode.IsPlaying)
            {
                return;
            }

            AssetPlacement.CancelMeshPickerPlacementPreview();
            gameModePreviews.Hide(Context);
            if (!_playMode.Start(_playMode.GetPlayFromCameraPosition()))
            {
                _viewModel.Levels.SetStatus(_playMode.LastError ?? "Could not start play mode.");
                return;
            }

            _viewModel.Levels.SetStatus("Playing from the camera.");
        }

        /// <summary>
        /// Saves the level to a scratch file and starts a second process on it. The level goes through disk
        /// rather than through the command line because that is exactly what a standalone run has to be able
        /// to do anyway -- if the level cannot survive a save and a load, the launch would only be hiding it.
        /// </summary>
        public void PlayInNewWindow()
        {
            if (PrefabEditingBlocksLevelAction()) { return; }
            if (IsLoading)
            {
                return;
            }

            if (OperatingSystem.IsBrowser())
            {
                _viewModel.Levels.SetStatus("A browser tab can't open a second play window; press F5 to play here.");
                return;
            }

            try
            {
                var scratchPath = Path.Combine(Path.GetTempPath(), "ManaEditor", "playtest" + ManaLevel.FileExtension);
                var level = ManaLevelCapture.Capture(Context.World, "Playtest", _playMode?.EditorCameraPose);
                level.Save(scratchPath);

                var executable = Environment.ProcessPath;
                if (string.IsNullOrEmpty(executable))
                {
                    _viewModel.Levels.SetStatus("Could not work out which executable to launch.");
                    return;
                }

                var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false };
                startInfo.ArgumentList.Add("--play");
                startInfo.ArgumentList.Add(scratchPath);
                startInfo.ArgumentList.Add("--graphics");
                startInfo.ArgumentList.Add("webgpu");

                if (!string.IsNullOrWhiteSpace(_requestedWebGpuBackend))
                {
                    startInfo.ArgumentList.Add("--wgpu-backend");
                    startInfo.ArgumentList.Add(_requestedWebGpuBackend);
                }

                Process.Start(startInfo);
                _viewModel.Levels.SetStatus("Launched a play window.");
            }
            catch (Exception exception)
            {
                _viewModel.Levels.SetStatus($"Could not launch a play window: {exception.Message}");
                Trace.TraceWarning($"Failed to launch play window: {exception}");
            }
        }

        /// <summary>
        /// Editing the world underneath a running game is how a level ends up saved with a character in it
        /// and the camera welded to a boom, so anything that rebuilds the scene stops play first.
        /// </summary>
        private void StopPlayBeforeEditing()
        {
            if (_playMode is { IsPlaying: true })
            {
                _playMode.Stop();
            }
        }

        private ManaScene? CurrentLevelScene()
        {
            var currentPath = _viewModel.Levels.CurrentPath;
            if (string.IsNullOrWhiteSpace(currentPath))
            {
                return null;
            }

            lock (Context.World.SceneLock)
            {
                foreach (var scene in Context.World.Scenes)
                {
                    if (string.Equals(scene.LevelPath, currentPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return scene;
                    }
                }
            }

            return null;
        }

        private void MarkSceneSaved(ManaScene scene, string path)
        {
            scene.LevelPath = path;
            scene.SavedLevelContentJson = CaptureSceneContentJson(scene, path);
            SceneDirtyCache.Invalidate(scene);
        }

        private string CaptureSceneContentJson(ManaScene scene, string path)
        {
            var levelName = string.IsNullOrWhiteSpace(scene.Name)
                ? ManaLevelLibrary.DisplayName(path)
                : scene.Name;
            return ManaLevelCapture.CaptureSceneContentJson(Context.World, scene, levelName);
        }

        private void RemoveOpenedLevelScenes()
        {
            var removed = new List<ManaScene>();
            lock (Context.World.SceneLock)
            {
                for (var i = Context.World.Scenes.Count - 1; i >= 0; i--)
                {
                    var scene = Context.World.Scenes[i];
                    if (string.IsNullOrWhiteSpace(scene.LevelPath))
                    {
                        continue;
                    }

                    foreach (var node in scene.Children)
                    {
                        ManaLevelLoader.RetirePlanetWork(node);
                    }
                    removed.Add(scene);
                    Context.World.Scenes.RemoveAt(i);
                }
            }

            if (removed.Count == 0)
            {
                return;
            }

            var selection = Context.World.Selection;
            if (selection.SelectedScene != null && removed.Contains(selection.SelectedScene))
            {
                selection.SelectedScene = null;
            }

            if (selection.SelectedNode != null && removed.Any(scene => ContainsNode(scene, selection.SelectedNode)))
            {
                selection.SelectedNode = null;
                selection.SelectedComponent = null;
            }

            _pickingExclusions.RemoveWhere(node => removed.Any(scene => ContainsNode(scene, node)));
        }

        private static bool ContainsNode(ManaScene scene, ManaSceneNode node)
        {
            foreach (var child in scene.Children)
            {
                if (ContainsNode(child, node))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsNode(ManaSceneNode root, ManaSceneNode node)
        {
            if (ReferenceEquals(root, node))
            {
                return true;
            }

            foreach (var child in root.Children)
            {
                if (ContainsNode(child, node))
                {
                    return true;
                }
            }

            return false;
        }

#if !MANA_BROWSER
        // The latest line of an import's progress, read by the frame loop: the import itself runs off the main thread.
        private sealed class LatestLine : IProgress<string>
        {
            public volatile string? Line;
            public void Report(string value) => Line = value;
        }

        private Task<IReadOnlyList<string>>? _import;
        private LatestLine? _importProgress;
        private string? _importShown;

        /// <summary>Opening a downloaded pack imports it (unless its import is current) and then opens its first level.</summary>
        private void StartImport(string zip)
        {
            if (_import != null)
            {
                _viewModel.Levels.SetStatus("An import is already running.");
                return;
            }
            if (ManaEditor.Code.Imports.ManaDownloads.Checkout(ManaLevelLibrary.ResolveFolder()) is not { Length: > 0 } checkout)
            {
                _viewModel.Levels.SetStatus("Imports need a checkout to put them in.");
                return;
            }
            _importProgress = new LatestLine();
            _importProgress.Report($"Importing {Path.GetFileName(zip)}");
            _import = ManaEditor.Code.Imports.ManaSceneImporter.EnsureAsync(checkout, zip, _importProgress);
        }

        /// <summary>Each frame: the import's progress in the status line, and its first level opened once it lands.</summary>
        private void PollImport()
        {
            if (_importProgress == null)
            {
                return;
            }
            if (_importProgress.Line is { } line && !ReferenceEquals(line, _importShown))
            {
                _importShown = line;
                _viewModel.Levels.SetStatus(line);
                ManaConsole.WriteDiagnostic($"Import: {line}");
            }
            if (_import == null || !_import.IsCompleted)
            {
                return;
            }
            var finished = _import;
            _import = null;
            if (finished.IsCompletedSuccessfully && finished.Result.Count > 0)
            {
                _viewModel.Levels.Refresh();
                OpenLevel(finished.Result[0]);
                return;
            }
            var reason = finished.Exception?.GetBaseException().Message ?? "it made no levels";
            _viewModel.Levels.SetStatus($"Import failed: {reason}");
            ManaConsole.WriteDiagnostic($"Import failed: {finished.Exception}");
        }
#endif

        /// <summary>Opens the level named by <c>--play</c>, once the world has finished loading.</summary>
        private void OpenStartupLevelIfRequested()
        {
            if (string.IsNullOrEmpty(StartupLevelPath))
            {
                return;
            }

            var path = StartupLevelPath;
            StartupLevelPath = null;

            if (!File.Exists(path))
            {
                _viewModel.Levels.SetStatus($"Level '{path}' does not exist.");
                return;
            }

            OpenLevel(path);
        }

        /// <summary>Drives <see cref="_commandRunner"/> once <see cref="CommandFilePath"/> is set, one tick
        /// per past-loading frame -- same guarantee <see cref="OpenStartupLevelIfRequested"/> relies on.</summary>
        private void TickCommandFileIfRequested()
        {
            if (_commandRunner == null)
            {
                if (string.IsNullOrEmpty(CommandFilePath))
                {
                    return;
                }

                _commandRunner = CreateCommandRunner(CommandFilePath);
            }

            if (!_openingLevel)
            {
                _commandRunner.Tick();
            }
        }

        /// <summary>A runner for a script with every command the editor has: the --command-file one and the
        /// Story Timeline's previews.</summary>
        private ManaCommandRunner CreateCommandRunner(string path)
        {
            var runner = new ManaCommandRunner(
                path,
                Context,
                _webGpuContext == null ? null : _webGpuContext.CaptureFrameAsync,
                _webGpuContext == null ? null : _webGpuContext.DumpEnvironmentFaces);
            VoxelCommands.Register(
                runner,
                OpenLevel,
                on =>
                {
                    if (on != IsMatchRunning)
                    {
                        TogglePlay();
                    }
                },
                DropSelectedToFloor);
            StoryCommands.Register(runner);
            // Steps out of (or back into) the running match, as F8 does.
            runner.Register("eject", _ => ToggleEject());
            // File > Save View As Preview, for the open level.
            runner.Register("save_preview", _ => SavePreview());
            runner.Register("measure", command => MeasureInput.RunMeasureCommand(command.Name, command.Position));
            // With a path, saves the open level there as Save As does; without one, drops the Save As box down.
            runner.Register("save_as", command =>
            {
                if (string.IsNullOrWhiteSpace(command.Path))
                {
                    _viewModel.Levels.RequestSaveAs();
                    return;
                }
                SaveLevelAs(Path.GetFullPath(command.Path));
                ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"Command file: saved as {_viewModel.Levels.CurrentPath} ({_viewModel.Levels.LevelName})");
            });
            runner.Register("terrain", command => TerrainInput.RunTerrainCommand(command.Name, command.Position, command.Target, command.Count));
            runner.Register("gizmo_mode", command =>
                _viewModel.TransformGizmoMode = Enum.Parse<SceneTransformGizmoMode>(command.Name ?? nameof(SceneTransformGizmoMode.Translate), true));
            // The View menu's wireframe and vertex-normal overlays: name "normals" for the second.
            runner.Register("wireframe", command =>
            {
                if (command.Name == "normals")
                {
                    _viewModel.ShowVertexNormals = command.Visible ?? !_viewModel.ShowVertexNormals;
                }
                else
                {
                    _viewModel.ShowWireframe = command.Visible ?? !_viewModel.ShowWireframe;
                }
            });
            // The Story Timeline's buttons: a story's path plays it (count = one shot); name "stop" or "clear".
            runner.Register("story_preview", command =>
            {
                if (command.Name == "stop")
                {
                    _viewModel.Stories.Stop();
                    return;
                }
                if (command.Name == "clear")
                {
                    _viewModel.Stories.ClearStage();
                    return;
                }
                int? shot = null;
                if (command.Count > 0)
                {
                    shot = command.Count;
                }
                _viewModel.Stories.Request(ManaEditor.Code.Stories.StoryTimeline.Load(Path.GetFullPath(ManaCommandRunner.RequirePath(command))), shot);
            });
            runner.Register("scale_box", command => RunScaleBoxCommand(command.Name, command.Position));
            runner.Register("viewport_menu", command => ViewportMenu.RunViewportMenuCommand(command.Name, command.Position));
#if !MANA_BROWSER
            runner.Register("live_scan", command => LiveScanCommands.Run(Context, _viewModel, command.Name, command.Path));
#endif
            return runner;
        }

        private ManaCommandRunner? _storyRunner;
        // The last preview's runner, kept to clear its stage.
        private ManaCommandRunner? _storyStage;

        /// <summary>Runs the Story Timeline's preview: the render script paced to its frame rate, its recording
        /// commands turned into shot marks for the timeline's playhead and sounds.</summary>
        private void TickStoryPreview()
        {
            var stories = _viewModel.Stories;
            if (stories.TakeClearRequest() && _storyRunner == null && _storyStage != null)
            {
                _storyStage.Run(new ManaCommand { Type = "remove", Name = "*" });
                _storyStage.Run(new ManaCommand { Type = "title", Name = "Story Title", Visible = false });
            }
            if (_storyRunner == null)
            {
                if (stories.TakeScript() is not { } script)
                {
                    return;
                }
                var unsaved = Context.World.Scenes.FirstOrDefault(scene => scene.LevelPath != null && SceneHasChanges(scene));
                if (unsaved != null)
                {
                    stories.Refuse($"Save {unsaved.Name} first: the preview opens the story's own level.");
                    return;
                }
                if (IsPlaying)
                {
                    stories.Refuse("Stop play first.");
                    return;
                }
                var runner = CreateCommandRunner(script.ScriptPath);
                // Staging runs flat out; only a shot being filmed is held to its frame rate.
                runner.Register("record", command =>
                {
                    if (command.Path != null)
                    {
                        stories.ShotHeld(command.Path);
                    }
                    else if (command.Visible != false)
                    {
                        runner.PaceSeconds = 1.0 / Math.Max(1, script.Fps);
                        stories.ShotStarted();
                    }
                });
                runner.Register("stop_record", _ =>
                {
                    runner.PaceSeconds = null;
                    stories.ShotEnded();
                });
                runner.Register("screenshot", _ => { });
                runner.Register("quit", _ => { });
                _storyRunner = runner;
                _storyStage = runner;
                stories.Begin(script, Context.Audio);
            }

            if (stories.StopRequested || _storyRunner.IsFinished)
            {
                EndStoryPreview(stories.StopRequested);
                return;
            }
            if (!_openingLevel)
            {
                try
                {
                    _storyRunner.Tick();
                }
                catch (Exception exception)
                {
                    EndStoryPreview(true);
                    stories.Refuse($"The preview stopped: {exception.Message}");
                    return;
                }
            }
            stories.Update();
        }

        private void EndStoryPreview(bool stopped)
        {
            // Back to editing: helpers, the grid floor, the set's own light and a plain picture; props stay until cleared.
            if (_storyRunner != null)
            {
                _storyRunner.Run(new ManaCommand { Type = "gizmos", Visible = true });
                _storyRunner.Run(new ManaCommand { Type = "floor", Visible = true });
                _storyRunner.Run(new ManaCommand { Type = "stage_light", Value = 1.0f });
                _storyRunner.Run(new ManaCommand { Type = "retro", Visible = false });
            }
            _storyRunner = null;
            _viewModel.Stories.End(stopped);
        }

        // A Scale box handle of the selection dragged to a world point, then where that left the node.
        private void RunScaleBoxCommand(string? name, float[]? position)
        {
            var handle = SceneScaleBoxHandle.Parse(name)
                ?? throw new InvalidDataException($"scale_box: '{name}' is not a handle (e.g. +x, -y, +x-y).");
            if (position is not { Length: 3 } || Context.World.Selection.SelectedNode is not { } node || _transformGizmo == null)
            {
                throw new InvalidDataException("scale_box: needs a selected node and a world 'position' to drag to.");
            }

            var dragged = _transformGizmo.DragBoxHandle(node, handle, new Vector3(position[0], position[1], position[2]));
            ManaCore.Diagnostics.ManaLog.WriteDiagnostic(
                $"Command file: scale_box {handle} {(dragged ? "dragged" : "missed")}; {node.Name} at {node.Position}, scale {node.Scale}");
        }
    }
}
