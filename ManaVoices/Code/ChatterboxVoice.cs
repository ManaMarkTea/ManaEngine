using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ManaVoices
{
    /// <summary>A voice to speak in: what Chatterbox's speech encoder makes of a reference sample, kept to reuse.</summary>
    public sealed record ChatterboxConditionals(
        float[] CondEmbedding, long[] CondEmbeddingShape,
        long[] PromptTokens,
        float[] SpeakerEmbedding, long[] SpeakerEmbeddingShape,
        float[] SpeakerFeatures, long[] SpeakerFeaturesShape);

    /// <summary>How a line is spoken.</summary>
    public sealed record ChatterboxOptions
    {
        /// <summary>0.25 flat .. 0.5 natural .. 1 and up, theatrical.</summary>
        public float Exaggeration { get; init; } = 0.5f;
        /// <summary>0 picks the likeliest token each step (the same take every time); 0.8 is Chatterbox's own.</summary>
        public float Temperature { get; init; } = 0.8f;
        /// <summary>Drops tokens less likely than this share of the likeliest one.</summary>
        public float MinP { get; init; } = 0.05f;
        public float TopP { get; init; } = 1.0f;
        public float RepetitionPenalty { get; init; } = 1.2f;
        /// <summary>About 25 tokens a second of speech.</summary>
        public int MaxTokens { get; init; } = 1000;
        public int? Seed { get; init; }
    }

    /// <summary>
    /// Chatterbox (Resemble AI, MIT) run by ONNX Runtime from the onnx-community export: the speech encoder turns a
    /// reference sample into a voice, a 0.5B Llama writes speech tokens for the text (with a key/value cache), and the
    /// conditional decoder turns tokens into 24 kHz audio. Loaded once; <see cref="Speak"/> is safe from one thread.
    /// </summary>
    public sealed class ChatterboxVoice : IDisposable
    {
        public const int SampleRate = 24000;
        private const int Layers = 30;
        private const int KeyValueHeads = 16;
        private const int HeadSize = 64;
        // Chatterbox conditions on the first ten seconds of a sample.
        private const int ReferenceSeconds = 10;

        private readonly InferenceSession _speechEncoder;
        private readonly InferenceSession _embedTokens;
        private readonly InferenceSession _languageModel;
        private readonly InferenceSession _decoder;
        private readonly ChatterboxTokenizer _tokenizer;
        private readonly Dictionary<string, ChatterboxConditionals> _voices = new(StringComparer.OrdinalIgnoreCase);
        private readonly Action<string>? _log;

        public ChatterboxVoice(ManaVoiceModel model, Action<string>? log = null)
        {
            var clock = Stopwatch.StartNew();
            _log = log;
            var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
            // Each graph takes seconds to optimize; side by side they load in the time of the slowest.
            var encoder = Task.Run(() => new InferenceSession(model.File("onnx/speech_encoder.onnx"), options));
            var embed = Task.Run(() => new InferenceSession(model.File("onnx/embed_tokens.onnx"), options));
            var language = Task.Run(() => new InferenceSession(model.File($"onnx/{model.LanguageModel}.onnx"), options));
            var decoder = Task.Run(() => new InferenceSession(model.File("onnx/conditional_decoder.onnx"), options));
            _speechEncoder = encoder.Result;
            _embedTokens = embed.Result;
            _languageModel = language.Result;
            _decoder = decoder.Result;
            _tokenizer = new ChatterboxTokenizer(model.File("tokenizer.json"));
            log?.Invoke($"Chatterbox loaded ({model.LanguageModel}) in {clock.Elapsed.TotalSeconds:0.0} s");
        }

        public ChatterboxTokenizer Tokenizer => _tokenizer;

        /// <summary>The voice of a WAV sample, worked out once per file.</summary>
        public ChatterboxConditionals VoiceOf(string referenceWav)
        {
            var key = Path.GetFullPath(referenceWav);
            if (_voices.TryGetValue(key, out var known))
            {
                return known;
            }
            var (samples, rate) = ManaWave.Read(referenceWav);
            samples = ManaWave.Resample(samples, rate, SampleRate);
            if (samples.Length > SampleRate * ReferenceSeconds)
            {
                samples = samples[..(SampleRate * ReferenceSeconds)];
            }
            var voice = Encode(samples);
            _voices[key] = voice;
            return voice;
        }

        public ChatterboxConditionals Encode(float[] samples24k)
        {
            using var audio = OrtValue.CreateTensorValueFromMemory(samples24k, [1, samples24k.Length]);
            using var outputs = _speechEncoder.Run(new RunOptions(), ["audio_values"], [audio], _speechEncoder.OutputNames);
            return new ChatterboxConditionals(
                outputs[0].GetTensorDataAsSpan<float>().ToArray(), outputs[0].GetTensorTypeAndShape().Shape,
                outputs[1].GetTensorDataAsSpan<long>().ToArray(),
                outputs[2].GetTensorDataAsSpan<float>().ToArray(), outputs[2].GetTensorTypeAndShape().Shape,
                outputs[3].GetTensorDataAsSpan<float>().ToArray(), outputs[3].GetTensorTypeAndShape().Shape);
        }

        /// <summary>Speaks one line (normalized as Chatterbox does) in a voice: 24 kHz mono samples.</summary>
        public float[] Speak(string text, ChatterboxConditionals voice, ChatterboxOptions? options = null)
        {
            options ??= new ChatterboxOptions();
            var clock = Stopwatch.StartNew();
            var tokens = Generate(ChatterboxTokenizer.Normalize(text), voice, options);
            var generating = clock.Elapsed.TotalSeconds;
            var speech = new long[voice.PromptTokens.Length + tokens.Count];
            voice.PromptTokens.CopyTo(speech, 0);
            for (var i = 0; i < tokens.Count; i++)
            {
                speech[voice.PromptTokens.Length + i] = tokens[i];
            }
            using var speechTokens = OrtValue.CreateTensorValueFromMemory(speech, [1, speech.Length]);
            using var speaker = OrtValue.CreateTensorValueFromMemory(voice.SpeakerEmbedding, voice.SpeakerEmbeddingShape);
            using var features = OrtValue.CreateTensorValueFromMemory(voice.SpeakerFeatures, voice.SpeakerFeaturesShape);
            using var outputs = _decoder.Run(new RunOptions(), ["speech_tokens", "speaker_embeddings", "speaker_features"],
                [speechTokens, speaker, features], [_decoder.OutputNames[0]]);
            _log?.Invoke($"    {tokens.Count} tokens in {generating:0.00} s ({tokens.Count / Math.Max(generating, 1e-6):0} a second), decoded in {clock.Elapsed.TotalSeconds - generating:0.00} s");
            return outputs[0].GetTensorDataAsSpan<float>().ToArray();
        }

        /// <summary>The speech tokens for a line, without the start and stop tokens.</summary>
        private List<long> Generate(string text, ChatterboxConditionals voice, ChatterboxOptions options)
        {
            var ids = _tokenizer.EncodeLine(text);
            var positions = new long[ids.Length];
            for (var i = 0; i < ids.Length; i++)
            {
                positions[i] = 0;
                if (ids[i] < ChatterboxTokenizer.StartSpeech)
                {
                    positions[i] = i - 1;
                }
            }
            var random = new Random(options.Seed ?? Environment.TickCount);
            var exaggeration = new[] { options.Exaggeration };
            var textEmbeds = Embed(ids, positions, exaggeration, out var hidden);

            // The voice's conditioning goes in front of the text.
            var condLength = (int)voice.CondEmbeddingShape[1];
            var length = condLength + ids.Length;
            var first = new float[length * hidden];
            voice.CondEmbedding.AsSpan(0, condLength * hidden).CopyTo(first);
            textEmbeds.CopyTo(first.AsSpan(condLength * hidden));

            var inputNames = new List<string> { "inputs_embeds", "attention_mask" };
            var past = new List<OrtValue>();
            for (var layer = 0; layer < Layers; layer++)
            {
                foreach (var kind in new[] { "key", "value" })
                {
                    inputNames.Add($"past_key_values.{layer}.{kind}");
                    past.Add(OrtValue.CreateAllocatedTensorValue(OrtAllocator.DefaultInstance, TensorElementType.Float,
                        [1, KeyValueHeads, 0, HeadSize]));
                }
            }
            var outputNames = _languageModel.OutputNames;
            IDisposableReadOnlyCollection<OrtValue>? previous = null;
            var generated = new List<long> { ChatterboxTokenizer.StartSpeech };
            var seen = new HashSet<long> { ChatterboxTokenizer.StartSpeech };
            var embeds = first;
            var embedLength = length;
            var mask = new long[length];
            Array.Fill(mask, 1L);
            try
            {
                for (var step = 0; step < options.MaxTokens; step++)
                {
                    using var embedValue = OrtValue.CreateTensorValueFromMemory(embeds, [1, embedLength, hidden]);
                    using var maskValue = OrtValue.CreateTensorValueFromMemory(mask, [1, mask.Length]);
                    var inputs = new List<OrtValue> { embedValue, maskValue };
                    inputs.AddRange(past);
                    var outputs = _languageModel.Run(new RunOptions(), inputNames, inputs, outputNames);
                    if (previous == null)
                    {
                        foreach (var value in past)
                        {
                            value.Dispose();
                        }
                    }
                    previous?.Dispose();
                    previous = outputs;
                    past = outputs.Skip(1).ToList();

                    var logits = outputs[0].GetTensorDataAsSpan<float>();
                    var vocab = (int)outputs[0].GetTensorTypeAndShape().Shape[2];
                    var last = logits.Slice(logits.Length - vocab, vocab).ToArray();
                    var next = Pick(last, seen, options, random);
                    generated.Add(next);
                    seen.Add(next);
                    if (next == ChatterboxTokenizer.StopSpeech)
                    {
                        break;
                    }

                    embeds = Embed([next], [step + 1], exaggeration, out _);
                    embedLength = 1;
                    mask = new long[mask.Length + 1];
                    Array.Fill(mask, 1L);
                }
            }
            finally
            {
                if (previous == null)
                {
                    foreach (var value in past)
                    {
                        value.Dispose();
                    }
                }
                previous?.Dispose();
            }
            // Tokens past the speech range (the stop token, a stray text token) are not speech.
            return generated.Skip(1).Where(token => token < ChatterboxTokenizer.StartSpeech).ToList();
        }

        private float[] Embed(long[] ids, long[] positions, float[] exaggeration, out int hidden)
        {
            using var idValue = OrtValue.CreateTensorValueFromMemory(ids, [1, ids.Length]);
            using var positionValue = OrtValue.CreateTensorValueFromMemory(positions, [1, positions.Length]);
            using var exaggerationValue = OrtValue.CreateTensorValueFromMemory(exaggeration, [1]);
            using var outputs = _embedTokens.Run(new RunOptions(), ["input_ids", "position_ids", "exaggeration"],
                [idValue, positionValue, exaggerationValue], [_embedTokens.OutputNames[0]]);
            hidden = (int)outputs[0].GetTensorTypeAndShape().Shape[2];
            return outputs[0].GetTensorDataAsSpan<float>().ToArray();
        }

        /// <summary>The next token: repetition penalty, then the likeliest (temperature 0) or a sample after
        /// temperature, min-p and top-p, as Chatterbox's own generate does.</summary>
        private static long Pick(float[] logits, HashSet<long> seen, ChatterboxOptions options, Random random)
        {
            foreach (var token in seen)
            {
                if (token < logits.Length)
                {
                    var score = logits[token];
                    if (score < 0)
                    {
                        logits[token] = score * options.RepetitionPenalty;
                    }
                    else
                    {
                        logits[token] = score / options.RepetitionPenalty;
                    }
                }
            }
            var best = 0;
            for (var i = 1; i < logits.Length; i++)
            {
                if (logits[i] > logits[best])
                {
                    best = i;
                }
            }
            if (options.Temperature <= 0)
            {
                return best;
            }
            var probabilities = new double[logits.Length];
            var top = logits[best] / options.Temperature;
            double total = 0;
            for (var i = 0; i < logits.Length; i++)
            {
                probabilities[i] = Math.Exp(logits[i] / options.Temperature - top);
                total += probabilities[i];
            }
            var floor = options.MinP * probabilities[best];
            var order = Enumerable.Range(0, logits.Length).Where(i => probabilities[i] >= floor)
                .OrderByDescending(i => probabilities[i]).ToList();
            var kept = new List<int>();
            double mass = 0;
            foreach (var i in order)
            {
                kept.Add(i);
                mass += probabilities[i] / total;
                if (mass >= options.TopP)
                {
                    break;
                }
            }
            var keptTotal = kept.Sum(i => probabilities[i]);
            var draw = random.NextDouble() * keptTotal;
            foreach (var i in kept)
            {
                draw -= probabilities[i];
                if (draw <= 0)
                {
                    return i;
                }
            }
            return kept[^1];
        }

        public void Dispose()
        {
            _speechEncoder.Dispose();
            _embedTokens.Dispose();
            _languageModel.Dispose();
            _decoder.Dispose();
        }
    }
}
