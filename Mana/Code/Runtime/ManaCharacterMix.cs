namespace Mana.Code
{
    /// <summary>The pieces a mixed character is put together from.</summary>
    public enum ManaCharacterSlot
    {
        Head,
        Torso,
        Arms,
        Legs
    }

    /// <summary>
    /// A character that can lend its pieces: its <paramref name="Key"/> in saves and over the network, the name shown,
    /// the skin its hands and face share, and the styles it belongs to ("pirate", "robot").
    /// </summary>
    public sealed record ManaCharacterSource(string Key, string Name, string Skin, IReadOnlyList<string> Tags);

    /// <summary>
    /// A character mixed from others' pieces, a source for each <see cref="ManaCharacterSlot"/>. Written as a
    /// <see cref="ManaCharacterId"/> of the pack <see cref="Pack"/>, so it is saved, sent and worn as any other.
    /// </summary>
    public static class ManaCharacterMix
    {
        public const string Pack = "mix";
        private const char Separator = ',';

        public static readonly int Slots = Enum.GetValues<ManaCharacterSlot>().Length;

        public static ManaCharacterId Of(IReadOnlyList<string> keys) => new(Pack, string.Join(Separator, keys));

        /// <summary>The source of each slot, or null when <paramref name="character"/> is no mix.</summary>
        public static string[]? Parts(ManaCharacterId character)
        {
            if (character.Pack != Pack || character.Name.Split(Separator) is not { } keys || keys.Length != Slots)
            {
                return null;
            }
            return keys;
        }

        /// <summary>The same character with one piece from <paramref name="key"/>; one that is no mix yet starts from it whole.</summary>
        public static ManaCharacterId With(ManaCharacterId character, ManaCharacterSlot slot, string key)
        {
            var keys = Parts(character) ?? Enumerable.Repeat(key, Slots).ToArray();
            keys[(int)slot] = key;
            return Of(keys);
        }

        /// <summary>
        /// A new character at random: every piece from sources of the style <paramref name="tag"/> (any when null or when
        /// nobody has it), and arms with the head's skin where there are some.
        /// </summary>
        public static ManaCharacterId Random(IReadOnlyList<ManaCharacterSource> sources, string? tag, Random random)
        {
            var styled = sources.Where(source => tag == null || source.Tags.Contains(tag)).ToList();
            if (styled.Count == 0)
            {
                styled = sources.ToList();
            }
            var head = styled[random.Next(styled.Count)];
            var matching = styled.Where(source => source.Skin == head.Skin).ToList();
            return Of([head.Key, styled[random.Next(styled.Count)].Key, matching[random.Next(matching.Count)].Key, styled[random.Next(styled.Count)].Key]);
        }

        /// <summary>Every style there is, most used first.</summary>
        public static IReadOnlyList<string> Tags(IReadOnlyList<ManaCharacterSource> sources) =>
            sources.SelectMany(source => source.Tags).GroupBy(tag => tag).OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.Ordinal).Select(group => group.Key).ToList();
    }
}
