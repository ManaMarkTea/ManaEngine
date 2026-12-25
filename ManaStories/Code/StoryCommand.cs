namespace ManaStories
{
    /// <summary>
    /// `--story &lt;story.json&gt; [--check] [--draft] [--script-only] [--encode-only] [--shot 3|2,4] [--out file.mp4]
    /// [--takes folder] [--host app.dll] [--ffmpeg path] [--root folder]`: a story made into a reel by the app itself.
    /// </summary>
    public static class StoryCommand
    {
        public static bool TryRun(string[] args)
        {
            var at = Array.FindIndex(args, arg => arg.Equals("--story", StringComparison.OrdinalIgnoreCase));
            if (at < 0)
            {
                return false;
            }
            if (at + 1 >= args.Length)
            {
                throw new ArgumentException("--story needs a story file");
            }
            string? Value(string name)
            {
                var index = Array.FindIndex(args, arg => arg.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (index >= 0 && index + 1 < args.Length)
                {
                    return args[index + 1];
                }
                return null;
            }
            bool Flag(string name) => args.Any(arg => arg.Equals(name, StringComparison.OrdinalIgnoreCase));

            var root = Value("--root") ?? Environment.CurrentDirectory;
            var workspace = new StoryWorkspace(root, StoryWorkspace.FindEngine(root));
            var story = StoryChecker.Load(Path.GetFullPath(args[at + 1]));
            if (Value("--shot") is { } shots)
            {
                story = StoryMaker.OnlyShots(story, shots);
            }
            if (Flag("--check"))
            {
                var problems = StoryChecker.Validate(story, workspace);
                if (problems.Count == 0)
                {
                    Console.WriteLine("The story checks out.");
                }
                else
                {
                    Console.WriteLine(string.Join("\n", problems));
                    Environment.ExitCode = 1;
                }
                return true;
            }
            var made = StoryMaker.Make(story, workspace, new StoryMakeOptions
            {
                Draft = Flag("--draft"),
                ScriptOnly = Flag("--script-only"),
                EncodeOnly = Flag("--encode-only"),
                Out = Value("--out"),
                Takes = Value("--takes"),
                Host = Value("--host"),
                Ffmpeg = Value("--ffmpeg"),
            });
            if (made != null)
            {
                Console.WriteLine(made);
            }
            return true;
        }
    }
}
