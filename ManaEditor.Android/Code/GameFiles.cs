using global::Android.Content;

namespace ManaEditor.Android;

/// <summary>
/// The game's files ship as apk assets under Game/, but the engine reads files by path (Content/, Assets/ beside its
/// working folder, as from the repo). They are unpacked into the app's files folder once per install of a new apk.
/// </summary>
public static class GameFiles
{
    public static string Unpack(Context context)
    {
        var folder = Path.Combine(context.FilesDir!.AbsolutePath, "Game");
        var stamp = Path.Combine(folder, ".unpacked");
        var package = context.PackageManager!.GetPackageInfo(context.PackageName!, 0)!;
        var version = package.LastUpdateTime.ToString();
        if (File.Exists(stamp) && File.ReadAllText(stamp) == version)
        {
            return folder;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
        var assets = context.Assets!;
        string[] files;
        using (var list = new StreamReader(assets.Open("Game/files.txt")))
        {
            files = list.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        long bytes = 0;
        foreach (var file in files)
        {
            var target = Path.Combine(context.FilesDir.AbsolutePath, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var source = assets.Open(file);
            using var output = File.Create(target);
            source.CopyTo(output);
            bytes += output.Length;
        }
        File.WriteAllText(stamp, version);
        AndroidLog.Trace($"Unpacked {files.Length} game files ({bytes / 1048576} MB) in {clock.ElapsedMilliseconds} ms");
        return folder;
    }
}
