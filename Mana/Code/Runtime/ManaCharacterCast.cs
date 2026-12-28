using System.Globalization;
using Mana.Code.Nodes;

namespace Mana.Code
{
    /// <summary>One character model: the pack it comes in and its name there.</summary>
    public readonly record struct ManaCharacterId(string Pack, string Name)
    {
        private const char Separator = '|';

        /// <summary>The name to show a player: "character-female-a" is "Female A".</summary>
        public string Label
        {
            get
            {
                if (Pack == ManaCharacterMix.Pack)
                {
                    return "Your own mix";
                }
                return Tidy(Name, "character-");
            }
        }

        /// <summary>The pack's name to show: "kenney_mini-characters" is "Mini Characters".</summary>
        public string PackLabel => Tidy(Pack, "kenney_");

        /// <summary>As a save or a network message keeps it.</summary>
        public override string ToString() => $"{Pack}{Separator}{Name}";

        public static ManaCharacterId Parse(string? text)
        {
            var parts = (text ?? "").Split(Separator);
            if (parts.Length != 2)
            {
                return default;
            }
            return new ManaCharacterId(parts[0], parts[1]);
        }

        private static string Tidy(string? text, string prefix)
        {
            text ??= "";
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[prefix.Length..];
            }
            // Kenney's packs end in a version ("_20", "_1.0").
            var version = text.LastIndexOf('_');
            if (version > 0 && text[(version + 1)..].All(c => char.IsDigit(c) || c == '.'))
            {
                text = text[..version];
            }
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.Replace('-', ' ').Replace('_', ' '));
        }
    }

    /// <summary>The characters a player can be, and their models. The host that spawns the player provides it.</summary>
    public interface IManaCharacterCast
    {
        IReadOnlyList<ManaCharacterId> Characters { get; }

        /// <summary>The characters whose pieces can be mixed (<see cref="ManaCharacterMix"/>); none when the host has no such kit.</summary>
        IReadOnlyList<ManaCharacterSource> Sources => [];

        /// <summary>Whether it is one of <see cref="Characters"/>, or a mix of <see cref="Sources"/> there are.</summary>
        bool Has(ManaCharacterId character)
        {
            if (ManaCharacterMix.Parts(character) is { } keys)
            {
                return keys.All(key => Sources.Any(source => source.Key == key));
            }
            return Characters.Contains(character);
        }

        /// <summary>A fresh rig of a character it <see cref="Has"/> in <paramref name="into"/>, or null when it does not.</summary>
        ManaSkeletalActorNode? Load(ManaCharacterId character, ManaWorld world, ManaScene into);
    }
}
