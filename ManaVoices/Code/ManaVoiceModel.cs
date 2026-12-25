namespace ManaVoices
{
    /// <summary>
    /// Where Chatterbox's ONNX files live (the same Voices home voices.py uses, or MANA_VOICES) and fetching the ones
    /// missing from onnx-community/chatterbox-ONNX on Hugging Face, once.
    /// </summary>
    public sealed class ManaVoiceModel
    {
        private const string Source = "https://huggingface.co/onnx-community/chatterbox-ONNX/resolve/main/";

        public ManaVoiceModel(string? languageModel = null)
        {
            Folder = Path.Combine(Home(), "onnx", "chatterbox");
            // The full-precision Llama sounds best; q4 is a sixth the size and quicker on a slow CPU.
            LanguageModel = languageModel ?? Environment.GetEnvironmentVariable("MANA_VOICE_MODEL") ?? "language_model";
        }

        public string Folder { get; }
        public string LanguageModel { get; }

        public static string Home()
        {
            var overridden = Environment.GetEnvironmentVariable("MANA_VOICES");
            if (!string.IsNullOrEmpty(overridden))
            {
                return overridden;
            }
            if (OperatingSystem.IsWindows())
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManaRenderer", "Voices");
            }
            var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (OperatingSystem.IsMacOS())
            {
                return Path.Combine(user, "Library", "Application Support", "ManaRenderer", "Voices");
            }
            var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrEmpty(data))
            {
                data = Path.Combine(user, ".local", "share");
            }
            return Path.Combine(data, "ManaRenderer", "Voices");
        }

        public IEnumerable<string> Files()
        {
            yield return "tokenizer.json";
            foreach (var graph in new[] { "speech_encoder", "embed_tokens", LanguageModel, "conditional_decoder" })
            {
                yield return $"onnx/{graph}.onnx";
                yield return $"onnx/{graph}.onnx_data";
            }
        }

        public string File(string relative)
        {
            return Path.Combine(Folder, relative.Replace('/', Path.DirectorySeparatorChar));
        }

        public bool IsDownloaded => Files().All(name => System.IO.File.Exists(File(name)));

        /// <summary>Fetches whatever is missing (about 3.3 GB with the full Llama), each into a .part file first so an
        /// interrupted download never passes for a whole one.</summary>
        public async Task DownloadAsync(Action<string>? log = null, CancellationToken cancel = default)
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ManaVoices/1.0");
            foreach (var name in Files())
            {
                var target = File(name);
                if (System.IO.File.Exists(target))
                {
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var part = target + ".part";
                using var response = await http.GetAsync(Source + name, HttpCompletionOption.ResponseHeadersRead, cancel);
                response.EnsureSuccessStatusCode();
                var length = response.Content.Headers.ContentLength ?? 0;
                await using (var input = await response.Content.ReadAsStreamAsync(cancel))
                await using (var output = System.IO.File.Create(part))
                {
                    var buffer = new byte[1 << 20];
                    long done = 0;
                    long reported = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancel)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                        done += read;
                        if (done - reported > 100L << 20)
                        {
                            reported = done;
                            log?.Invoke($"Voices: {name} {done >> 20} of {length >> 20} MB");
                        }
                    }
                }
                System.IO.File.Move(part, target, true);
                log?.Invoke($"Voices: {name} downloaded");
            }
        }
    }
}
