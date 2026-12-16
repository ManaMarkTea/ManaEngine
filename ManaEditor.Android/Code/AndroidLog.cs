namespace ManaEditor.Android;

/// <summary>Startup steps and memory on logcat under the tag "Mana" (adb logcat -s Mana DOTNET).</summary>
public static class AndroidLog
{
    public static void Trace(string message) => global::Android.Util.Log.Info("Mana", message);

    public static string MemoryReport()
    {
        var info = GC.GetGCMemoryInfo();
        var memory = new global::Android.App.ActivityManager.MemoryInfo();
        (global::Android.App.Application.Context.GetSystemService(global::Android.Content.Context.ActivityService) as global::Android.App.ActivityManager)?.GetMemoryInfo(memory);
        return $"heap {info.HeapSizeBytes / 1048576} MB, committed {info.TotalCommittedBytes / 1048576} MB, "
            + $"native {(global::Android.OS.Debug.NativeHeapAllocatedSize / 1048576)} MB, device free {memory.AvailMem / 1048576} MB, low {memory.LowMemory}";
    }
}
