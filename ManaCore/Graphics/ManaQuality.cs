using System.Text.RegularExpressions;

namespace ManaCore.Graphics
{
    public enum ManaQualityLevel
    {
        Low,
        Medium,
        High
    }

    /// <summary>
    /// How much the scene costs to draw, as one level: guessed from the GPU's name when the device comes up, lowered in
    /// the browser while frames stay slow (<see cref="ManaAutoQuality"/>), or chosen by the player. Everything here is read
    /// each frame, so a change shows at once. The UI is never touched by it.
    /// </summary>
    public static class ManaQuality
    {
        /// <summary>The player's own choice, which holds whatever the frames do; null is automatic.</summary>
        public static ManaQualityLevel? Choice { get; set; } = Parse(Environment.GetEnvironmentVariable("MANA_QUALITY"));

        /// <summary>What the GPU's name suggests: where automatic starts.</summary>
        public static ManaQualityLevel Detected { get; private set; } = ManaQualityLevel.High;

        /// <summary>The level automatic is at now.</summary>
        public static ManaQualityLevel Automatic { get; set; } = ManaQualityLevel.High;

        public static ManaQualityLevel Level => Choice ?? Automatic;

        /// <summary>Ambient occlusion, SMAA and depth of field: each draws the scene or the screen again.</summary>
        public static bool FullEffects => Level == ManaQualityLevel.High;

        /// <summary>The sky's atmosphere worked out for each pixel; off is gradients with the real stars.</summary>
        public static bool FullSky => Level != ManaQualityLevel.Low;

        /// <summary>The share of its usual distance the sun's shadows reach. Every caster in reach is drawn again.</summary>
        public static float ShadowShare => Level switch
        {
            ManaQualityLevel.Low => 0.4f,
            ManaQualityLevel.Medium => 0.7f,
            _ => 1.0f
        };

        /// <summary>The share of its usual draw distance a game shows its scenery to.</summary>
        public static float DrawShare => Level switch
        {
            ManaQualityLevel.Low => 0.55f,
            ManaQualityLevel.Medium => 0.75f,
            _ => 1.0f
        };

        /// <summary>The share of the scene's resolution it is drawn at, when something measures the frames; null goes by the level.</summary>
        public static float? MeasuredSceneShare { get; set; }

        public static float SceneShare
        {
            get
            {
                if (MeasuredSceneShare is { } measured)
                {
                    return measured;
                }
                if (Level == ManaQualityLevel.Low)
                {
                    return 0.75f;
                }
                return 1.0f;
            }
        }

        /// <summary>Starts automatic at the level for this GPU.</summary>
        public static void StartFor(string gpu)
        {
            Detected = Detect(gpu);
            Automatic = Detected;
        }

        public static ManaQualityLevel? Parse(string? word)
        {
            if (Enum.TryParse<ManaQualityLevel>(word?.Trim(), true, out var level) && Enum.IsDefined(level))
            {
                return level;
            }
            return null;
        }

        /// <summary>
        /// The level for a GPU by its name, as the driver or the browser gives it. A browser may give only the maker and
        /// the family ("amd gcn-5"). An unknown one is taken for a fast one, and the frames tell.
        /// </summary>
        public static ManaQualityLevel Detect(string gpu)
        {
            bool Has(string pattern) => Regex.IsMatch(gpu, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            if (Has(@"swiftshader|llvmpipe|basic render|software|fallback"))
            {
                return ManaQualityLevel.Low;
            }
            if (Has(@"nvidia|geforce|quadro"))
            {
                if (Has(@"fermi|kepler|maxwell|\bGT \d|\bMX ?\d|\b[6-9]\d\dM\b"))
                {
                    return ManaQualityLevel.Medium;
                }
                return ManaQualityLevel.High;
            }
            if (Has(@"\bamd\b|radeon|\bati\b"))
            {
                return DetectAmd(Has);
            }
            if (Has(@"intel"))
            {
                // A card of its own: Arc A770, B580. Arc inside a processor is named without the number.
                if (Has(@"arc.{0,6} [AB]\d{3}\b"))
                {
                    return ManaQualityLevel.High;
                }
                if (Has(@"\bxe|\barc\b|iris|gen-?12"))
                {
                    return ManaQualityLevel.Medium;
                }
                return ManaQualityLevel.Low;
            }
            if (Has(@"apple"))
            {
                return ManaQualityLevel.High;
            }
            if (Has(@"integrated"))
            {
                return ManaQualityLevel.Medium;
            }
            return ManaQualityLevel.High;
        }

        private static ManaQualityLevel DetectAmd(Func<string, bool> has)
        {
            // Inside a processor: Vega 3 to 11, R2 to R7, or plain "Radeon Graphics".
            if (has(@"vega ?\d{1,2}\b(?<!vega ?(56|64))|\bR\d Graphics|radeon(\(tm\))? graphics|\b6[01]0M\b"))
            {
                return ManaQualityLevel.Low;
            }
            if (has(@"\b[6-9]\d\dM\b"))
            {
                return ManaQualityLevel.Medium;
            }
            if (has(@"\bRX\b|radeon pro|radeon vii|vega"))
            {
                return ManaQualityLevel.High;
            }
            if (has(@"gcn|terascale"))
            {
                return ManaQualityLevel.Low;
            }
            return ManaQualityLevel.Medium;
        }
    }
}
