using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ManaVoices
{
    /// <summary>
    /// voices.py's speak, in process: each request's segments spoken one by one in its reference voice, trimmed,
    /// joined with `gap` seconds between, levelled, written as a WAV, and listed with exact segment times and
    /// estimated word times. Same request and result JSON, so Reels and the stories read either.
    /// </summary>
    public static class ManaVoiceLines
    {
        private const double LeadIn = 0.15;
        private const double Tail = 0.2;
        private const double TargetRmsDb = -20;
        private const double SilenceDb = -45;

        public static void Speak(ChatterboxVoice voice, string requestsPath, string resultsPath, Action<string>? log = null)
        {
            var requests = JsonNode.Parse(File.ReadAllText(requestsPath))!.AsArray();
            var results = new JsonArray();
            const int rate = ChatterboxVoice.SampleRate;
            foreach (var node in requests)
            {
                var request = node!.AsObject();
                var outPath = (string)request["out"]!;
                var reference = (string?)request["reference"];
                if (string.IsNullOrEmpty(reference) || !File.Exists(reference))
                {
                    throw new FileNotFoundException($"No reference sample at {reference}");
                }
                var conditionals = voice.VoiceOf(reference);
                var gap = ReadDouble(request, "gap", 0.25);
                int? seed = null;
                if (request["seed"] != null)
                {
                    seed = (int)ReadDouble(request, "seed", 0);
                }
                var options = new ChatterboxOptions
                {
                    Exaggeration = (float)ReadDouble(request, "exaggeration", 0.5),
                    Seed = seed,
                };
                var pieces = new List<float[]> { new float[(int)(rate * LeadIn)] };
                var transcript = new JsonArray();
                var at = LeadIn;
                var segments = request["segments"]!.AsArray();
                for (var index = 0; index < segments.Count; index++)
                {
                    var text = (string)segments[index]!;
                    if (index > 0)
                    {
                        pieces.Add(new float[(int)(rate * gap)]);
                        at += gap;
                    }
                    var started = DateTime.UtcNow;
                    // Each segment gets its own seed so a line re-spoken alone sounds as it did in the whole request.
                    var segmentOptions = options;
                    if (seed.HasValue)
                    {
                        segmentOptions = options with { Seed = seed.Value + index };
                    }
                    var spoken = Trim(voice.Speak(text, conditionals, segmentOptions), rate);
                    pieces.Add(spoken);
                    var length = spoken.Length / (double)rate;
                    log?.Invoke($"  \"{text}\": {length:0.00} s in {(DateTime.UtcNow - started).TotalSeconds:0.0} s");
                    transcript.Add(new JsonObject
                    {
                        ["start"] = Math.Round(at, 3),
                        ["end"] = Math.Round(at + length, 3),
                        ["text"] = text,
                        ["words"] = WordTimes(spoken, rate, text, at),
                    });
                    at += length;
                }
                pieces.Add(new float[(int)(rate * Tail)]);
                var samples = Normalise(pieces.SelectMany(piece => piece).ToArray());
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
                ManaWave.Write(outPath, samples, rate, "Chatterbox (Resemble AI) via ManaVoices: synthetic speech");
                var seconds = Math.Round(samples.Length / (double)rate, 3);
                log?.Invoke($"  {Path.GetFileName(outPath)}: {seconds:0.00} s");
                results.Add(new JsonObject { ["out"] = outPath, ["seconds"] = seconds, ["transcript"] = transcript });
            }
            File.WriteAllText(resultsPath, results.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        private static double ReadDouble(JsonObject request, string name, double fallback)
        {
            var value = request[name];
            if (value == null)
            {
                return fallback;
            }
            return value.GetValue<double>();
        }

        /// <summary>Cuts the silence the model leaves around a line, keeping 30 ms of air, and eases the ends in and
        /// out: a waveform stopped mid-swing against silence clicks.</summary>
        public static float[] Trim(float[] samples, int rate)
        {
            var loud = LoudWindows(samples, rate, out var window);
            var first = Array.IndexOf(loud, true);
            if (first < 0)
            {
                return [];
            }
            var last = Array.LastIndexOf(loud, true);
            var start = Math.Max(0, first - 3) * window;
            var end = Math.Min(samples.Length, (last + 1 + 3) * window);
            var cut = samples[start..end];
            var ramp = Math.Min(rate / 100, cut.Length / 2);
            for (var i = 0; i < ramp; i++)
            {
                var gain = i / (float)Math.Max(1, ramp - 1);
                cut[i] *= gain;
                cut[cut.Length - 1 - i] *= gain;
            }
            return cut;
        }

        private static bool[] LoudWindows(float[] samples, int rate, out int window)
        {
            window = Math.Max(1, rate / 100);
            var count = samples.Length / window;
            var loud = new bool[count];
            var threshold = Math.Pow(10, SilenceDb / 20);
            for (var w = 0; w < count; w++)
            {
                double sum = 0;
                for (var i = w * window; i < (w + 1) * window; i++)
                {
                    sum += samples[i] * samples[i];
                }
                loud[w] = Math.Sqrt(sum / window) > threshold;
            }
            return loud;
        }

        public static float[] Normalise(float[] samples)
        {
            if (samples.Length == 0)
            {
                return samples;
            }
            double sum = 0;
            foreach (var sample in samples)
            {
                sum += sample * sample;
            }
            var rms = Math.Sqrt(sum / samples.Length);
            var gain = 1.0;
            if (rms > 0)
            {
                gain = Math.Pow(10, TargetRmsDb / 20) / rms;
            }
            var peak = samples.Max(Math.Abs) * gain;
            if (peak > 0.97)
            {
                gain *= 0.97 / peak;
            }
            var result = new float[samples.Length];
            for (var i = 0; i < samples.Length; i++)
            {
                result[i] = (float)(samples[i] * gain);
            }
            return result;
        }

        /// <summary>Word times without a recognizer: the voiced stretch of the line shared out by each word's length,
        /// so pauses between phrases fall between words rather than inside them. Close enough for captions.</summary>
        public static JsonArray WordTimes(float[] samples, int rate, string text, double offset)
        {
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Where(word => Regex.IsMatch(word, @"\w")).ToList();
            var result = new JsonArray();
            if (words.Count == 0)
            {
                return result;
            }
            var loud = LoudWindows(samples, rate, out var window);
            var voiced = new List<int>();
            for (var w = 0; w < loud.Length; w++)
            {
                if (loud[w])
                {
                    voiced.Add(w);
                }
            }
            var seconds = window / (double)rate;
            var total = words.Sum(word => Math.Max(1, word.Length));
            var used = 0;
            foreach (var word in words)
            {
                var weight = Math.Max(1, word.Length);
                double start;
                double end;
                if (voiced.Count == 0)
                {
                    var span = samples.Length / (double)rate;
                    start = span * used / total;
                    end = span * (used + weight) / total;
                }
                else
                {
                    var from = Math.Min(voiced.Count - 1, voiced.Count * used / total);
                    var to = Math.Min(voiced.Count - 1, Math.Max(from, voiced.Count * (used + weight) / total - 1));
                    start = voiced[from] * seconds;
                    end = (voiced[to] + 1) * seconds;
                }
                used += weight;
                end = Math.Max(end, start + 0.05);
                result.Add(new JsonArray(Math.Round(offset + start, 3), Math.Round(offset + end, 3), word));
            }
            return result;
        }
    }
}
