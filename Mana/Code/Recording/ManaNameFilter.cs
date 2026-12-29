using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Mana.Code.Recording
{
    /// <summary>
    /// Whether a name a player typed is fit for others to read. It sees through capitals, accents, repeated letters, figures
    /// for letters and letters spaced out, and lets innocent words that only contain a rude one be. No list catches
    /// everything: this stops the plain ones.
    /// </summary>
    public static class ManaNameFilter
    {
        /// <summary>Rude wherever they are in a word.</summary>
        private static readonly string[] Inside =
        [
            "fuck", "fuk", "shit", "cunt", "bitch", "nigger", "nigga", "faggot", "asshole", "arsehole", "whore", "slut", "pussy", "wanker",
            "dickhead", "cocksuck", "motherf", "retard", "penis", "vagina", "dildo", "blowjob", "jizz", "hitler", "bollock", "tranny", "paedo", "pedophil",
        ];

        /// <summary>Rude only as a word of their own (or with an s): inside others they are innocent.</summary>
        private static readonly string[] Alone =
        [
            "ass", "arse", "cock", "dick", "cum", "tit", "titties", "fag", "rape", "rapist", "anal", "anus", "nazi", "porn", "wank", "twat", "kike", "spic",
            "coon", "chink", "gook", "dyke", "prick", "boner", "kkk", "sex", "pedo", "bastard", "crap", "piss",
        ];

        /// <summary>Bad enough to be looked for across the gaps between words too.</summary>
        private static readonly string[] Across = ["fuck", "cunt", "nigger", "nigga", "faggot"];

        private static readonly string[] Innocent = ["scunthorpe", "matsushita", "shitake", "shiitake", "retardant"];

        private static readonly Regex InsideWord = Any(Inside, "", "");
        private static readonly Regex WholeWord = Any(Alone, "^", "s*$");
        private static readonly Regex AcrossWords = Any(Across, "", "");

        public static bool IsRude(string name)
        {
            var words = Words(name);
            foreach (var word in words)
            {
                if (WholeWord.IsMatch(word) || InsideWord.IsMatch(Innocent.Aggregate(word, (rest, fine) => rest.Replace(fine, ""))))
                {
                    return true;
                }
            }
            return words.Count > 1 && !Innocent.Any(fine => words.Contains(fine)) && AcrossWords.IsMatch(string.Concat(words));
        }

        /// <summary>The same letters without their accents.</summary>
        public static string WithoutAccents(string text)
        {
            string apart;
            try
            {
                // Not FormKD: a browser cannot do it, and throws.
                apart = text.Normalize(NormalizationForm.FormD);
            }
            catch (Exception error) when (error is PlatformNotSupportedException or ArgumentException)
            {
                return text;
            }
            return new string(apart.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        }

        // Each letter may be drawn out, and a double one is at least that: "niger" is a country.
        private static Regex Any(string[] words, string before, string after)
        {
            var patterns = words.Select(word =>
            {
                var pattern = new StringBuilder();
                for (var i = 0; i < word.Length;)
                {
                    var from = i;
                    while (i < word.Length && word[i] == word[from])
                    {
                        i++;
                    }
                    pattern.Append(word[from]).Append('{').Append(i - from).Append(",}");
                }
                return pattern.ToString();
            });
            return new Regex($"{before}(?:{string.Join('|', patterns)}){after}", RegexOptions.CultureInvariant);
        }

        // Lower case letters only, a word to an entry; letters standing alone are read together, as in "a s s".
        private static List<string> Words(string name)
        {
            var words = new List<string>();
            var spelled = new StringBuilder();
            foreach (var piece in Pieces(name))
            {
                var word = Letters(piece);
                if (word.Length == 1)
                {
                    spelled.Append(word);
                    continue;
                }
                Spelled();
                if (word.Length > 0)
                {
                    words.Add(word);
                }
            }
            Spelled();
            return words;

            void Spelled()
            {
                if (spelled.Length > 0)
                {
                    words.Add(spelled.ToString());
                    spelled.Clear();
                }
            }
        }

        private static IEnumerable<string> Pieces(string name)
        {
            var piece = new StringBuilder();
            foreach (var c in WithoutAccents(name))
            {
                if (char.IsLetterOrDigit(c) || c is '@' or '$' or '!')
                {
                    piece.Append(char.ToLowerInvariant(c));
                }
                else if (piece.Length > 0)
                {
                    yield return piece.ToString();
                    piece.Clear();
                }
            }
            if (piece.Length > 0)
            {
                yield return piece.ToString();
            }
        }

        // Figures stand for letters only among letters, and a number on the end is a number: "Turbo 455" is a car.
        private static string Letters(string piece)
        {
            if (!piece.Any(char.IsLetter))
            {
                return "";
            }
            var end = piece.Length;
            while (end > 0 && (char.IsDigit(piece[end - 1]) || piece[end - 1] == '!') && end > 1 && !IsShort(piece))
            {
                end--;
            }
            var word = new StringBuilder();
            foreach (var c in piece.AsSpan(0, end))
            {
                word.Append(c switch
                {
                    '0' => 'o',
                    '1' or '!' => 'i',
                    '3' => 'e',
                    '4' or '@' => 'a',
                    '5' or '$' => 's',
                    '7' => 't',
                    _ => c,
                });
            }
            return new string(word.ToString().Where(char.IsLetter).ToArray());
        }

        // "a55": all but the first in figures is spelling, not a number.
        private static bool IsShort(string piece) => piece.Length == 3 && piece.Count(char.IsLetter) == 1;
    }
}
