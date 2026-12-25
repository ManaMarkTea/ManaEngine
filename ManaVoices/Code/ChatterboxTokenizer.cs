using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ManaVoices
{
    /// <summary>
    /// Chatterbox's text tokenizer, read from its <c>tokenizer.json</c>: a byte-pair encoding over characters with no
    /// pre-tokenizer (a whole line is one word, spaces included), its bracketed tags (<c>[laughter]</c>, <c>[sigh]</c>)
    /// matched first, and the template the model was trained on round it.
    /// </summary>
    public sealed class ChatterboxTokenizer
    {
        public const int Stop = 0;
        public const int Start = 255;
        public const int StartSpeech = 6561;
        public const int StopSpeech = 6562;
        public const int Exaggeration = 6563;

        private readonly Dictionary<string, int> _vocab = new(StringComparer.Ordinal);
        private readonly Dictionary<(string, string), int> _merges = new();
        private readonly Dictionary<string, int> _added = new(StringComparer.Ordinal);
        private readonly Regex? _addedPattern;
        private readonly int _unknown;

        public ChatterboxTokenizer(string tokenizerJson)
        {
            var root = JsonNode.Parse(File.ReadAllText(tokenizerJson, Encoding.UTF8))!.AsObject();
            var model = root["model"]!.AsObject();
            foreach (var (token, id) in model["vocab"]!.AsObject())
            {
                _vocab[token] = id!.GetValue<int>();
            }
            var rank = 0;
            foreach (var merge in model["merges"]!.AsArray())
            {
                // Either "a b" or ["a", "b"], by tokenizers version.
                string left;
                string right;
                if (merge is JsonArray pair)
                {
                    left = pair[0]!.GetValue<string>();
                    right = pair[1]!.GetValue<string>();
                }
                else
                {
                    var text = merge!.GetValue<string>();
                    var space = text.IndexOf(' ', 1);
                    left = text[..space];
                    right = text[(space + 1)..];
                }
                _merges.TryAdd((left, right), rank++);
            }
            foreach (var token in root["added_tokens"]?.AsArray() ?? [])
            {
                _added[token!["content"]!.GetValue<string>()] = token["id"]!.GetValue<int>();
            }
            if (_added.Count > 0)
            {
                var alternatives = _added.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape);
                _addedPattern = new Regex(string.Join("|", alternatives), RegexOptions.CultureInvariant);
            }
            _unknown = _vocab.GetValueOrDefault("[UNK]", 1);
        }

        /// <summary>The model's input for a line: [EXAGGERATION] [START] text [STOP] [START_SPEECH] [START_SPEECH].</summary>
        public long[] EncodeLine(string text)
        {
            var ids = new List<long> { Exaggeration, Start };
            ids.AddRange(Encode(text).Select(id => (long)id));
            ids.AddRange([Stop, StartSpeech, StartSpeech]);
            return ids.ToArray();
        }

        /// <summary>The text's own tokens: tags as themselves, the rest byte-pair encoded.</summary>
        public List<int> Encode(string text)
        {
            var ids = new List<int>();
            var at = 0;
            if (_addedPattern != null)
            {
                foreach (Match match in _addedPattern.Matches(text))
                {
                    EncodePlain(text[at..match.Index], ids);
                    ids.Add(_added[match.Value]);
                    at = match.Index + match.Length;
                }
            }
            EncodePlain(text[at..], ids);
            return ids;
        }

        private void EncodePlain(string text, List<int> ids)
        {
            text = Regex.Replace(text, @"\s+", " ");
            if (text.Length == 0)
            {
                return;
            }
            var symbols = new List<string>();
            var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(text);
            while (enumerator.MoveNext())
            {
                symbols.Add(enumerator.GetTextElement());
            }
            // Merge the lowest-ranked adjacent pair until none is left.
            while (symbols.Count > 1)
            {
                var best = -1;
                var bestRank = int.MaxValue;
                for (var i = 0; i < symbols.Count - 1; i++)
                {
                    if (_merges.TryGetValue((symbols[i], symbols[i + 1]), out var rank) && rank < bestRank)
                    {
                        bestRank = rank;
                        best = i;
                    }
                }
                if (best < 0)
                {
                    break;
                }
                symbols[best] += symbols[best + 1];
                symbols.RemoveAt(best + 1);
            }
            foreach (var symbol in symbols)
            {
                ids.Add(_vocab.GetValueOrDefault(symbol, _unknown));
            }
        }

        /// <summary>Chatterbox's own clean-up before tokenizing: a capital first letter, one space between words,
        /// pauses spelled as commas, plain quotes, and an ending the model knows how to finish on.</summary>
        public static string Normalize(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return "You need to add some text for me to talk.";
            }
            text = Regex.Replace(text.Trim(), @"\s+", " ");
            if (char.IsLower(text[0]))
            {
                text = char.ToUpperInvariant(text[0]) + text[1..];
            }
            (string From, string To)[] replacements =
            [
                ("...", ", "), ("\u2026", ", "), (":", ","), (" - ", ", "), (";", ", "), ("\u2014", "-"), ("\u2013", "-"),
                (" ,", ","), ("\u201c", "\""), ("\u201d", "\""), ("\u2018", "'"), ("\u2019", "'"),
            ];
            foreach (var (from, to) in replacements)
            {
                text = text.Replace(from, to, StringComparison.Ordinal);
            }
            text = text.TrimEnd(' ');
            if (!".!?-,".Contains(text[^1]))
            {
                text += ".";
            }
            return text;
        }
    }
}
