// Mana Mark Tea - 2023
global using Mana.Code;
global using Mana.Code.ManaShaders;
global using Mana.Code.Materials;
global using Mana.Code.Renderers;
global using Mana.Code.Shapes;
global using Mana.Code.GameModes;
global using ManaCore.Graphics;
global using ManaGraphics.Code.Graphics;
global using ManaGraphics.Code.Diagnostics;
global using ManaEditor.Code.Loaders;
global using System.Numerics;
global using Silk.NET.Input;
global using Silk.NET.Windowing;

namespace Mana
{
    public class Program
    {
        public static void Main(string[] args)
        {
            try
            {
                // An interactive app streaming terrain churns a heap of gigabytes: keep the collector from
                // blocking every thread for a full collection mid-flight (ManaEditor.csproj picks server GC).
                System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
                ManaUiDensity.RestorePreset();

                var launchOptions = ManaLaunchOptions.Parse(args);
                var backendKind = launchOptions.GraphicsBackend;

#if !MANA_BROWSER
                if (args.Contains("--prepare-level-assets"))
                {
                    var checkout = ManaEditor.Code.Imports.ManaDownloads.Checkout(ManaEditor.Code.Levels.ManaLevelLibrary.ResolveFolder())
                        ?? throw new InvalidOperationException("No checkout to download into.");
                    var progress = new Progress<string>(Console.WriteLine);
                    foreach (var path in ManaEditor.Code.Levels.ManaLevelLibrary.List(Path.Combine(checkout, "Content", "Levels")))
                    {
                        var level = ManaEditor.Code.Levels.ManaLevel.Load(path);
                        if (level.Downloads is { Count: > 0 })
                        {
                            ManaEditor.Code.Imports.ManaLevelDownloads.EnsureAsync(level, checkout, progress).GetAwaiter().GetResult();
                        }
                    }
                    return;
                }

                if (launchOptions.ImportPath != null)
                {
                    var checkout = ManaEditor.Code.Imports.ManaDownloads.Checkout(ManaEditor.Code.Levels.ManaLevelLibrary.ResolveFolder())
                        ?? throw new InvalidOperationException("No checkout to import into.");
                    var levels = ManaEditor.Code.Imports.ManaSceneImporter.EnsureAsync(checkout, Path.GetFullPath(launchOptions.ImportPath),
                        new Progress<string>(Console.WriteLine)).GetAwaiter().GetResult();
                    foreach (var level in levels)
                    {
                        Console.WriteLine($"Level: {Path.GetRelativePath(checkout, level)}");
                    }
                    return;
                }

                if (TryVoices(args))
                {
                    return;
                }

                if (ManaStories.StoryCommand.TryRun(args))
                {
                    return;
                }

                if (launchOptions.PrecacheThumbnails)
                {
                    ManaEditor.Code.Assets.MeshThumbnailCache.PrecacheLibrary(Console.WriteLine);
                    return;
                }
#endif

                // --play skips the editor entirely: same executable, but the game rather than the tool.
                if (launchOptions.PlayLevelPath != null || launchOptions.PlayMenu)
                {
                    var play = new VoxelPlayGameMode(launchOptions.PlayLevelPath, backendKind)
                    {
                        CommandFilePath = launchOptions.CommandFilePath,
                        OffersLevelSelect = launchOptions.PlayMenu,
                        Muted = launchOptions.Mute
                    };
                    play.RunWebGpu(launchOptions.WebGpuBackend);
                    return;
                }

                var game = new VoxelEditorGameMode(backendKind)
                {
                    StartupLevelPath = launchOptions.EditLevelPath,
                    CommandFilePath = launchOptions.CommandFilePath,
                    Muted = launchOptions.Mute
                };
                game.RunWebGpu(launchOptions.WebGpuBackend);
            }
            finally
            {
                ManaConsole.Shutdown();
            }
        }

        /// <summary>ManaVoices' <c>--speak</c>, found by name: apps built on ManaEditor (the phones) carry it without voices.</summary>
        private static bool TryVoices(string[] args)
        {
            var command = Type.GetType("ManaVoices.ManaVoicesCommand, ManaVoices", throwOnError: false);
            if (command?.GetMethod("TryRun", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) is not { } run)
            {
                return false;
            }
            try
            {
                return run.Invoke(null, [args]) is true;
            }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex.InnerException);
                throw;
            }
        }
    }
}
