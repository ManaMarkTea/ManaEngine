namespace ManaCore.Assets
{
    /// <summary>
    /// Characters a file name may not hold on any platform the project is checked out on: Windows' set, everywhere.
    /// <see cref="Path.GetInvalidFileNameChars"/> answers for the machine it runs on (on macOS only '/' and NUL), so a
    /// name like "Boss: Round 2" made on a Mac would be a file a PC cannot check out.
    /// </summary>
    public static class ManaFileNames
    {
        public static readonly char[] InvalidChars =
            ['<', '>', ':', '"', '/', '\\', '|', '?', '*', .. Enumerable.Range(0, 32).Select(c => (char)c)];
    }
}
