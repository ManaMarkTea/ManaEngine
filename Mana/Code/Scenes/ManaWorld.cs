using Mana.Code;
using Mana.Code.Materials;
using Mana.Code.Nodes;
using Mana.Code.Renderers;
using Mana.Code.Shapes;
using Mana.Code.UI;
using Mana.Code.Shapes.Loaders;
using ManaCore.Graphics;
using Silk.NET.Maths;
using System.Diagnostics;
using System.Numerics;

namespace Mana
{
    public struct ManaPerformanceLog
    {
        public string Name { get; set; }
        public TimeSpan Duration { get; set; }
    }

    public class ManaWorld : ManaObject
    {

        public new ManaContext Context = null!;

        private List<ManaPerformanceLog> manaPerformanceLogs = new List<ManaPerformanceLog>();

        // Live, per-frame timings (overwritten every frame, unlike manaPerformanceLogs above which is
        // a one-time load history) — keyed so repeated calls update in place instead of growing forever.
        private readonly Dictionary<string, TimeSpan> liveFrameStats = new();

        // Same "overwritten every frame" convention as liveFrameStats, for live status text that isn't a
        // duration (e.g. PlanetNode's streaming counts) -- avoids World Perf needing to know about any
        // particular subsystem; callers just push a name/value pair each frame.
        private readonly Dictionary<string, string> liveFrameStatTexts = new();

        public void RecordFrameStat(string name, TimeSpan duration)
        {
            liveFrameStats[name] = duration;
        }

        public void RecordFrameStatText(string name, string value)
        {
            liveFrameStatTexts[name] = value;
        }

        /// <summary>Read-only view for a perf panel; ManaUI's World Perf panel polls this directly.</summary>
        public IReadOnlyDictionary<string, TimeSpan> LiveFrameStats => liveFrameStats;

        /// <summary>Read-only view of <see cref="RecordFrameStatText"/>'s targets, same reasoning as <see cref="LiveFrameStats"/>.</summary>
        public IReadOnlyDictionary<string, string> LiveFrameStatTexts => liveFrameStatTexts;

        /// <summary>The one-time load-time history, for the same panel's "Load times" section.</summary>
        public IReadOnlyList<ManaPerformanceLog> PerformanceLogs => manaPerformanceLogs;

        public int LastMeshCount { get; private set; }
        private readonly SceneSelectionState sceneSelectionState = new SceneSelectionState();
        public SceneSelectionState Selection => sceneSelectionState;
        private ManaIrradianceDebugScene? irradianceDebugScene;

        public readonly object SceneLock = new();

        public List<Action> PreUpdateFutures { get; set; }
        public List<Action> PostUpdateFutures { get; set; }


        private List<Action> activePreUpdateFutures { get; set; }
        private List<Action> activePostUpdateFutures { get; set; }


        public List<ManaMesh> Meshes { get; set; }

        public List<ManaMaterial> Materials { get; set; }

        public List<ManaScene> Scenes { get; set; }

        public Matrix4x4 ProjectionMatrix { get; set; }

        public Matrix4x4 ViewMatrix { get; set; } = Matrix4x4.Identity;

        public ManaScene DefaultScene { get; set; } = null!;
        public ManaSceneNode CameraNode = null!;
        public CameraComponent MainCamera = null!;

        /// <summary>Extra cameras drawn into rectangles of the window over the main picture (see <see cref="ManaView"/>).</summary>
        public List<ManaView> Views { get; } = new();

        /// <summary>True between <see cref="BeginPlay"/> and <see cref="EndPlay"/>.</summary>
        public bool IsPlaying { get; private set; }

        public ManaIrradianceSettings IrradianceSettings { get; } = new();
        public ManaEnvironmentReflectionSource EnvironmentReflectionSource { get; set; } = new();
        
        /// <summary>Score, health, checkpoint and clock for the current play session; reset by <see cref="BeginPlay"/>.</summary>
        public ManaGameState GameState { get; } = new();
        public Mana.Code.Audio.ManaAudioCueRouter AudioCues { get; } = new();

        private readonly ManaWorldModelImporter modelImporter;

        public ManaSceneNode LoadFromGltf(string sceneFile,
            Func<ManaContext, Matrix4x4, ManaSkeletalActorNode>? skeletalActorFactory = null, ManaScene? into = null)
            => modelImporter.LoadFromGltf(sceneFile, skeletalActorFactory, into);

        public ManaSceneNode LoadFromGltfMemory(ReadOnlyMemory<byte> sceneBytes, string virtualFileName,
            Func<string, byte[]?>? externalAssetResolver = null,
            Func<ManaContext, Matrix4x4, ManaSkeletalActorNode>? skeletalActorFactory = null, ManaScene? into = null)
            => modelImporter.LoadFromGltfMemory(sceneBytes, virtualFileName, externalAssetResolver, skeletalActorFactory, into);

        public ManaWorld() : base(null!)
        {
            modelImporter = new ManaWorldModelImporter(this, manaPerformanceLogs);
            GameState.SoundRequested += AudioCues.Emit;

            Meshes = new List<ManaMesh>();
            Scenes = new List<ManaScene>();
            Materials = new List<ManaMaterial>();

            activePreUpdateFutures = new List<Action>();
            activePostUpdateFutures = new List<Action>();

            PreUpdateFutures = new List<Action>();
            PostUpdateFutures = new List<Action>();
        }

        public void Initialize(ManaContext context)
        {
            Context = context;

            CameraNode = new ManaSceneNode(context, Matrix4x4.Identity);
            CameraNode.Position = new Vector3(6, 3, 10);
            CameraNode.Name = "Main Camera";
            MainCamera = new CameraComponent(CameraNode);
            CameraNode.Components.Add(MainCamera);



            DefaultScene = new ManaScene(context);
            DefaultScene.Name = "Default Scene";
            Scenes.Add(DefaultScene);
            irradianceDebugScene = new ManaIrradianceDebugScene(context, IrradianceSettings);
            irradianceDebugScene.SyncMembership();
        }

       

        private void RunFutures(List<Action> futures, List<Action> activeFutures)
        {
            activeFutures.AddRange(futures);
            futures.Clear();
            foreach (var activeFuture in activeFutures)
            {
                activeFuture();
            }
            activeFutures.Clear();
        }

        /// <summary>Starts every component currently in the scene graph.</summary>
        public void BeginPlay()
        {
            lock (SceneLock)
            {
                if (IsPlaying)
                {
                    return;
                }

                IsPlaying = true;

                // Before the components start, which is when collectibles and hazards register themselves.
                GameState.Reset();
                foreach (var component in CollectSceneComponentsNoLock())
                {
                    component.BeginPlay();
                }
            }
        }

        /// <summary>Stops components in reverse scene order so play-time state can be restored.</summary>
        public void EndPlay()
        {
            lock (SceneLock)
            {
                if (!IsPlaying)
                {
                    return;
                }

                var components = CollectSceneComponentsNoLock();
                for (var i = components.Count - 1; i >= 0; i--)
                {
                    components[i].EndPlay();
                }

                Context?.Audio.StopAll();
                IsPlaying = false;
            }
        }

        private List<ManaComponent> CollectSceneComponentsNoLock()
        {
            var components = new List<ManaComponent>();
            foreach (var scene in Scenes)
            {
                foreach (var node in scene.Children)
                {
                    CollectNodeComponents(node, components);
                }
            }

            return components;
        }

        private static void CollectNodeComponents(ManaSceneNode node, List<ManaComponent> output)
        {
            output.AddRange(node.Components);
            foreach (var child in node.Children)
            {
                CollectNodeComponents(child, output);
            }
        }

        private readonly List<Mana.Code.Components.ManaUiCanvasComponent> _uiCanvases = new();

        /// <summary>Counts world updates, so a reader of <see cref="UiCanvases"/> can tell a fresh list from a stale one.</summary>
        public long UiCanvasPass { get; private set; }

        /// <summary>The UI canvases on live nodes as of the last update.</summary>
        public IReadOnlyList<Mana.Code.Components.ManaUiCanvasComponent> UiCanvases => _uiCanvases;

        public void NoteUiCanvas(Mana.Code.Components.ManaUiCanvasComponent canvas) => _uiCanvases.Add(canvas);

        /// <summary>A new update starts: canvases announce themselves again as it walks the scenes.</summary>
        public void BeginUiCanvasPass()
        {
            _uiCanvases.Clear();
            UiCanvasPass++;
        }

        public void Update()
        {
            BeginUiCanvasPass();
            CameraNode.UpdateTransform();

            ViewMatrix = MainCamera._ViewMatrix;

            //Matrix4x4 projMatrix = Matrix4x4.CreateOrthographic(-800, 800 * aspect, -1000, 1000);
            //Matrix4x4 projMatrix = Matrix4x4.CreateOrthographic(-0.5f, -0.5f * aspect, -1000, 1000);
            //Matrix4x4 projMatrix = Matrix4x4.CreateOrthographic(-50.5f, -50.5f * aspect, -1000, 1000);

            var window = Context.Window;

            float aspect = (float)window.Size.X / window.Size.Y;

            ProjectionMatrix = Matrix4x4.CreatePerspectiveFieldOfView(55.0f.ToRadians(), aspect, 0.001f, 1000.0f);

            // Futures are queued work that ran here for want of anywhere better, so they are the first thing
            // to suspect when this method spikes and the scene walk does not account for it.
            using (ManaCore.Diagnostics.ManaFrameProfiler.Measure("World: Pre-Update Futures"))
            {
                RunFutures(PreUpdateFutures, activePreUpdateFutures);
            }

            using (ManaCore.Diagnostics.ManaFrameProfiler.Measure("World: Await Lock"))
            {
                Monitor.Enter(SceneLock);
            }

            try
            {
                using (ManaCore.Diagnostics.ManaFrameProfiler.Measure("World: Scene Walk"))
                {
                    foreach (var scene in Scenes)
                    {
                        scene.Update();
                    }
                }
            }
            finally
            {
                Monitor.Exit(SceneLock);
            }

            using (ManaCore.Diagnostics.ManaFrameProfiler.Measure("World: Post-Update Futures"))
            {
                RunFutures(PostUpdateFutures, activePostUpdateFutures);
            }

            // A camera riding a spring arm is posed here rather than in CameraNode.UpdateTransform
            // above, because the thing it follows only reaches its final position during the scene
            // update. Doing it first would leave the camera a frame behind its target, which reads as
            // the character sliding around inside the view whenever it moves quickly.
            if (MainCamera.IsAttached)
            {
                MainCamera.ApplyAttachedPose((float)ManaTime.GlobalTime.DeltaTime.TotalSeconds);
                ViewMatrix = MainCamera._ViewMatrix;
            }
            // Views on rigs frame this frame's positions too.
            foreach (var view in Views)
            {
                view.Evaluate((float)ManaTime.GlobalTime.DeltaTime.TotalSeconds);
            }
        }

        // A placed light of intensity 1 lights a table-lamp's worth of floor a metre or so below it.
        private const float LocalLightPowerScale = 8.0f;

        private void CollectLightsFromNode(
            ManaSceneNode node,
            List<(Vector3 Position, Vector3 Color)> output,
            List<(Vector4 Position, Vector4 Color)> local,
            List<int> shadowCasters,
            ref (bool Found, Vector3 Direction, Vector4 Color, bool CastsShadows) sun)
        {
            if (node == null) return;
            foreach (var component in node.Components)
            {
                // A Glow's light is a small point light of its own colour, gathered with the lamps'.
                if (component is Mana.Code.Components.ManaGlowComponent { Enabled: true, LightRange: > 0.0f } glow)
                {
                    if (local.Count < ManaRenderScene.MaxLocalLights)
                    {
                        var at = Vector3.Transform(glow.LightOffset, node.WorldTransform);
                        var glowColor = glow.CurrentColor();
                        var colour = new Vector3(glowColor.X, glowColor.Y, glowColor.Z) * glow.CurrentStrength() * glow.LightIntensity * LocalLightPowerScale;
                        local.Add((new Vector4(at, glow.LightRange), new Vector4(colour, 0.0f)));
                    }

                    continue;
                }

                if (component is not ManaLightSourceComponent { Enabled: true } light)
                {
                    continue;
                }

                if (light.LightType == ManaCore.Graphics.ManaLightType.Directional)
                {
                    // Only the first enabled directional light found is honored -- see
                    // ManaRenderScene.HasSun.
                    if (!sun.Found)
                    {
                        var direction = light.Direction.LengthSquared() > 1e-6f
                            ? Vector3.Normalize(light.Direction)
                            : -Vector3.UnitY;
                        // Intensity rides in w, as the sky's own sun carries it (the shaders take rgb * a).
                        var colour = light.CurrentColor();
                        sun = (true, direction, new Vector4(colour.X, colour.Y, colour.Z, light.Intensity), light.CastsShadows);
                    }

                    continue;
                }

                var current = light.CurrentColor();
                var lightColorVec3 = new Vector3(current.X, current.Y, current.Z);
                if (light.IsGridLight)
                {
                    // Scale by grid light power scale: these sit 256 units up.
                    output.Add((node.WorldTransform.Translation, lightColorVec3 * light.Intensity * 256.0f * 256.0f));
                }
                else if (local.Count < ManaRenderScene.MaxLocalLights)
                {
                    if (light.CastsShadows)
                    {
                        shadowCasters.Add(local.Count);
                    }
                    local.Add((new Vector4(node.WorldTransform.Translation, Math.Max(light.Range, 0.01f)), new Vector4(lightColorVec3 * light.Intensity * LocalLightPowerScale * light.FlickerFactor(ManaCore.Runtime.ManaFrameClock.Seconds), 0.0f)));
                }
            }

            foreach (var child in node.Children)
            {
                CollectLightsFromNode(child, output, local, shadowCasters, ref sun);
            }
        }

        /// <summary>The first component of a kind that <paramref name="accept"/> takes, in any scene: the level's fog, its grade.</summary>
        public T? FindFirst<T>(Func<T, bool> accept) where T : ManaComponent
        {
            T? Find(ManaSceneNode node)
            {
                foreach (var component in node.Components)
                {
                    if (component is T found && accept(found))
                    {
                        return found;
                    }
                }
                foreach (var child in node.Children)
                {
                    if (Find(child) is { } found)
                    {
                        return found;
                    }
                }
                return null;
            }

            lock (SceneLock)
            {
                foreach (var scene in Scenes)
                {
                    foreach (var node in scene.Children)
                    {
                        if (Find(node) is { } found)
                        {
                            return found;
                        }
                    }
                }
            }
            return null;
        }

        // The first enabled probe volume in any scene: one bakes per world.
        private ManaProbeVolumeSettings? FindProbeVolume()
        {
            ManaProbeVolumeSettings? Find(ManaSceneNode node)
            {
                foreach (var component in node.Components)
                {
                    if (component is Mana.Code.Components.ManaProbeVolumeComponent { Enabled: true } volume)
                    {
                        return volume.Settings();
                    }
                }
                foreach (var child in node.Children)
                {
                    if (Find(child) is { } found)
                    {
                        return found;
                    }
                }
                return null;
            }

            // Under the lock: a level loading in the background adds nodes while the render scene is built.
            lock (SceneLock)
            {
                foreach (var scene in Scenes)
                {
                    foreach (var node in scene.Children)
                    {
                        if (Find(node) is { } found)
                        {
                            return found;
                        }
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// A retro filter for the whole world that wins over any RetroFilter script -- the <c>retro</c> script command sets
        /// it, so a video can be shot through the filter without changing the level. Never saved.
        /// </summary>
        public ManaRetroFilterSettings? RetroFilterOverride { get; set; }

        /// <summary>The lens a script is filming with, over any DepthOfField script's; never saved.</summary>
        public ManaDepthOfFieldSettings? DepthOfFieldOverride { get; set; }

        /// <summary>No retro filter at all while set, whatever the scripts say -- a game's intro fading its look away. Never saved.</summary>
        public bool SuppressRetroFilter { get; set; }

        /// <summary>The world's retro filter, as <see cref="FindPostEffects"/> finds it.</summary>
        public ManaRetroFilterSettings? FindRetroFilter() => FindPostEffects(null, out _);

        /// <summary>
        /// Walks every enabled post effect script: returns the first RetroFilter's look (scoped unless some enabled one
        /// covers the screen), <paramref name="scoped"/> the slots no script gives the whole screen, and fills
        /// <paramref name="sceneBits"/>, when given, with the slots each scene's Scene-scoped scripts cover.
        /// </summary>
        public ManaRetroFilterSettings? FindPostEffects(Dictionary<ManaScene, byte>? sceneBits, out byte scoped)
        {
            ManaRetroFilterSettings? retro = null;
            byte enabled = 0;
            byte screen = 0;

            void Find(ManaScene scene, ManaSceneNode node)
            {
                foreach (var component in node.Components)
                {
                    if (component is not Mana.Code.Components.ManaPostEffectComponent { Enabled: true } effect)
                    {
                        continue;
                    }
                    var bit = ManaPostEffects.Bit(effect.Slot);
                    enabled |= bit;
                    if (effect.Scope == ManaPostEffectScope.Screen)
                    {
                        screen |= bit;
                    }
                    else if (effect.Scope == ManaPostEffectScope.Scene && sceneBits != null)
                    {
                        sceneBits[scene] = (byte)(sceneBits.GetValueOrDefault(scene) | bit);
                    }
                    if (effect is Mana.Code.Components.ManaRetroFilterComponent filter)
                    {
                        retro ??= filter.Settings();
                    }
                }
                foreach (var child in node.Children)
                {
                    Find(scene, child);
                }
            }

            lock (SceneLock)
            {
                foreach (var scene in Scenes)
                {
                    foreach (var node in scene.Children)
                    {
                        Find(scene, node);
                    }
                }
            }
            scoped = (byte)(enabled & ~screen);
            if (retro == null)
            {
                return null;
            }
            return retro with { Scoped = ManaPostEffects.Has(scoped, ManaPostEffects.Retro) };
        }

        /// <summary>The placed point lights -- lamps, glows -- as a render scene gets them: xyz position, w range; colour.</summary>
        public List<(Vector4 Position, Vector4 Color)> CollectPlacedLights()
        {
            var grid = new List<(Vector3 Position, Vector3 Color)>();
            var local = new List<(Vector4 Position, Vector4 Color)>();
            (bool Found, Vector3 Direction, Vector4 Color, bool CastsShadows) sun = default;
            lock (SceneLock)
            {
                foreach (var scene in Scenes)
                {
                    foreach (var child in scene.Children)
                    {
                        CollectLightsFromNode(child, grid, local, [], ref sun);
                    }
                }
            }
            return local;
        }

        public ManaRenderScene CreateRenderScene()
        {
            var meshes = new List<ManaRenderMeshInstance>();
            var gpuParticles = new List<ManaGpuParticleEmitter>();
            var collectedLights = new List<(Vector3 Position, Vector3 Color)>();
            var localLights = new List<(Vector4 Position, Vector4 Color)>();
            var shadowCasters = new List<int>();
            (bool Found, Vector3 Direction, Vector4 Color, bool CastsShadows) sun = default;
            ManaRetroFilterSettings? retroFilter = null;
            byte scopedPostEffects = 0;
            var postEffectScenes = new Dictionary<ManaScene, byte>();

            var collectStopwatch = Stopwatch.StartNew();
            // Separately scoped from the walk below because they fail differently: waiting on SceneLock means
            // a background thread is holding the scene, whereas a slow walk means the scene itself is big.
            using (ManaCore.Diagnostics.ManaFrameProfiler.Measure("Scene: Await Lock"))
            {
                Monitor.Enter(SceneLock);
            }

            try
            {
                using (ManaCore.Diagnostics.ManaFrameProfiler.Measure("Scene: Collect Meshes"))
                {
                    // The view's Post FX switch hides screen filters while editing; play always shows them.
                    if (Mana.Code.UI.ManaEditorGizmos.PostEffects || IsPlaying)
                    {
                        retroFilter = FindPostEffects(postEffectScenes, out scopedPostEffects);
                        // The script command's look covers the whole screen.
                        if (RetroFilterOverride != null)
                        {
                            retroFilter = RetroFilterOverride;
                            scopedPostEffects &= (byte)~ManaPostEffects.Bit(ManaPostEffects.Retro);
                        }
                        if (SuppressRetroFilter)
                        {
                            retroFilter = null;
                            scopedPostEffects &= (byte)~ManaPostEffects.Bit(ManaPostEffects.Retro);
                        }
                    }
                    foreach (var scene in Scenes)
                    {
                        scene.CollectRenderMeshInstances(meshes, postEffectScenes.GetValueOrDefault(scene));
                        foreach (var node in scene.Children) node.CollectGpuParticles(gpuParticles);
                    }
                }

                using (ManaCore.Diagnostics.ManaFrameProfiler.Measure("Scene: Collect Lights"))
                {
                    foreach (var scene in Scenes)
                    {
                        foreach (var child in scene.Children)
                        {
                            CollectLightsFromNode(child, collectedLights, localLights, shadowCasters, ref sun);
                        }
                    }
                }
            }
            finally
            {
                Monitor.Exit(SceneLock);
            }
            RecordFrameStat("Scene Graph Collect", collectStopwatch.Elapsed);
            LastMeshCount = meshes.Count;

            var lightPositions = new Vector4[4];
            var lightColors = new Vector4[4];

            // Default grid light definitions (matching ManaIrradianceRenderer defaults)
            const float debugGridSize = 256.0f;
            var defaultPositions = new Vector3[]
            {
                new Vector3(-debugGridSize * 0.5f, debugGridSize, -debugGridSize * 0.5f),
                new Vector3(debugGridSize * 0.5f, debugGridSize, -debugGridSize * 0.5f),
                new Vector3(-debugGridSize * 0.5f, debugGridSize, debugGridSize * 0.5f),
                new Vector3(debugGridSize * 0.5f, debugGridSize, debugGridSize * 0.5f)
            };
            var defaultWeights = new float[] { 1.0f, 0.8f, 0.5f, 0.3f };
            const float gridLightPowerScale = debugGridSize * debugGridSize;

            for (int i = 0; i < 4; i++)
            {
                if (i < collectedLights.Count)
                {
                    lightPositions[i] = new Vector4(collectedLights[i].Position, 1.0f);
                    lightColors[i] = new Vector4(collectedLights[i].Color, 1.0f);
                }
                else
                {
                    // Fall back to default grid lights if none are instantiated in the scene
                    var lightPosition = defaultPositions[i];
                    var lightColor = IrradianceSettings.LightColor.ToVector3()
                        * (IrradianceSettings.LightIntensity * defaultWeights[i])
                        * gridLightPowerScale;

                    lightPositions[i] = new Vector4(lightPosition, 1.0f);
                    lightColors[i] = new Vector4(lightColor, 1.0f);
                }
            }

            var sky = ManaSky.Tick(IrradianceSettings);
            for (var i = 0; i < lightColors.Length; i++)
            {
                var dimmed = new Vector3(lightColors[i].X, lightColors[i].Y, lightColors[i].Z) * sky.SunTint * sky.Daylight;
                lightColors[i] = new Vector4(dimmed, lightColors[i].W);
            }

            // A scene with no sun of its own is lit by the sky's -- sun by day, moon by night -- and casts
            // shadows from it. A level's own directional light still wins.
            if (!sun.Found && ManaSky.Light(sky) is { } skyLight)
            {
                sun = (true, skyLight.Direction, skyLight.Colour, true);
            }

            return new ManaRenderScene
            {
                Sky = sky,
                Wind = ManaWind.Tick(IrradianceSettings),
                Camera = new ManaCameraData(
                    MainCamera._ViewMatrix,
                    MainCamera._ProjectionMatrix,
                    MainCamera.Owner.Position,
                    MainCamera.NearClipPlane,
                    MainCamera.FarClipPlane)
                {
                    PrecisePosition = MainCamera.PrecisePosition,
                    Subject = MainCamera.AttachedRig?.Subject
                },
                Meshes = meshes,
                GpuParticles = gpuParticles,
                IrradianceSettings = IrradianceSettings.Clone(),
                EnvironmentReflectionSource = EnvironmentReflectionSource.Clone(),
                LightPositions = lightPositions,
                LightColors = lightColors,
                LocalLights = localLights,
                PointShadows = ManaRenderScene.AssignPointShadows(localLights, shadowCasters, MainCamera.Owner.Position),
                HasSun = sun.Found,
                SunDirection = sun.Found ? sun.Direction : -Vector3.UnitY,
                SunColor = sun.Found ? sun.Color : Vector4.One,
                SunCastsShadows = sun.Found && sun.CastsShadows,
                ProbeVolume = FindProbeVolume(),
                Fog = FindFirst<Mana.Code.Components.ManaFogComponent>(fog => fog.Enabled)?.Settings(),
                ColorGrade = FindFirst<Mana.Code.Components.ManaColorGradeComponent>(grade => grade.Enabled)?.Settings(),
                DepthOfField = DepthOfFieldOverride ?? FindFirst<Mana.Code.Components.ManaDepthOfFieldComponent>(lens => lens.Enabled)?.Settings(),
                RetroFilter = retroFilter,
                ScopedPostEffects = scopedPostEffects,
                Views = CollectViews()
            };
        }

        private List<ManaRenderView> CollectViews()
        {
            var views = new List<ManaRenderView>();
            var window = Context.Window.Size;
            foreach (var view in Views)
            {
                if (!view.Visible || view.Rect.Z <= 0.0f || view.Rect.W <= 0.0f)
                {
                    continue;
                }
                var camera = view.CameraData(window.X, window.Y, MainCamera.NearClipPlane, MainCamera.FarClipPlane);
                views.Add(new ManaRenderView(camera, view.Rect) { Background = view.Background });
            }
            return views;
        }

    }
}
