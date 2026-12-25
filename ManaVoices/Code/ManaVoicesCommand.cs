namespace ManaVoices
{
    /// <summary>`--speak requests.json results.json [--voice-model language_model_q4]`: voices.py's speak without Python.</summary>
    public static class ManaVoicesCommand
    {
        public static bool TryRun(string[] args)
        {
            var at = Array.FindIndex(args, arg => arg.Equals("--speak", StringComparison.OrdinalIgnoreCase));
            if (at < 0)
            {
                return false;
            }
            if (at + 2 >= args.Length)
            {
                throw new ArgumentException("--speak needs a requests file and a results file");
            }
            string? languageModel = null;
            var modelAt = Array.FindIndex(args, arg => arg.Equals("--voice-model", StringComparison.OrdinalIgnoreCase));
            if (modelAt >= 0 && modelAt + 1 < args.Length)
            {
                languageModel = args[modelAt + 1];
            }
            var model = new ManaVoiceModel(languageModel);
            if (!model.IsDownloaded)
            {
                Console.WriteLine($"Voices: fetching Chatterbox into {model.Folder} (once)");
                model.DownloadAsync(Console.WriteLine).GetAwaiter().GetResult();
            }
            using var voice = new ChatterboxVoice(model, Console.WriteLine);
            ManaVoiceLines.Speak(voice, args[at + 1], args[at + 2], Console.WriteLine);
            return true;
        }
    }
}
