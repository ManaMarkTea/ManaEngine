namespace ManaEditor.iOS;

[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    public static void Main(string[] args)
    {
        // The engine finds Content/ and Assets/ beside its working folder, as when run from the repo: the app carries
        // them in Game/, laid out the same. Its bundle is read-only, so the log goes to Documents (the Files app).
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Trace($"Unhandled: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => Trace($"Unobserved task exception: {e.Exception}");
        Trace("Main");
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        Environment.SetEnvironmentVariable("MANA_LOG_ROOT", documents);
        Environment.CurrentDirectory = Path.Combine(NSBundle.MainBundle.BundlePath, "Game");
        IosEmoji.Install();
        IosImageDecoder.Install();
        IosAudioBackend.Install();
        Trace($"Game folder {Environment.CurrentDirectory}, exists {Directory.Exists(Environment.CurrentDirectory)}");
        UIApplication.Main(args, null, typeof(AppDelegate));
        Trace("UIApplication.Main returned");
    }

    /// <summary>A startup step on the console, which `deploy-ios-from-windows.ps1 -Console` shows.</summary>
    public static void Trace(string message) => Console.WriteLine($"[ManaEditor.iOS] {message}");

    // How much more the app may use before iOS stops it: GPU memory counts here too, unlike the GC's figures.
    [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.dylib")]
    private static extern nuint os_proc_available_memory();

    public static string MemoryReport()
    {
        var info = GC.GetGCMemoryInfo();
        return $"heap {info.HeapSizeBytes / 1048576} MB, committed {info.TotalCommittedBytes / 1048576} MB, "
            + $"left to the app {(ulong)os_proc_available_memory() / 1048576} MB, process {Environment.WorkingSet / 1048576} MB";
    }

    public override void WillTerminate(UIApplication application) => Trace("WillTerminate");

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions) => true;
}

/// <summary>The app's one window (iOS 26 makes every window belong to a scene; Info.plist names this class).</summary>
[Register("SceneDelegate")]
public sealed class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        AppDelegate.Trace($"Scene connecting: {scene.GetType().Name}");
        if (scene is not UIWindowScene windowScene)
        {
            return;
        }
        Window = new UIWindow(windowScene)
        {
            RootViewController = new GameViewController(),
            OverrideUserInterfaceStyle = UIUserInterfaceStyle.Dark,
        };
        Window.MakeKeyAndVisible();
    }
}
