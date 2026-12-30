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
        IosInterpretedMethods.Start(documents);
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

    [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.dylib")]
    private static extern uint mach_task_self();

    [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.dylib")]
    private static extern unsafe int task_info(uint task, int flavor, ulong* info, ref uint count);

    public static unsafe string MemoryReport()
    {
        var info = GC.GetGCMemoryInfo();
        var report = $"heap {info.HeapSizeBytes / 1048576} MB, committed {info.TotalCommittedBytes / 1048576} MB, "
            + $"left to the app {(ulong)os_proc_available_memory() / 1048576} MB";
        // TASK_VM_INFO (22): virtual size, footprint and the address range the app may map in.
        var vm = stackalloc ulong[64];
        uint count = 128;
        if (task_info(mach_task_self(), 22, vm, ref count) == 0)
        {
            report += $", virtual {vm[0] / 1048576} MB, regions {(uint)vm[1]}, footprint {vm[18] / 1048576} MB, address range {(vm[20] - vm[19]) / 1048576} MB";
        }
        return report;
    }

    [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.dylib")]
    private static extern unsafe int mach_vm_region(uint task, ulong* address, ulong* size, int flavor, uint* info, uint* count, uint* objectName);

    // The address space by VM tag (1-4 malloc, 0 plain mmap such as the GC's), largest first: who reserves it.
    public static unsafe string AddressSpaceReport()
    {
        var byTag = new Dictionary<uint, ulong>();
        var untaggedSizes = new Dictionary<ulong, int>();
        ulong address = 0;
        var info = stackalloc uint[16];
        while (true)
        {
            ulong size = 0;
            uint count = 16;
            uint objectName = 0;
            // VM_REGION_EXTENDED_INFO (13): its second field is the region's user tag.
            if (mach_vm_region(mach_task_self(), &address, &size, 13, info, &count, &objectName) != 0)
            {
                break;
            }
            byTag.TryGetValue(info[1], out var total);
            byTag[info[1]] = total + size;
            if (info[1] == 0)
            {
                untaggedSizes.TryGetValue(size, out var seen);
                untaggedSizes[size] = seen + 1;
            }
            address += size;
        }
        return string.Join(", ", byTag.OrderByDescending(pair => pair.Value).Take(8).Select(pair => $"tag {pair.Key} {pair.Value / 1048576} MB"))
            + "; tag 0 by size: " + string.Join(", ", untaggedSizes.OrderByDescending(pair => pair.Key * (ulong)pair.Value).Take(8).Select(pair => $"{pair.Value} x {pair.Key / 1024} KB"));
    }

    // Whether the system will still map memory at all, when the GC says it is out.
    public static unsafe string NativeProbe()
    {
        var result = "";
        foreach (var megabytes in new[] { 4, 64, 512 })
        {
            var block = System.Runtime.InteropServices.NativeMemory.Alloc((nuint)megabytes * 1048576);
            var outcome = "ok";
            if (block == null)
            {
                outcome = "failed";
            }
            result += $" native {megabytes} MB {outcome};";
            System.Runtime.InteropServices.NativeMemory.Free(block);
        }
        return result;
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
        IosGameCenter.SignIn();
    }
}
