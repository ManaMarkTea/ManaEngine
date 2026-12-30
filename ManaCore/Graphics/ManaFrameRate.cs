namespace ManaCore.Graphics
{
    /// <summary>
    /// How many frames a second the game asks a phone for. Each one costs the battery the same however alike they are, so a
    /// game may settle for fewer, and for fewer still in its menus. Computers and browsers keep their own.
    /// </summary>
    public static class ManaFrameRate
    {
        public const int Default = 60;

        /// <summary>A phone that shows 120 a second can show any whole share of them evenly: 60, 40, 30.</summary>
        public static int Phone { get; set; } = Default;
    }
}
